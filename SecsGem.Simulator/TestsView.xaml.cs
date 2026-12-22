using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SecsGem.Tests;

namespace SecsGem.Simulator;

/// <summary>
/// 회귀 테스트 탭. 콘솔 셀프 테스트(SecsGem.SelfTest)와 같은 <see cref="SelfTest.All"/>을 돌려 섹션별로 보여 준다.
/// 끝나면 통과한 섹션은 접고 실패한 섹션만 펼친다.
/// </summary>
public partial class TestsView : UserControl
{
    /// <summary>회귀 테스트 실행 흐름에서 true. 테스트가 만든 연결의 로그도 이 값을 물려받아 이 탭의 로그로 간다.</summary>
    internal static readonly AsyncLocal<bool> InTest = new();

    public static readonly DependencyProperty IsIdleProperty =
        DependencyProperty.Register(nameof(IsIdle), typeof(bool), typeof(TestsView), new PropertyMetadata(true));

    private readonly List<SectionRow> _sections = SelfTest.All.Select(test => new SectionRow(test)).ToList();

    public TestsView()
    {
        InitializeComponent();
        SectionList.ItemsSource = _sections;
    }

    /// <summary>실행 중이 아니면 true. 실행 버튼들이 여기에 묶인다.</summary>
    public bool IsIdle
    {
        get => (bool)GetValue(IsIdleProperty);
        set => SetValue(IsIdleProperty, value);
    }

    private async void RunAll_Click(object sender, RoutedEventArgs e) => await RunAsync(_sections);

    private async void RunSection_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(new[] { (SectionRow)((FrameworkElement)sender).DataContext });

    private async Task RunAsync(IReadOnlyList<SectionRow> sections)
    {
        IsIdle = false;
        TestLogBox.Clear();
        SetSummary("실행 중…", Brushes.DarkOrange);
        var total = Stopwatch.StartNew();
        foreach (var section in sections)
        {
            section.Start();
            AppendLog($"-- {section.Name}{Environment.NewLine}");
            var watch = Stopwatch.StartNew();
            // 화면이 멈추지 않게 백그라운드에서. 결과는 UI 스레드로 넘겨 받는다.
            await Task.Run(() =>
            {
                InTest.Value = true;
                return section.Test.RunAsync((ok, name) => Dispatcher.InvokeAsync(() =>
                {
                    section.Add(ok, name);
                    AppendLog($"{(ok ? "PASS" : "FAIL")}  {name}{Environment.NewLine}");
                }));
            });
            section.Finish(watch.Elapsed);
        }
        int count = sections.Sum(section => section.Checks.Count), failed = sections.Sum(section => section.Failed);
        var time = $"{total.Elapsed.TotalSeconds:0.0}초";
        if (failed == 0) SetSummary($"{count}개 모두 통과 · {time}", Brushes.SeaGreen);
        else SetSummary($"{count}개 중 {failed}개 실패 · {time}", Brushes.Crimson);
        IsIdle = true;
    }

    private void SetSummary(string text, Brush brush)
    {
        SummaryText.Text = text;
        SummaryText.Foreground = brush;
    }

    internal void AppendLog(string text)
    {
        TestLogBox.AppendText(text);
        TestLogBox.ScrollToEnd();
    }
}

/// <summary>회귀 테스트 탭의 섹션 한 줄.</summary>
public sealed class SectionRow : INotifyPropertyChanged
{
    public SectionRow(SelfTest test) => Test = test;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SelfTest Test { get; }

    public string Name => Test.Name;

    public ObservableCollection<CheckRow> Checks { get; } = new();

    public int Failed => Checks.Count(check => !check.Passed);

    public string Icon { get; private set; } = "○";

    public Brush Brush { get; private set; } = Brushes.Gray;

    public string Summary { get; private set; } = "";

    public bool IsExpanded { get; set; } // Expander와 양방향

    public void Start()
    {
        Checks.Clear();
        Show("…", Brushes.DarkOrange, "실행 중", IsExpanded);
    }

    public void Add(bool passed, string name)
    {
        Checks.Add(new CheckRow(passed, name));
        bool failing = Failed > 0;
        Show(failing ? "✘" : "…", failing ? Brushes.Crimson : Brushes.DarkOrange, $"{Checks.Count - Failed}/{Checks.Count}", IsExpanded || !passed); // 실패가 나오면 바로 펼친다
    }

    public void Finish(TimeSpan elapsed)
    {
        bool ok = Checks.Count > 0 && Failed == 0;
        Show(ok ? "✔" : "✘", ok ? Brushes.SeaGreen : Brushes.Crimson, $"{Checks.Count - Failed}/{Checks.Count} · {elapsed.TotalSeconds:0.00}초", !ok);
    }

    private void Show(string icon, Brush brush, string summary, bool expanded)
    {
        Icon = icon;
        Brush = brush;
        Summary = summary;
        IsExpanded = expanded;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>검사 한 줄.</summary>
public sealed record CheckRow(bool Passed, string Name)
{
    public string Icon => Passed ? "✔" : "✘";

    public Brush Brush => Passed ? Brushes.SeaGreen : Brushes.Crimson;
}
