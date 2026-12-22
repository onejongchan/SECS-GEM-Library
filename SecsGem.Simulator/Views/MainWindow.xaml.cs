using System.ComponentModel;
using System.Windows;
using SecsGem.Simulator.ViewModels;

namespace SecsGem.Simulator.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_viewModel.Simulator.IsRunning) return;
        e.Cancel = true; // 시뮬레이터 연결이 있으면 상대에게 Separate.req를 보낸 뒤 닫는다
        await _viewModel.Simulator.StopAsync();
        Close();
    }
}
