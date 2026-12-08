using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AiLimitsWidget.Services;
using AiLimitsWidget.ViewModels;

namespace AiLimitsWidget;

public partial class MainWindow : Window
{
    private const double FullModeWidth = 370;
    private const double MiniModeWidth = 340;
    private const double MinimumWidgetScale = 0.65;
    private const double MaximumWidgetScale = 1.6;

    private readonly MainViewModel _viewModel = new();
    private readonly SettingsService _settingsService = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly System.Windows.Forms.NotifyIcon _trayIcon;
    private bool _exitRequested;
    private bool _suppressAutostartEvent;
    private double _widgetScale = 1;
    private double _resizeStartScale;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    private System.Windows.Point _resizeStartCursorPosition;
    private bool _resetScaleAfterDrag;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        var settings = _settingsService.Load();
        Topmost = settings.Topmost;
        _viewModel.IsMiniMode = settings.MiniMode;
        ApplyMiniModeLayout();
        RestoreScale(settings);
        RestorePosition(settings);
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;

        _trayIcon = CreateTrayIcon();
        _refreshTimer.Tick += RefreshTimer_Tick;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _trayIcon.Visible = true;
        _refreshTimer.Start();
        await _viewModel.RefreshAsync();
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e) => await _viewModel.RefreshAsync();

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            HasInteractiveParent(e.OriginalSource as DependencyObject))
        {
            return;
        }

        DragMove();
    }

    private static bool HasInteractiveParent(DependencyObject? source)
    {
        for (var current = source; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or
                System.Windows.Controls.Primitives.Thumb)
            {
                return true;
            }
        }

        return false;
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void ResizeGrip_DragStarted(
        object sender,
        System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        _resizeStartScale = _widgetScale;
        _resizeStartWidth = ActualWidth;
        _resizeStartHeight = ActualHeight;
        _resizeStartCursorPosition = PointToScreen(Mouse.GetPosition(this));
    }

    private void ResizeGrip_DragDelta(
        object sender,
        System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        var cursorPosition = PointToScreen(Mouse.GetPosition(this));
        var deviceDelta = cursorPosition - _resizeStartCursorPosition;
        var source = PresentationSource.FromVisual(this);
        var logicalDelta = source?.CompositionTarget?.TransformFromDevice.Transform(deviceDelta) ?? deviceDelta;

        var baseWidth = _resizeStartWidth / _resizeStartScale;
        var baseHeight = _resizeStartHeight / _resizeStartScale;
        var scaleDelta = ((logicalDelta.X * baseWidth) + (logicalDelta.Y * baseHeight)) /
                         ((baseWidth * baseWidth) + (baseHeight * baseHeight));

        SetWidgetScale(_resizeStartScale + scaleDelta);
    }

    private void ResizeGrip_DragCompleted(
        object sender,
        System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (_resetScaleAfterDrag)
        {
            _resetScaleAfterDrag = false;
            SetWidgetScale(1);
        }

        SaveSettings();
    }

    private void ResizeGrip_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _resetScaleAfterDrag = true;
        e.Handled = true;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_exitRequested)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private System.Windows.Forms.NotifyIcon CreateTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Show", null, (_, _) => Dispatcher.Invoke(ShowWidget));
        menu.Items.Add("Refresh", null, (_, _) => Dispatcher.InvokeAsync(_viewModel.RefreshAsync));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var topmostItem = new System.Windows.Forms.ToolStripMenuItem("Always on top")
        {
            Checked = Topmost,
            CheckOnClick = true,
        };
        topmostItem.CheckedChanged += (_, _) => Dispatcher.Invoke(() => Topmost = topmostItem.Checked);
        menu.Items.Add(topmostItem);

        var autostartItem = new System.Windows.Forms.ToolStripMenuItem("Start with Windows")
        {
            Checked = _settingsService.IsAutoStartEnabled(),
            CheckOnClick = true,
        };
        autostartItem.CheckedChanged += (_, _) => Dispatcher.Invoke(() =>
        {
            if (_suppressAutostartEvent)
            {
                return;
            }

            try
            {
                _settingsService.SetAutoStart(autostartItem.Checked);
            }
            catch (Exception exception)
            {
                _suppressAutostartEvent = true;
                try
                {
                    autostartItem.Checked = !autostartItem.Checked;
                }
                finally
                {
                    _suppressAutostartEvent = false;
                }
                System.Windows.MessageBox.Show(
                    exception.Message,
                    "AI Limits",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        });
        menu.Items.Add(autostartItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.InvokeAsync(ExitAsync));

        var icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = LoadApplicationIcon(),
            Text = "AI Limits: Codex + Claude",
            ContextMenuStrip = menu,
        };
        icon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowWidget);
        return icon;
    }

    private void ShowWidget()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async Task ExitAsync()
    {
        if (_exitRequested)
        {
            return;
        }

        _exitRequested = true;
        _refreshTimer.Stop();
        SaveSettings();
        _trayIcon.Visible = false;
        var applicationIcon = _trayIcon.Icon;
        _trayIcon.Icon = null;
        _trayIcon.Dispose();
        applicationIcon?.Dispose();
        await _viewModel.DisposeAsync();
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void RestorePosition(AppSettings settings)
    {
        if (settings.Left is not double left || settings.Top is not double top)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var widgetWidth = WidgetSurface.Width * _widgetScale;
        if (left < SystemParameters.VirtualScreenLeft - widgetWidth ||
            left > SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth ||
            top < SystemParameters.VirtualScreenTop - 80 ||
            top > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
    }

    private void SaveSettings() => _settingsService.Save(new AppSettings
    {
        Left = Left,
        Top = Top,
        Topmost = Topmost,
        MiniMode = _viewModel.IsMiniMode,
        WidgetScale = _widgetScale,
    });

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsMiniMode))
        {
            ApplyMiniModeLayout();
            SaveSettings();
        }
    }

    private void ApplyMiniModeLayout()
    {
        WidgetSurface.Width = _viewModel.IsMiniMode ? MiniModeWidth : FullModeWidth;
    }

    private void RestoreScale(AppSettings settings)
    {
        SetWidgetScale(settings.WidgetScale ?? 1);
    }

    private void SetWidgetScale(double scale)
    {
        if (!double.IsFinite(scale))
        {
            scale = 1;
        }

        _widgetScale = Math.Clamp(scale, MinimumWidgetScale, MaximumWidgetScale);
        WidgetScaleTransform.ScaleX = _widgetScale;
        WidgetScaleTransform.ScaleY = _widgetScale;
    }

    private static System.Drawing.Icon LoadApplicationIcon()
    {
        var uri = new Uri("pack://application:,,,/Assets/app-icon.ico", UriKind.Absolute);
        var resource = System.Windows.Application.GetResourceStream(uri)
            ?? throw new InvalidOperationException("The application icon resource was not found.");
        using var stream = resource.Stream;
        using var icon = new System.Drawing.Icon(stream);
        return (System.Drawing.Icon)icon.Clone();
    }
}
