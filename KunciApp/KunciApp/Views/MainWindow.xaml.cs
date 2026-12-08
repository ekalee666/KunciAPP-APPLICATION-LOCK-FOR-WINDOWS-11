using System.ComponentModel;
using System.Windows;
using KunciApp.Assets;
using KunciApp.ViewModels;

namespace KunciApp.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _syncingPasswordBoxes;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        Icon = AppIconProvider.GetWindowIcon();
        TitleLogoImage.Source = Icon;

        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Closing += MainWindow_Closing;
    }

    public bool AllowFullClose { get; set; }

    public event EventHandler? MinimizedToTray;

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (AllowFullClose)
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            return;
        }

        e.Cancel = true;
        Hide();
        MinimizedToTray?.Invoke(this, EventArgs.Empty);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingPasswordBoxes)
        {
            return;
        }

        _syncingPasswordBoxes = true;
        try
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPasswordInput) &&
                CurrentPasswordBox.Password != _viewModel.CurrentPasswordInput)
            {
                CurrentPasswordBox.Password = _viewModel.CurrentPasswordInput;
            }
            else if (e.PropertyName == nameof(MainViewModel.NewPasswordInput) &&
                     NewPasswordBox.Password != _viewModel.NewPasswordInput)
            {
                NewPasswordBox.Password = _viewModel.NewPasswordInput;
            }
            else if (e.PropertyName == nameof(MainViewModel.ConfirmNewPasswordInput) &&
                     ConfirmNewPasswordBox.Password != _viewModel.ConfirmNewPasswordInput)
            {
                ConfirmNewPasswordBox.Password = _viewModel.ConfirmNewPasswordInput;
            }
        }
        finally
        {
            _syncingPasswordBoxes = false;
        }
    }

    private void CurrentPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPasswordBoxes) return;
        _syncingPasswordBoxes = true;
        _viewModel.CurrentPasswordInput = CurrentPasswordBox.Password;
        _syncingPasswordBoxes = false;
    }

    private void NewPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPasswordBoxes) return;
        _syncingPasswordBoxes = true;
        _viewModel.NewPasswordInput = NewPasswordBox.Password;
        _syncingPasswordBoxes = false;
    }

    private void ConfirmNewPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPasswordBoxes) return;
        _syncingPasswordBoxes = true;
        _viewModel.ConfirmNewPasswordInput = ConfirmNewPasswordBox.Password;
        _syncingPasswordBoxes = false;
    }

    private void GoToAddApps_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectedTab = DashboardTab.AddApps;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseToTrayButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
