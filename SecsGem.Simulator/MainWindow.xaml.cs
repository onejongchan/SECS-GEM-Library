using System.ComponentModel;
using System.Windows;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using log4net.Layout;

namespace SecsGem.Simulator;

/// <summary>
/// 회귀 테스트 탭(기능을 고친 뒤 기존 기능이 그대로인지)과 시뮬레이터 탭(새 기능을 눈으로 확인).
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        BasicConfigurator.Configure(new LogAppender(this) { Layout = new PatternLayout("%date{HH:mm:ss.fff} %-5level %message%newline%exception") });
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!SimulatorPage.IsRunning) return;
        e.Cancel = true; // 시뮬레이터 연결이 있으면 상대에게 Separate.req를 보낸 뒤 닫는다
        await SimulatorPage.StopAsync();
        Close();
    }

    // log4net -> 로그 창. 회귀 테스트가 만든 연결의 로그는 테스트 탭으로(콘솔처럼 INFO 이상), 나머지는 시뮬레이터 탭으로.
    // 라이브러리는 백그라운드 스레드에서 로그를 남기므로 UI 스레드로 넘긴다.
    private sealed class LogAppender : AppenderSkeleton
    {
        private readonly MainWindow _window;

        public LogAppender(MainWindow window) => _window = window;

        protected override void Append(LoggingEvent loggingEvent)
        {
            var text = RenderLoggingEvent(loggingEvent);
            if (!TestsView.InTest.Value) _window.Dispatcher.InvokeAsync(() => _window.SimulatorPage.AppendLog(text));
            else if (loggingEvent.Level is { } level && level >= Level.Info) _window.Dispatcher.InvokeAsync(() => _window.TestsPage.AppendLog("        " + text));
        }
    }
}
