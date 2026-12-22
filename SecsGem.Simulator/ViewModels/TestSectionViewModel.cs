using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem.Tests;

namespace SecsGem.Simulator.ViewModels;

/// <summary>검사 결과. 화면은 이 값으로 아이콘과 색을 고른다 (App.xaml의 OutcomeIcon·OutcomeText).</summary>
public enum Outcome
{
    NotRun,
    Running,
    Passed,
    Failed,
}

/// <summary>회귀 테스트 탭의 섹션 한 줄.</summary>
public sealed partial class TestSectionViewModel : ObservableObject
{
    [ObservableProperty] private Outcome _outcome;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isExpanded;

    public TestSectionViewModel(SelfTest test) => Test = test;

    public SelfTest Test { get; }

    public string Name => Test.Name;

    public ObservableCollection<CheckRow> Checks { get; } = new();

    public int Failed { get; private set; }

    public void Start()
    {
        Checks.Clear();
        Failed = 0;
        Outcome = Outcome.Running;
        Summary = "실행 중";
    }

    public void Add(bool passed, string name)
    {
        Checks.Add(new CheckRow(passed, name));
        if (!passed)
        {
            Failed++;
            Outcome = Outcome.Failed;
            IsExpanded = true; // 실패가 나오면 바로 펼친다
        }
        Summary = $"{Checks.Count - Failed}/{Checks.Count}";
    }

    public void Finish(TimeSpan elapsed)
    {
        bool ok = Checks.Count > 0 && Failed == 0;
        Outcome = ok ? Outcome.Passed : Outcome.Failed;
        IsExpanded = !ok; // 끝나면 통과한 섹션은 접고 실패한 섹션만 펼친다
        Summary = $"{Checks.Count - Failed}/{Checks.Count} · {elapsed.TotalSeconds:0.00}초";
    }
}

/// <summary>검사 한 줄.</summary>
public sealed record CheckRow(bool Passed, string Name)
{
    public Outcome Outcome => Passed ? Outcome.Passed : Outcome.Failed;
}
