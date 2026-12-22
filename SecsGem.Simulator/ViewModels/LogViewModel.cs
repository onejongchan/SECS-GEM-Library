using CommunityToolkit.Mvvm.Input;

namespace SecsGem.Simulator.ViewModels;

/// <summary>
/// 로그 창 하나. 줄은 UI 스레드에서 붙이고, 화면 쪽(<see cref="Views.LogBox"/>)이 받아서 TextBox 뒤에 붙인다 —
/// 로그 전체를 Text로 바인딩하면 줄마다 전체를 다시 그려 느려지기 때문.
/// </summary>
public sealed partial class LogViewModel
{
    public event Action<string>? Appended;

    public event Action? Cleared;

    public void Append(string text) => Appended?.Invoke(text);

    [RelayCommand]
    public void Clear() => Cleared?.Invoke();
}
