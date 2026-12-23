using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Tests;

namespace SecsGem.Simulator.ViewModels;

/// <summary>
/// 회귀 테스트 탭. 콘솔 셀프 테스트(SecsGem.SelfTest)와 같은 <see cref="SelfTest.All"/>을 돌려 섹션별로 보여 준다.
/// </summary>
public sealed partial class TestsViewModel : ObservableObject
{
    /// <summary>회귀 테스트 실행 흐름에서 true. 테스트가 만든 연결의 로그도 이 값을 물려받아 이 탭의 로그로 간다.</summary>
    public static readonly AsyncLocal<bool> InTest = new();

    private readonly Dispatcher _dispatcher;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunAllCommand), nameof(RunSectionCommand))]
    private bool _isRunning;

    [ObservableProperty] private string _summary = "기능을 고친 뒤 [전체 실행]으로 기존 기능이 그대로인지 확인합니다. 섹션 앞의 ▶는 그 섹션만 실행합니다.";
    [ObservableProperty] private Outcome _outcome;

    public TestsViewModel(IReadOnlyList<SelfTest> tests, Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        Sections = tests.Select(test => new TestSectionViewModel(test)).ToArray();
    }

    public IReadOnlyList<TestSectionViewModel> Sections { get; }

    public LogViewModel Log { get; } = new();

    private bool CanRun => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunAllAsync() => RunAsync(Sections);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunSectionAsync(TestSectionViewModel section) => RunAsync(new[] { section });

    private async Task RunAsync(IReadOnlyList<TestSectionViewModel> sections)
    {
        IsRunning = true;
        Log.Clear();
        (Outcome, Summary) = (Outcome.Running, "실행 중…");
        var total = Stopwatch.StartNew();
        foreach (var section in sections)
        {
            section.Start();
            Log.Append($"-- {section.Name}{Environment.NewLine}");
            var watch = Stopwatch.StartNew();
            // 백그라운드에서 돌리고 검사 결과는 Invoke(동기)로 넘긴다 — InvokeAsync로 쌓으면 클릭에서 이어진 이 await(Send 우선순위)가
            // 그 줄들보다 먼저 돌아와 Finish가 덜 찬 섹션을 본다. Normal은 라이브러리 로그(UiLogAppender)와 순서를 맞추려고.
            await Task.Run(() =>
            {
                InTest.Value = true;
                return section.Test.RunAsync((ok, name) => _dispatcher.Invoke(() =>
                {
                    section.Add(ok, name);
                    Log.Append($"{(ok ? "PASS" : "FAIL")}  {name}{Environment.NewLine}");
                }, DispatcherPriority.Normal));
            });
            section.Finish(watch.Elapsed);
        }
        int count = sections.Sum(section => section.Checks.Count), failed = sections.Sum(section => section.Failed);
        var time = $"{total.Elapsed.TotalSeconds:0.0}초";
        (Outcome, Summary) = failed == 0 ? (Outcome.Passed, $"{count}개 모두 통과 · {time}") : (Outcome.Failed, $"{count}개 중 {failed}개 실패 · {time}");
        IsRunning = false;
    }
}
