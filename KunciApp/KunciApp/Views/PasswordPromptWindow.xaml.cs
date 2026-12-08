using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using KunciApp.Assets;
using KunciApp.ViewModels;

namespace KunciApp.Views;

public partial class PasswordPromptWindow : Window
{
    private readonly PasswordPromptViewModel _viewModel;
    private bool _syncingPassword;
    private bool _completedSignaled;

    public PasswordPromptWindow(PasswordPromptViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        Icon = AppIconProvider.GetWindowIcon();

        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.Completed += OnCompleted;
        _viewModel.ShakeRequested += OnShakeRequested;

        Loaded += (_, _) =>
        {
            Activate();
            FocusPasswordInput();
        };

        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _viewModel.Completed -= OnCompleted;
            _viewModel.ShakeRequested -= OnShakeRequested;
            _viewModel.Dispose();
        };
    }

    public bool IsAuthorized { get; private set; }

    private void FocusPasswordInput()
    {
        if (_viewModel.IsPasswordVisible)
        {
            PromptPasswordTextBox.Focus();
        }
        else
        {
            PromptPasswordBox.Focus();
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        if (e.PropertyName == nameof(PasswordPromptViewModel.IsPasswordVisible))
        {
            _syncingPassword = true;
            try
            {
                if (PromptPasswordBox.Password != _viewModel.Password)
                {
                    PromptPasswordBox.Password = _viewModel.Password;
                }
            }
            finally
            {
                _syncingPassword = false;
            }

            FocusPasswordInput();
        }
        else if (e.PropertyName == nameof(PasswordPromptViewModel.Password))
        {
            _syncingPassword = true;
            try
            {
                if (PromptPasswordBox.Password != _viewModel.Password)
                {
                    PromptPasswordBox.Password = _viewModel.Password;
                }
            }
            finally
            {
                _syncingPassword = false;
            }
        }
    }

    private void PromptPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        _syncingPassword = true;
        try
        {
            _viewModel.Password = PromptPasswordBox.Password;
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void OnShakeRequested(object? sender, EventArgs e)
    {
        var shake = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(360)
        };
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-10, KeyTime.FromPercent(0.15)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(10, KeyTime.FromPercent(0.35)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-8, KeyTime.FromPercent(0.55)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(6, KeyTime.FromPercent(0.75)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));

        CardShakeTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, shake);
        FocusPasswordInput();
    }

    private void OnCompleted(bool authorized)
    {
        if (_completedSignaled)
        {
            return;
        }

        _completedSignaled = true;
        IsAuthorized = authorized;
        try
        {
            DialogResult = authorized;
        }
        catch (InvalidOperationException)
        {
            // Non-modal fallback if shown via Show().
        }

        Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }
}
