using System.Windows.Threading;
using log4net.Appender;
using log4net.Core;
using log4net.Layout;
using SecsGem.Simulator.ViewModels;

namespace SecsGem.Simulator.Services;

/// <summary>
/// log4net -> 화면 로그. 회귀 테스트가 만든 연결의 로그는 테스트 탭으로(콘솔처럼 INFO 이상), 나머지는 시뮬레이터 탭으로.
/// 라이브러리는 백그라운드 스레드에서 로그를 남기므로 UI 스레드로 넘긴다.
/// </summary>
public sealed class UiLogAppender : AppenderSkeleton
{
    private readonly Dispatcher _dispatcher;
    private readonly LogViewModel _tests;
    private readonly LogViewModel _simulator;

    public UiLogAppender(Dispatcher dispatcher, TestsViewModel tests, SimulatorViewModel simulator)
    {
        _dispatcher = dispatcher;
        _tests = tests.Log;
        _simulator = simulator.Log;
        Layout = new PatternLayout("%date{HH:mm:ss.fff} %-5level %message%newline%exception");
    }

    protected override void Append(LoggingEvent loggingEvent)
    {
        var text = RenderLoggingEvent(loggingEvent);
        if (!TestsViewModel.InTest.Value) _dispatcher.InvokeAsync(() => _simulator.Append(text));
        else if (loggingEvent.Level is { } level && level >= Level.Info) _dispatcher.InvokeAsync(() => _tests.Append("        " + text));
    }
}
