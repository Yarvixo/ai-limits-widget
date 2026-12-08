using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using AiLimitsWidget.Core;
using AiLimitsWidget.Core.Claude;
using AiLimitsWidget.Core.Codex;
using AiLimitsWidget.Infrastructure;
using AiLimitsWidget.Services;

namespace AiLimitsWidget.ViewModels;

public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly CodexAppServerProvider _codexProvider = new();
    private readonly ClaudeStatusLineProvider _claudeProvider = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private bool _isRefreshing;
    private bool _isMiniMode;
    private string _updatedText = "Connecting…";
    private string _claudeSetupHint = string.Empty;

    public MainViewModel()
    {
        Codex = new ProviderStatusViewModel(_codexProvider.Name, _codexProvider.Owner);
        Claude = new ProviderStatusViewModel(_claudeProvider.Name, _claudeProvider.Owner);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsRefreshing);
        CodexLoginCommand = new RelayCommand(SetupService.OpenCodexLogin);
        CopyClaudeSetupCommand = new RelayCommand(CopyClaudeSetup);
    }

    public ProviderStatusViewModel Codex { get; }

    public ProviderStatusViewModel Claude { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand CodexLoginCommand { get; }

    public RelayCommand CopyClaudeSetupCommand { get; }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    public bool IsIdle => !IsRefreshing;

    public bool IsMiniMode
    {
        get => _isMiniMode;
        set
        {
            if (SetProperty(ref _isMiniMode, value))
            {
                Codex.SetMiniMode(value);
                Claude.SetMiniMode(value);
                OnPropertyChanged(nameof(IsFullMode));
            }
        }
    }

    public bool IsFullMode => !IsMiniMode;

    public string UpdatedText
    {
        get => _updatedText;
        private set => SetProperty(ref _updatedText, value);
    }

    public string ClaudeSetupHint
    {
        get => _claudeSetupHint;
        private set => SetProperty(ref _claudeSetupHint, value);
    }

    public async Task RefreshAsync()
    {
        if (!await _refreshGate.WaitAsync(0))
        {
            return;
        }

        IsRefreshing = true;
        try
        {
            var codexTask = LoadProviderAsync(_codexProvider, Codex);
            var claudeTask = LoadProviderAsync(_claudeProvider, Claude);
            await Task.WhenAll(codexTask, claudeTask);
            UpdatedText = $"Updated at {DateTime.Now:HH:mm}";
        }
        finally
        {
            IsRefreshing = false;
            _refreshGate.Release();
        }
    }

    private void CopyClaudeSetup()
    {
        try
        {
            System.Windows.Clipboard.SetText(SetupService.BuildClaudeStatusLineSetting());
            ClaudeSetupHint = "Copied. Paste it into Claude Code's settings.json.";
        }
        catch (Exception exception)
        {
            ClaudeSetupHint = GetFriendlyMessage(exception);
        }
    }

    private static async Task LoadProviderAsync(IQuotaProvider provider, ProviderStatusViewModel target)
    {
        target.SetLoading();
        try
        {
            target.Apply(await provider.GetQuotaAsync());
        }
        catch (Exception exception)
        {
            target.SetError(GetFriendlyMessage(exception));
        }
    }

    private static string GetFriendlyMessage(Exception exception)
    {
        var current = exception;
        while (current.InnerException is not null &&
               current.Message.StartsWith("One or more errors", StringComparison.OrdinalIgnoreCase))
        {
            current = current.InnerException;
        }

        var message = current.Message.Trim();
        return message.Length > 220 ? message[..217] + "…" : message;
    }

    public async ValueTask DisposeAsync()
    {
        await _codexProvider.DisposeAsync();
        _refreshGate.Dispose();
    }
}

public sealed class ProviderStatusViewModel : ObservableObject
{
    private readonly List<QuotaWindow> _allQuotas = [];
    private string _statusText = "Waiting for data";
    private string _errorText = string.Empty;
    private bool _isLoading;
    private bool _hasError;
    private bool _isMiniMode;

    public ProviderStatusViewModel(string name, string owner)
    {
        Name = name;
        Owner = owner;
    }

    public string Name { get; }

    public string Owner { get; }

    public ObservableCollection<QuotaWindowViewModel> Quotas { get; } = [];

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool HasError
    {
        get => _hasError;
        private set
        {
            if (SetProperty(ref _hasError, value))
            {
                OnPropertyChanged(nameof(IsReady));
            }
        }
    }

    public bool IsReady => !HasError;

    public void SetLoading()
    {
        IsLoading = true;
        if (Quotas.Count == 0)
        {
            StatusText = "Loading limits…";
        }
    }

    public void Apply(ProviderQuotaSnapshot snapshot)
    {
        _allQuotas.Clear();
        _allQuotas.AddRange(snapshot.Windows);
        RefreshVisibleQuotas();

        HasError = false;
        ErrorText = string.Empty;
        IsLoading = false;
        var status = snapshot.Notice ??
                     (string.IsNullOrWhiteSpace(snapshot.Plan) ? "Connected" : snapshot.Plan);
        StatusText = snapshot.IsStale ? $"{status} · stale" : status;
    }

    public void SetError(string message)
    {
        _allQuotas.Clear();
        Quotas.Clear();
        HasError = true;
        IsLoading = false;
        StatusText = "No data";
        ErrorText = message;
    }

    public void SetMiniMode(bool enabled)
    {
        if (_isMiniMode == enabled)
        {
            return;
        }

        _isMiniMode = enabled;
        RefreshVisibleQuotas();
    }

    private void RefreshVisibleQuotas()
    {
        Quotas.Clear();
        foreach (var window in QuotaLabels.Visible(_allQuotas, _isMiniMode))
        {
            Quotas.Add(new QuotaWindowViewModel(window));
        }
    }
}

public sealed class QuotaWindowViewModel
{
    private static readonly SolidColorBrush HealthyBrush = CreateBrush("#57D3A0");
    private static readonly SolidColorBrush WarningBrush = CreateBrush("#F0B45C");
    private static readonly SolidColorBrush CriticalBrush = CreateBrush("#FF6B79");

    public QuotaWindowViewModel(QuotaWindow quota)
    {
        Label = quota.Label;
        UsedPercent = Math.Clamp(quota.UsedPercent, 0, 100);
        UsedText = $"{UsedPercent:0}%";
        ResetText = FormatReset(quota.ResetsAt);
        AccentBrush = UsedPercent switch
        {
            <= 50 => HealthyBrush,
            <= 80 => WarningBrush,
            _ => CriticalBrush,
        };
    }

    public string Label { get; }

    public double UsedPercent { get; }

    public string UsedText { get; }

    public string ResetText { get; }

    public SolidColorBrush AccentBrush { get; }

    private static string FormatReset(DateTimeOffset? resetsAt)
    {
        if (resetsAt is null)
        {
            return "reset time unknown";
        }

        var remaining = resetsAt.Value - DateTimeOffset.Now;
        if (remaining <= TimeSpan.Zero)
        {
            return "resets now";
        }

        if (remaining.TotalDays >= 1)
        {
            return $"resets in {(int)remaining.TotalDays} d {remaining.Hours} h";
        }

        if (remaining.TotalHours >= 1)
        {
            return $"resets in {(int)remaining.TotalHours} h {remaining.Minutes} min";
        }

        return $"resets in {Math.Max(1, remaining.Minutes)} min";
    }

    private static SolidColorBrush CreateBrush(string color)
    {
        var brush = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
