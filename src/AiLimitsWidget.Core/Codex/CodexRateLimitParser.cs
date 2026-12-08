using System.Text.Json;

namespace AiLimitsWidget.Core.Codex;

/// <summary>
/// Turns the result of the Codex App Server method <c>account/rateLimits/read</c>
/// (GetAccountRateLimitsResponse) into quota windows.
/// </summary>
/// <remarks>
/// The response has a multi-bucket view, <c>rateLimitsByLimitId</c>, keyed by limit id
/// (for example <c>codex</c>), and a backward-compatible single bucket, <c>rateLimits</c>.
/// Each bucket may carry a <c>primary</c> and a <c>secondary</c> window with
/// <c>usedPercent</c>, <c>windowDurationMins</c> and <c>resetsAt</c> (Unix seconds).
/// </remarks>
public static class CodexRateLimitParser
{
    public const string ProviderName = "Codex";

    public static ProviderQuotaSnapshot Parse(JsonElement result, DateTimeOffset now)
    {
        var windows = new List<QuotaWindow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? plan = null;

        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("rateLimitsByLimitId", out var map) &&
            map.ValueKind == JsonValueKind.Object)
        {
            foreach (var bucket in map.EnumerateObject())
            {
                AddBucketWindows(bucket.Name, bucket.Value, windows, seen, ref plan);
            }
        }

        if (windows.Count == 0 &&
            result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("rateLimits", out var single) &&
            single.ValueKind == JsonValueKind.Object)
        {
            AddBucketWindows("codex", single, windows, seen, ref plan);
        }

        if (windows.Count == 0)
        {
            throw new InvalidOperationException(
                "Codex returned no active limit windows. Check that you are signed in to Codex.");
        }

        return new ProviderQuotaSnapshot(
            ProviderName,
            plan,
            windows.OrderBy(window => window.ResetsAt ?? DateTimeOffset.MaxValue).ToArray(),
            now);
    }

    private static void AddBucketWindows(
        string bucketId,
        JsonElement bucket,
        ICollection<QuotaWindow> windows,
        ISet<string> seen,
        ref string? plan)
    {
        if (bucket.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        plan ??= GetString(bucket, "planType");
        var bucketName = GetString(bucket, "limitName");
        AddWindow("primary");
        AddWindow("secondary");

        void AddWindow(string windowName)
        {
            if (!bucket.TryGetProperty(windowName, out var window) || window.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!window.TryGetProperty("usedPercent", out var usedElement) ||
                usedElement.ValueKind != JsonValueKind.Number ||
                !usedElement.TryGetDouble(out var usedPercent))
            {
                return;
            }

            var duration = window.TryGetProperty("windowDurationMins", out var durationElement) &&
                           durationElement.ValueKind == JsonValueKind.Number &&
                           durationElement.TryGetInt32(out var durationMinutes)
                ? durationMinutes
                : 0;
            var resetsAt = window.TryGetProperty("resetsAt", out var resetElement) &&
                           resetElement.ValueKind == JsonValueKind.Number &&
                           resetElement.TryGetInt64(out var resetSeconds)
                ? DateTimeOffset.FromUnixTimeSeconds(resetSeconds)
                : (DateTimeOffset?)null;

            // The same window can be reported by more than one bucket; show it once.
            var uniqueKey = $"{duration}:{resetsAt?.ToUnixTimeSeconds()}:{Math.Round(usedPercent, 1)}";
            if (!seen.Add(uniqueKey))
            {
                return;
            }

            windows.Add(new QuotaWindow(
                $"{bucketId}:{windowName}",
                FormatLabel(bucketName, bucketId, duration),
                Math.Clamp(usedPercent, 0, 100),
                resetsAt,
                duration > 0 ? duration : null));
        }
    }

    private static string FormatLabel(string? bucketName, string bucketId, int durationMinutes)
    {
        if (!string.IsNullOrWhiteSpace(bucketName) &&
            !string.Equals(bucketName, bucketId, StringComparison.OrdinalIgnoreCase))
        {
            return bucketName.Replace('_', ' ');
        }

        var fallback = bucketId.Equals("codex", StringComparison.OrdinalIgnoreCase) ? "Main limit" : bucketId;
        return QuotaLabels.ForDuration(durationMinutes, fallback);
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
