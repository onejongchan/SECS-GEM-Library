namespace SecsGem.Simulator.ViewModels;

/// <summary>창 전체: 회귀 테스트 탭(기능을 고친 뒤 기존 기능이 그대로인지)과 시뮬레이터 탭(새 기능을 눈으로 확인).</summary>
public sealed class MainViewModel
{
    public MainViewModel(TestsViewModel tests, SimulatorViewModel simulator)
    {
        Tests = tests;
        Simulator = simulator;
    }

    public TestsViewModel Tests { get; }

    public SimulatorViewModel Simulator { get; }
}
