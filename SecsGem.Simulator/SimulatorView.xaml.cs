using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using log4net;

namespace SecsGem.Simulator;

/// <summary>
/// 시뮬레이터 탭: Host 또는 Equipment 역할로 접속해 SML로 메시지를 주고받으며 새 기능을 눈으로 확인한다.
/// 기본 메시지는 자동 회신하고, 나머지 W 메시지는 사용자가 회신을 써서 보낸다.
/// </summary>
public partial class SimulatorView : UserControl
{
    private static readonly ILog Log = LogManager.GetLogger(typeof(SimulatorView));
    private const int LogLimit = 2_000_000; // 글자 수. 오래 켜 두어도 로그 창이 느려지지 않게

    private HsmsConnection? _connection;
    private PrimaryMessageEventArgs? _awaiting; // 사용자 회신을 기다리는 1차 메시지 (UI 스레드에서만 쓴다)
    private int _logLength;

    public SimulatorView() => InitializeComponent();

    public bool IsRunning => _connection != null;

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var connection = new HsmsConnection(new HsmsOptions
            {
                IsEquipment = EquipmentRadio.IsChecked == true,
                Mode = PassiveRadio.IsChecked == true ? HsmsMode.Passive : HsmsMode.Active,
                IpAddress = IpBox.Text.Trim(),
                Port = int.Parse(PortBox.Text),
                DeviceId = ushort.Parse(DeviceIdBox.Text),
            });
            connection.StateChanged += (_, state) => Dispatcher.InvokeAsync(() => ShowState(state));
            connection.PrimaryMessageReceived += OnPrimaryMessage;
            connection.Start();
            _connection = connection;
        }
        catch (Exception ex)
        {
            Log.Warn($"시작 실패: {ex.Message}");
            return;
        }
        SetRunning(true);
    }

    private async void Stop_Click(object sender, RoutedEventArgs e) => await StopAsync();

    public async Task StopAsync()
    {
        if (_connection is not { } connection) return;
        StopButton.IsEnabled = SendButton.IsEnabled = false;
        await connection.StopAsync(); // Selected면 Separate.req를 보내고 닫는다
        _connection = null;
        SetRunning(false);
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_connection is not { } connection) return;
        SecsMessage message;
        try { message = SecsMessage.Parse(SendBox.Text); }
        catch (FormatException ex)
        {
            Log.Warn($"보내지 않음: {ex.Message}");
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
        catch (Exception ex) { Log.Warn($"{message.Name} 보내기 실패: {ex.Message}"); }
    }

    // 라이브러리의 이벤트 스레드에서 불린다
    private async void OnPrimaryMessage(object? sender, PrimaryMessageEventArgs e)
    {
        try
        {
            if (!e.Message.ReplyExpected) return;
            if (AutoReply(e.Message, ((HsmsConnection)sender!).Options.IsEquipment) is { } reply)
            {
                await e.ReplyAsync(reply);
                return;
            }
            // shortcut: 회신 대기는 마지막 1건만 — 여러 건을 골라 회신해야 하면 목록으로 바꾼다
            Log.Info($"{e.Message.Name} 회신 대기 — S{e.Message.Stream}F{e.Message.Function + 1} 메시지를 보내면 이 메시지의 회신으로 갑니다");
            _ = Dispatcher.InvokeAsync(() => SetAwaiting(e));
        }
        catch (Exception ex) { Log.Warn($"{e.Message.Name} 자동 회신 실패: {ex.Message}"); }
    }

    // 기본 메시지 자동 회신. 여기 없는 W 메시지는 상대가 T3까지 회신을 기다린다.
    private static SecsMessage? AutoReply(SecsMessage primary, bool equipment)
    {
        var mdln = equipment ? Item.L(Item.A("SIMULATOR"), Item.A("1.0")) : Item.L(); // MDLN, SOFTREV — Host는 빈 L
        Item? body = (primary.Stream, primary.Function, equipment) switch
        {
            (1, 1, _) => mdln,                     // Are You There -> On Line Data
            (1, 13, _) => Item.L(Item.B(0), mdln), // Establish Communications -> COMMACK 0
            (5, 1, false) => Item.B(0),            // Alarm Report -> ACKC5 0
            (6, 11, false) => Item.B(0),           // Event Report -> ACKC6 0
            _ => null,
        };
        return body == null ? null : new SecsMessage(primary.Stream, (byte)(primary.Function + 1), false, body);
    }

    private void SetAwaiting(PrimaryMessageEventArgs? primary)
    {
        _awaiting = primary;
        AwaitingText.Text = primary == null ? ""
            : $"회신 대기: {primary.Message.Name} — S{primary.Message.Stream}F{primary.Message.Function + 1} 메시지를 보내면 회신으로 갑니다";
    }

    private void ShowState(HsmsState state)
    {
        StateText.Text = state.ToString();
        StateBadge.Background = state switch
        {
            HsmsState.Selected => Brushes.SeaGreen,
            HsmsState.Connected => Brushes.DarkOrange,
            _ => Brushes.Gray,
        };
        if (state == HsmsState.NotConnected) SetAwaiting(null); // 끊긴 연결의 트랜잭션에는 회신할 수 없다
    }

    private void SetRunning(bool running)
    {
        SettingsPanel.IsEnabled = StartButton.IsEnabled = !running;
        StopButton.IsEnabled = SendButton.IsEnabled = running;
        var options = _connection?.Options;
        if (Window.GetWindow(this) is { } window)
            window.Title = options == null ? "SECS/GEM Simulator"
                : $"SECS/GEM Simulator - {(options.IsEquipment ? "Equipment" : "Host")} {options.Mode} {options.IpAddress}:{options.Port}";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        LogBox.Clear();
        _logLength = 0;
    }

    internal void AppendLog(string text)
    {
        _logLength += text.Length;
        if (_logLength > LogLimit)
        {
            var all = LogBox.Text;
            int cut = all.IndexOf('\n', all.Length / 2) + 1; // 앞쪽 절반을 줄 단위로 버린다
            LogBox.Text = all[cut..];
            _logLength -= cut;
        }
        bool atEnd = LogBox.VerticalOffset + LogBox.ViewportHeight >= LogBox.ExtentHeight - 1; // 위로 올려 읽는 중이면 따라가지 않는다
        LogBox.AppendText(text);
        if (atEnd) LogBox.ScrollToEnd();
    }
}
