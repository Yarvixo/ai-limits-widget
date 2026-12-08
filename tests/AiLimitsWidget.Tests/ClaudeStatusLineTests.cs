using AiLimitsWidget.Core;
using AiLimitsWidget.Core.Claude;

namespace AiLimitsWidget.Tests;

[TestClass]
public sealed class ClaudeStatusLineTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    // Shaped like the documented status-line input; every value is made up.
    private const string FullInput = """
        {
          "session_id": "00000000-0000-0000-0000-000000000000",
          "transcript_path": "C:/example/transcript.jsonl",
          "cwd": "C:/example/project",
          "model": { "id": "example-model", "display_name": "Example" },
          "workspace": {
            "current_dir": "C:/example/project",
            "project_dir": "C:/example/project",
            "repo": { "host": "example.com", "owner": "example-owner", "name": "example-repo" }
          },
          "version": "0.0.0",
          "cost": { "total_cost_usd": 1.23 },
          "rate_limits": {
            "five_hour": { "used_percentage": 23.5, "resets_at": 1800003600 },
            "seven_day": { "used_percentage": 41,   "resets_at": 1800400000 }
          }
        }
        """;

    [TestMethod]
    public void Extract_KeepsOnlyTheLimitNumbers()
    {
        var record = ClaudeStatusLine.ExtractRateLimits(FullInput, Now);

        Assert.IsNotNull(record);
        Assert.AreEqual(Now.ToUnixTimeSeconds(), record.CapturedAt);
        Assert.AreEqual(23.5, record.FiveHour!.UsedPercentage);
        Assert.AreEqual(1_800_003_600, record.FiveHour.ResetsAt);
        Assert.AreEqual(41, record.SevenDay!.UsedPercentage);
        Assert.IsNull(record.SpendLimit);

        var stored = ClaudeStatusLine.Serialize(record);
        foreach (var leaked in new[] { "session", "transcript", "example", "cwd", "cost", "model", "repo" })
        {
            Assert.IsFalse(stored.Contains(leaked, StringComparison.OrdinalIgnoreCase), $"Stored file contains '{leaked}'.");
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("""{ "session_id": "x" }""")]
    [DataRow("""{ "rate_limits": null }""")]
    [DataRow("""{ "rate_limits": {} }""")]
    [DataRow("""{ "rate_limits": { "five_hour": { "resets_at": 1800003600 } } }""")]
    public void Extract_ReturnsNull_WhenThereIsNoUsableWindow(string input) =>
        Assert.IsNull(ClaudeStatusLine.ExtractRateLimits(input, Now));

    [TestMethod]
    public void Extract_ReadsSpendLimitPercentAndPeriodOnly()
    {
        var record = ClaudeStatusLine.ExtractRateLimits("""
            { "rate_limits": { "spend_limit": {
                "used_percentage": 120, "resets_at": 1800900000,
                "used_usd": 600, "limit_usd": 500, "period": "monthly" } } }
            """, Now);

        Assert.IsNotNull(record);
        Assert.AreEqual(120, record.SpendLimit!.UsedPercentage);
        Assert.AreEqual("monthly", record.SpendLimit.Period);
        StringAssert.DoesNotMatch(ClaudeStatusLine.Serialize(record), new System.Text.RegularExpressions.Regex("usd"));

        var window = ClaudeStatusLine.ToSnapshot(record, Now).Windows.Single();
        Assert.AreEqual("Monthly spend limit", window.Label);
        Assert.AreEqual(100, window.UsedPercent);
    }

    [TestMethod]
    public void ToSnapshot_MapsWindowsForTheCard()
    {
        var record = ClaudeStatusLine.ExtractRateLimits(FullInput, Now.AddMinutes(-3))!;
        var snapshot = ClaudeStatusLine.ToSnapshot(record, Now);

        Assert.AreEqual("Claude", snapshot.Provider);
        Assert.IsFalse(snapshot.IsStale);
        Assert.AreEqual("as of 3 min ago", snapshot.Notice);
        Assert.AreEqual(2, snapshot.Windows.Count);
        Assert.AreEqual("Session", snapshot.Windows[0].Label);
        Assert.IsTrue(snapshot.Windows[0].IsFiveHourWindow);
        Assert.AreEqual("Weekly", snapshot.Windows[1].Label);
        Assert.AreEqual(QuotaWindow.WeekMinutes, snapshot.Windows[1].WindowDurationMinutes);
    }

    [TestMethod]
    public void ToSnapshot_MarksOldDataAsStale()
    {
        var record = ClaudeStatusLine.ExtractRateLimits(FullInput, Now.AddMinutes(-40))!;
        Assert.IsTrue(ClaudeStatusLine.ToSnapshot(record, Now).IsStale);
    }

    [TestMethod]
    public void ToSnapshot_DropsWindowsThatHaveResetSinceTheReport()
    {
        var record = ClaudeStatusLine.ExtractRateLimits(FullInput, Now)!;

        // Two hours later the 5-hour window (resets at Now + 1 h) is over; the weekly one is not.
        var snapshot = ClaudeStatusLine.ToSnapshot(record, Now.AddHours(2));
        Assert.AreEqual("Weekly", snapshot.Windows.Single().Label);

        // Once every window has reset there is nothing truthful to show.
        Assert.ThrowsException<InvalidOperationException>(() => ClaudeStatusLine.ToSnapshot(record, Now.AddDays(30)));
    }

    [TestMethod]
    public void StatusText_IsShortAndRounded()
    {
        var record = ClaudeStatusLine.ExtractRateLimits(FullInput, Now);
        Assert.AreEqual("5h 24% | 7d 41%", ClaudeStatusLine.FormatStatusText(record));
        Assert.AreEqual(string.Empty, ClaudeStatusLine.FormatStatusText(null));
    }

    [TestMethod]
    public void Store_RoundTripsThroughAFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ai-limits-tests-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "claude-rate-limits.json");
        try
        {
            Assert.IsNull(ClaudeSnapshotStore.Read(path));

            var record = ClaudeStatusLine.ExtractRateLimits(FullInput, Now)!;
            ClaudeSnapshotStore.Write(path, record);
            ClaudeSnapshotStore.Write(path, record);

            var loaded = ClaudeSnapshotStore.Read(path);
            Assert.IsNotNull(loaded);
            Assert.AreEqual(record.CapturedAt, loaded.CapturedAt);
            Assert.AreEqual(record.FiveHour!.UsedPercentage, loaded.FiveHour!.UsedPercentage);
            Assert.AreEqual(record.SevenDay!.ResetsAt, loaded.SevenDay!.ResetsAt);
            Assert.AreEqual(1, Directory.GetFiles(directory).Length, "Temporary files were left behind.");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task Provider_ExplainsSetup_WhenNoFileExists()
    {
        var provider = new ClaudeStatusLineProvider(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "none.json"));
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => provider.GetQuotaAsync());
        StringAssert.Contains(error.Message, "statusLine");
    }
}
