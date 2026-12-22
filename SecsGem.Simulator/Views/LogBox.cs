using System.Windows;
using System.Windows.Controls;
using SecsGem.Simulator.ViewModels;

namespace SecsGem.Simulator.Views;

/// <summary>
/// TextBox에 <see cref="LogViewModel"/>을 붙인다 (<c>views:LogBox.Source="{Binding Log}"</c>):
/// 줄을 뒤에 붙이고, 너무 길면 앞쪽 절반을 버리고, 맨 아래를 보고 있을 때만 따라 내려간다.
/// </summary>
public static class LogBox
{
    private const int Limit = 2_000_000; // 글자 수. 오래 켜 두어도 로그 창이 느려지지 않게

    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(LogViewModel), typeof(LogBox), new PropertyMetadata(null, OnSourceChanged));

    public static LogViewModel? GetSource(TextBox box) => (LogViewModel?)box.GetValue(SourceProperty);

    public static void SetSource(TextBox box, LogViewModel? value) => box.SetValue(SourceProperty, value);

    // shortcut: 처음 붙인 로그만 구독한다 (뷰모델은 앱이 끝날 때까지 하나) — 소스를 바꿔 끼우게 되면 이전 구독을 끊는다
    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box || e.NewValue is not LogViewModel log) return;
        int length = 0; // box.Text는 부를 때마다 전체 문자열을 만들어서 길이는 따로 센다
        log.Appended += text =>
        {
            length += text.Length;
            if (length > Limit)
            {
                var all = box.Text;
                int cut = all.IndexOf('\n', all.Length / 2) + 1; // 앞쪽 절반을 줄 단위로 버린다
                box.Text = all[cut..];
                length -= cut;
            }
            bool atEnd = box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 1; // 위로 올려 읽는 중이면 따라가지 않는다
            box.AppendText(text);
            if (atEnd) box.ScrollToEnd();
        };
        log.Cleared += () =>
        {
            box.Clear();
            length = 0;
        };
    }
}
