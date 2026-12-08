using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using KunciApp.Assets;
using KunciApp.ViewModels;

namespace KunciApp.Views;

public partial class SetupPasswordWindow : Window
{
    private readonly SetupPasswordViewModel _viewModel;
    private bool _syncingPassword;

    public SetupPasswordWindow(SetupPasswordViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        Icon = AppIconProvider.GetWindowIcon();
        BrandIconImage.Source = Icon;

        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.SetupCompleted += OnSetupCompleted;

        Loaded += (_, _) =>
        {
            SyncFromViewModel();
            MainPasswordBox.Focus();
        };
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _viewModel.SetupCompleted -= OnSetupCompleted;
        };
    }

    private void SyncFromViewModel()
    {
        _syncingPassword = true;
        try
        {
            if (MainPasswordBox.Password != _viewModel.Password)
            {
                MainPasswordBox.Password = _viewModel.Password;
            }

            if (ConfirmPasswordBox.Password != _viewModel.ConfirmPassword)
            {
                ConfirmPasswordBox.Password = _viewModel.ConfirmPassword;
            }
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        if (e.PropertyName is nameof(SetupPasswordViewModel.IsPasswordVisible)
            or nameof(SetupPasswordViewModel.Password)
            or nameof(SetupPasswordViewModel.ConfirmPassword))
        {
            SyncFromViewModel();
        }
    }

    private void MainPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        _syncingPassword = true;
        try
        {
            _viewModel.Password = MainPasswordBox.Password;
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void ConfirmPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        _syncingPassword = true;
        try
        {
            _viewModel.ConfirmPassword = ConfirmPasswordBox.Password;
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void OnSetupCompleted(bool success)
    {
        DialogResult = success;
        Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
