using System.Windows;
using log4net;

namespace SecsGem.Simulator;

public partial class App : Application
{
    // 처리 못 한 화면 예외로 시뮬레이터가 꺼지지 않게: 로그 창에 남기고 계속한다
    public App() => DispatcherUnhandledException += (_, e) =>
    {
        LogManager.GetLogger(typeof(App)).Error("Unhandled exception", e.Exception);
        e.Handled = true;
    };
}
