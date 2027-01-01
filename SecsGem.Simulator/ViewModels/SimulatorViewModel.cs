using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using log4net;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulator.ViewModels;

/// <summary>
/// 시뮬레이터 탭: Host 또는 Equipment 역할로 접속해 메시지를 주고받으며 새 기능을 눈으로 확인한다.
/// 표준 메시지는 가상 장비·호스트(SecsGem.Simulation)가 회신하고, 모르는 W 메시지는 사용자가 회신을 써서 보낸다.
/// 보낼 메시지는 표준 메시지 목록(<see cref="MessageCatalog"/>)에서 골라 고치거나 직접 쓴다.
/// </summary>
public sealed partial class SimulatorViewModel : ObservableObject
{
    private static readonly ILog Logger = LogManager.GetLogger(typeof(SimulatorViewModel));

    private readonly Dispatcher _dispatcher;
    private HsmsConnection? _connection;
    private VirtualEquipment? _equipment;
    private PrimaryMessageEventArgs? _awaiting; // 사용자 회신을 기다리는 1차 메시지 (UI 스레드에서만 쓴다)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHost))]
    private bool _isEquipment;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private bool _isPassive;

    [ObservableProperty] private string _ipAddress = "127.0.0.1";
    [ObservableProperty] private string _port = "5000";
    [ObservableProperty] private string _deviceId = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(SendCommand), nameof(SetAlarmCommand), nameof(ClearAlarmCommand), nameof(TriggerEventCommand))]
    private bool _isRunning; // 연결이 있는 동안 (정지 중 포함)

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand), nameof(SendCommand))]
    private bool _isStopping;

    [ObservableProperty] private HsmsState _state;
    [ObservableProperty] private string _sendText = "S1F1 W.";
    [ObservableProperty] private string _awaitingText = "";
    [ObservableProperty] private bool _autoReply = true;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private MessageSpec? _selectedMessage;
    [ObservableProperty] private string _equipmentStatus = "";
    [ObservableProperty] private NamedId _selectedAlarm = VirtualEquipment.Alarms[0];
    [ObservableProperty] private NamedId _selectedEvent = VirtualEquipment.Events[0];

    public SimulatorViewModel(IReadOnlyList<MessageSpec> catalog, Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        var messages = new ListCollectionView(catalog.ToList());
        messages.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MessageSpec.StreamTitle)));
        messages.Filter = item => item is MessageSpec spec && spec.IsSentBy(IsEquipment)
            && $"{spec.Id} {spec.Name} {spec.Description}".Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
        Messages = messages;
    }

    public LogViewModel Log { get; } = new();

    /// <summary>지금 역할이 보내는 표준 메시지. 스트림별로 묶고 검색어(SxFy·이름·설명)로 거른다.</summary>
    public ICollectionView Messages { get; }

    public IReadOnlyList<NamedId> Alarms => VirtualEquipment.Alarms;

    public IReadOnlyList<NamedId> Events => VirtualEquipment.Events;

    public bool IsHost
    {
        get => !IsEquipment;
        set => IsEquipment = !value;
    }

    public bool IsActive
    {
        get => !IsPassive;
        set => IsPassive = !value;
    }

    public bool IsIdle => !IsRunning;

    public string Title => _connection?.Options is { } options
        ? $"SECS/GEM Simulator - {(options.IsEquipment ? "Equipment" : "Host")} {options.Mode} {options.IpAddress}:{options.Port}"
        : "SECS/GEM Simulator";

    private bool IsOpen => IsRunning && !IsStopping;

    private bool HasEquipment => _equipment != null;

    partial void OnIsEquipmentChanged(bool value) => Messages.Refresh();

    partial void OnSearchTextChanged(string value) => Messages.Refresh();

    partial void OnSelectedMessageChanged(MessageSpec? value)
    {
        if (value != null) SendText = value.Sml;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Start()
    {
        VirtualEquipment? equipment = null;
        try
        {
            var connection = new HsmsConnection(new HsmsOptions
            {
                IsEquipment = IsEquipment,
                Mode = IsPassive ? HsmsMode.Passive : HsmsMode.Active,
                IpAddress = IpAddress.Trim(),
                Port = int.Parse(Port),
                DeviceId = ushort.Parse(DeviceId),
            });
            // 표준 메시지 회신과 장비가 먼저 보내는 보고(S1F13, S6F11, S5F1, S6F1)는 가상 장비·호스트가 맡는다
            equipment = IsEquipment ? new VirtualEquipment(connection) : null;
            Func<PrimaryMessageEventArgs, Task<bool>> respond = equipment != null ? equipment.HandleAsync : new VirtualHost().HandleAsync;
            connection.StateChanged += (_, state) => _dispatcher.InvokeAsync(() => ShowState(state));
            connection.PrimaryMessageReceived += (_, e) => OnPrimaryMessage(e, respond);
            connection.Start();
            _connection = connection;
        }
        catch (Exception ex)
        {
            equipment?.Dispose();
            Logger.Warn($"시작 실패: {ex.Message}");
            return;
        }
        if (equipment != null)
        {
            _equipment = equipment;
            equipment.Changed += (_, _) => _dispatcher.InvokeAsync(() => EquipmentStatus = equipment.Describe());
            EquipmentStatus = equipment.Describe();
        }
        IsRunning = true;
    }

    [RelayCommand(CanExecute = nameof(IsOpen))]
    public async Task StopAsync()
    {
        if (_connection is not { } connection) return;
        IsStopping = true;
        _equipment?.Dispose(); // 트레이스·공정 타이머가 더는 보내지 않게
        await connection.StopAsync(); // Selected면 Separate.req를 보내고 닫는다
        _connection = null;
        _equipment = null;
        IsStopping = false;
        IsRunning = false;
    }

    // 회신을 기다리는 동안에도 다른 메시지를 보낼 수 있게 겹쳐 실행한다
    [RelayCommand(CanExecute = nameof(IsOpen), AllowConcurrentExecutions = true)]
    private async Task SendAsync()
    {
        if (_connection is not { } connection) return;
        SecsMessage message;
        try { message = CommLog.ReadMessage(SendText); }
        catch (FormatException ex)
        {
            Logger.Warn($"보내지 않음: {ex.Message}");
            return;
        }
        try
        {
            var primary = _awaiting;
            if (primary != null && message.Stream == primary.Message.Stream
                && (message.Function == primary.Message.Function + 1 || message.Function == 0))
            {
                SetAwaiting(null);
                await primary.ReplyAsync(message);
            }
            else await connection.SendAsync(message); // 받은 회신은 라이브러리가 RECV 로그로 남긴다
        }
        catch (Exception ex) { Logger.Warn($"{message.Name} 보내기 실패: {ex.Message}"); }
    }

    [RelayCommand(CanExecute = nameof(HasEquipment))]
    private void SetAlarm() => _equipment?.SetAlarm(SelectedAlarm.Id, true);

    [RelayCommand(CanExecute = nameof(HasEquipment))]
    private void ClearAlarm() => _equipment?.SetAlarm(SelectedAlarm.Id, false);

    [RelayCommand(CanExecute = nameof(HasEquipment))]
    private void TriggerEvent() => _equipment?.TriggerEvent(SelectedEvent.Id);

    // 라이브러리의 이벤트 스레드에서 불린다
    private async void OnPrimaryMessage(PrimaryMessageEventArgs e, Func<PrimaryMessageEventArgs, Task<bool>> respond)
    {
        try
        {
            if (AutoReply && await respond(e)) return;
            if (!e.Message.ReplyExpected) return;
            // shortcut: 회신 대기는 마지막 1건만 — 여러 건을 골라 회신해야 하면 목록으로 바꾼다
            Logger.Info($"{e.Message.Name} 회신 대기 — S{e.Message.Stream}F{e.Message.Function + 1} 메시지를 보내면 이 메시지의 회신으로 갑니다");
            _ = _dispatcher.InvokeAsync(() => SetAwaiting(e));
        }
        catch (Exception ex) { Logger.Warn($"{e.Message.Name} 자동 회신 실패: {ex.Message}"); }
    }

    private void SetAwaiting(PrimaryMessageEventArgs? primary)
    {
        _awaiting = primary;
        AwaitingText = primary == null ? ""
            : $"회신 대기: {primary.Message.Name} — S{primary.Message.Stream}F{primary.Message.Function + 1} 메시지를 보내면 회신으로 갑니다";
    }

    private void ShowState(HsmsState state)
    {
        State = state;
        if (state == HsmsState.NotConnected) SetAwaiting(null); // 끊긴 연결의 트랜잭션에는 회신할 수 없다
    }
}
