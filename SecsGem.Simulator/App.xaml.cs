using System.Windows;
using log4net;
using log4net.Config;
using Microsoft.Extensions.DependencyInjection;
using SecsGem.Simulation;
using SecsGem.Simulator.Services;
using SecsGem.Simulator.ViewModels;
using SecsGem.Simulator.Views;
using SecsGem.Tests;

namespace SecsGem.Simulator;

/// <summary>구성 루트: 서비스·뷰모델·창을 DI 컨테이너에 등록하고 첫 창을 띄운다. 객체는 모두 생성자로 받는다.</summary>
public partial class App : Application
{
    private ServiceProvider? _services;

    // 처리 못 한 화면 예외로 시뮬레이터가 꺼지지 않게: 로그 창에 남기고 계속한다
    public App() => DispatcherUnhandledException += (_, e) =>
    {
        LogManager.GetLogger(typeof(App)).Error("Unhandled exception", e.Exception);
        e.Handled = true;
    };

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _services = new ServiceCollection()
            .AddSingleton(Dispatcher)           // 백그라운드 스레드의 결과를 UI 스레드로 넘길 때
            .AddSingleton(SelfTest.All)         // 회귀 테스트 섹션 (콘솔 SecsGem.SelfTest와 같은 목록)
            .AddSingleton(MessageCatalog.All)   // 표준 메시지 목록
            .AddSingleton<TestsViewModel>()
            .AddSingleton<SimulatorViewModel>()
            .AddSingleton<MainViewModel>()
            .AddSingleton<MainWindow>()
            .AddSingleton<UiLogAppender>()
            .BuildServiceProvider();
        BasicConfigurator.Configure(_services.GetRequiredService<UiLogAppender>());
        _services.GetRequiredService<MainWindow>().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }
}
