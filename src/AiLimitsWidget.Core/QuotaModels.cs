namespace AiLimitsWidget.Core;

/// <summary>One usage-limit window, e.g. the 5-hour session or the weekly limit.</summary>
public sealed record QuotaWindow(
    string Id,
    string Label,
    double UsedPercent,
    DateTimeOffset? ResetsAt,
    int? WindowDurationMinutes = null)
{
    public const int FiveHourMinutes = 300;
    public const int WeekMinutes = 7 * 24 * 60;

    public bool IsFiveHourWindow => WindowDurationMinutes == FiveHourMinutes;
}

/// <summary>Everything one provider reported in a single read.</summary>
public sealed record ProviderQuotaSnapshot(
    string Provider,
    string? Plan,
    IReadOnlyList<QuotaWindow> Windows,
    DateTimeOffset UpdatedAt,
    bool IsStale = false,
    string? Notice = null);

/// <summary>
/// A source of usage limits for one AI coding assistant.
/// Implementations must only use documented, official interfaces of the product
/// and must never read, refresh, store or send that product's credentials.
/// </summary>
public interface IQuotaProvider
{
    /// <summary>Product name shown on the card, e.g. "Codex".</summary>
    string Name { get; }

    /// <summary>Vendor caption shown above the name, e.g. "OPENAI".</summary>
    string Owner { get; }

    Task<ProviderQuotaSnapshot> GetQuotaAsync(CancellationToken cancellationToken = default);
}

public static class QuotaLabels
{
    /// <summary>A human label for a window that has no name of its own.</summary>
    public static string ForDuration(int durationMinutes, string fallback) => durationMinutes switch
    {
        > 0 and <= 360 => "Session",
        > 360 and < 2880 => $"{Math.Max(1, durationMinutes / 60)}-hour window",
        >= 8640 and <= 10_080 => "Weekly",
        >= 2880 => $"{Math.Max(1, durationMinutes / 1440)}-day window",
        _ => fallback,
    };

    /// <summary>The windows a card shows: all of them, or only the 5-hour ones in mini mode.</summary>
    public static IEnumerable<QuotaWindow> Visible(IEnumerable<QuotaWindow> windows, bool miniMode) =>
        windows.Where(window => !miniMode || window.IsFiveHourWindow);
}
