using System.ComponentModel;
using System.Windows;
using ClashTrafficMonitor.ViewModels;

namespace ClashTrafficMonitor.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _allowClose;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    public void ForceClose()
    {
        _allowClose = true;
        _viewModel.Dispose();
        Close();
    }

    private void OnWindowClosing(object sender, CancelEventArgs e)
    {
        if (!_allowClose && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void OnGoToProcessesClick(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectedTabIndex = 1;
    }

    private void OnGoToDomainsClick(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectedTabIndex = 2;
    }
}
