using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiLimitsWidget.Core.Claude;

/// <summary>
/// The subset of Claude Code's status-line input that the widget keeps.
/// </summary>
/// <remarks>
/// Claude Code runs the command configured as <c>statusLine</c> in its settings and passes
/// it a JSON document on stdin. For Claude.ai subscribers that document has an optional
/// <c>rate_limits</c> object with <c>five_hour</c> and <c>seven_day</c> windows
/// (<c>used_percentage</c> 0-100, <c>resets_at</c> in Unix seconds), and behind a Claude
/// gateway a <c>spend_limit</c> window. Only those numbers are kept: no session id, paths,
/// model, repository or cost data leave the status-line process.
/// </remarks>
public sealed class ClaudeRateLimitRecord
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    /// <summary>When the status-line bridge received the data, Unix seconds.</summary>
    [JsonPropertyName("capturedAt")]
    public long CapturedAt { get; set; }

    [JsonPropertyName("fiveHour")]
    public ClaudeLimitWindow? FiveHour { get; set; }

    [JsonPropertyName("sevenDay")]
    public ClaudeLimitWindow? SevenDay { get; set; }

    [JsonPropertyName("spendLimit")]
    public ClaudeLimitWindow? SpendLimit { get; set; }

    [JsonIgnore]
    public bool HasAnyWindow => FiveHour is not null || SevenDay is not null || SpendLimit is not null;
}

public sealed class ClaudeLimitWindow
{
    [JsonPropertyName("usedPercentage")]
    public double UsedPercentage { get; set; }

    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("resetsAt")]
    public long? ResetsAt { get; set; }

    /// <summary>Only for the spend limit: "daily", "weekly" or "monthly".</summary>
    [JsonPropertyName("period")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Period { get; set; }
}

public static class ClaudeStatusLine
{
    public const string ProviderName = "Claude";

    /// <summary>Data older than this is shown as stale.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions FileOptions = new() { WriteIndented = true };

    /// <summary>
    /// Pulls the rate limits out of one status-line JSON document.
    /// Returns null when the document is not JSON or carries no limit window
    /// (API-key users, other providers, or before the first API response).
    /// </summary>
    public static ClaudeRateLimitRecord? ExtractRateLimits(string statusLineJson, DateTimeOffset capturedAt)
    {
        if (string.IsNullOrWhiteSpace(statusLineJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(statusLineJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("rate_limits", out var limits) ||
                limits.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var record = new ClaudeRateLimitRecord
            {
                CapturedAt = capturedAt.ToUnixTimeSeconds(),
                FiveHour = ReadWindow(limits, "five_hour", withPeriod: false),
                SevenDay = ReadWindow(limits, "seven_day", withPeriod: false),
                SpendLimit = ReadWindow(limits, "spend_limit", withPeriod: true),
            };
            return record.HasAnyWindow ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ClaudeLimitWindow? ReadWindow(JsonElement limits, string name, bool withPeriod)
    {
        if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!window.TryGetProperty("used_percentage", out var used) ||
            used.ValueKind != JsonValueKind.Number ||
            !used.TryGetDouble(out var usedPercentage) ||
            !double.IsFinite(usedPercentage))
        {
            return null;
        }

        long? resetsAt = window.TryGetProperty("resets_at", out var reset) &&
                         reset.ValueKind == JsonValueKind.Number &&
                         reset.TryGetDouble(out var resetSeconds) &&
                         double.IsFinite(resetSeconds)
            ? (long)resetSeconds
            : null;

        string? period = null;
        if (withPeriod &&
            window.TryGetProperty("period", out var periodElement) &&
            periodElement.ValueKind == JsonValueKind.String)
        {
            period = periodElement.GetString() switch
            {
                "daily" => "daily",
                "weekly" => "weekly",
                "monthly" => "monthly",
                _ => null,
            };
        }

        return new ClaudeLimitWindow { UsedPercentage = usedPercentage, ResetsAt = resetsAt, Period = period };
    }

    public static string Serialize(ClaudeRateLimitRecord record) => JsonSerializer.Serialize(record, FileOptions);

    public static ClaudeRateLimitRecord? Deserialize(string json)
    {
        try
        {
            var record = JsonSerializer.Deserialize<ClaudeRateLimitRecord>(json);
            return record is { Version: ClaudeRateLimitRecord.CurrentVersion } ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Converts a stored record into what the card shows. Windows whose reset time has
    /// passed are dropped: the stored figure no longer says anything about current usage.
    /// </summary>
    public static ProviderQuotaSnapshot ToSnapshot(ClaudeRateLimitRecord record, DateTimeOffset now)
    {
        var capturedAt = DateTimeOffset.FromUnixTimeSeconds(record.CapturedAt);
        var windows = new List<QuotaWindow>();
        Add("five_hour", "Session", record.FiveHour, QuotaWindow.FiveHourMinutes);
        Add("seven_day", "Weekly", record.SevenDay, QuotaWindow.WeekMinutes);
        if (record.SpendLimit is { } spend)
        {
            var label = spend.Period is null
                ? "Spend limit"
                : $"{char.ToUpperInvariant(spend.Period[0])}{spend.Period[1..]} spend limit";
            Add("spend_limit", label, spend, null);
        }

        if (windows.Count == 0)
        {
            throw new InvalidOperationException(
                "No current Claude data: every reported window has reset since Claude Code last " +
                "reported it. It updates while a Claude Code session is running.");
        }

        var age = now - capturedAt;
        var isStale = age > StaleAfter;
        return new ProviderQuotaSnapshot(
            ProviderName,
            null,
            windows.OrderBy(window => window.ResetsAt ?? DateTimeOffset.MaxValue).ToArray(),
            capturedAt,
            isStale,
            $"as of {FormatAge(age)}");

        void Add(string id, string label, ClaudeLimitWindow? window, int? durationMinutes)
        {
            if (window is null)
            {
                return;
            }

            DateTimeOffset? resetsAt = window.ResetsAt is { } seconds
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null;
            if (resetsAt is { } reset && reset <= now)
            {
                return;
            }

            windows.Add(new QuotaWindow(
                id,
                label,
                Math.Clamp(window.UsedPercentage, 0, 100),
                resetsAt,
                durationMinutes));
        }
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        if (age < TimeSpan.FromHours(1))
        {
            return $"{(int)age.TotalMinutes} min ago";
        }

        if (age < TimeSpan.FromDays(1))
        {
            return $"{(int)age.TotalHours} h ago";
        }

        return $"{(int)age.TotalDays} d ago";
    }

    /// <summary>The short text the bridge prints into Claude Code's status line.</summary>
    public static string FormatStatusText(ClaudeRateLimitRecord? record)
    {
        if (record is null)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        if (record.FiveHour is { } fiveHour)
        {
            parts.Add($"5h {Percent(fiveHour.UsedPercentage)}");
        }

        if (record.SevenDay is { } sevenDay)
        {
            parts.Add($"7d {Percent(sevenDay.UsedPercentage)}");
        }

        if (record.SpendLimit is { } spend)
        {
            parts.Add($"spend {Percent(spend.UsedPercentage)}");
        }

        return string.Join(" | ", parts);

        static string Percent(double value) =>
            Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + "%";
    }
}
