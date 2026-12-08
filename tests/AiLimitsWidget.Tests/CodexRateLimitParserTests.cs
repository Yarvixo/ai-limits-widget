using System.Text.Json;
using AiLimitsWidget.Core;
using AiLimitsWidget.Core.Codex;

namespace AiLimitsWidget.Tests;

[TestClass]
public sealed class CodexRateLimitParserTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static ProviderQuotaSnapshot Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return CodexRateLimitParser.Parse(document.RootElement, Now);
    }

    [TestMethod]
    public void MultiBucketResponse_GivesSessionAndWeeklyWindows()
    {
        var snapshot = Parse("""
            {
              "rateLimits": { "limitId": "codex", "primary": { "usedPercent": 1 } },
              "rateLimitsByLimitId": {
                "codex": {
                  "limitId": "codex",
                  "limitName": null,
                  "planType": "plus",
                  "primary":   { "usedPercent": 65, "windowDurationMins": 300,   "resetsAt": 1800003600 },
                  "secondary": { "usedPercent": 10, "windowDurationMins": 10080, "resetsAt": 1800300000 }
                }
              }
            }
            """);

        Assert.AreEqual("Codex", snapshot.Provider);
        Assert.AreEqual("plus", snapshot.Plan);
        Assert.AreEqual(2, snapshot.Windows.Count);

        var session = snapshot.Windows[0];
        Assert.AreEqual("Session", session.Label);
        Assert.AreEqual(65, session.UsedPercent);
        Assert.AreEqual(300, session.WindowDurationMinutes);
        Assert.IsTrue(session.IsFiveHourWindow);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1_800_003_600), session.ResetsAt);

        var weekly = snapshot.Windows[1];
        Assert.AreEqual("Weekly", weekly.Label);
        Assert.AreEqual(10, weekly.UsedPercent);
        Assert.IsFalse(weekly.IsFiveHourWindow);
    }

    [TestMethod]
    public void FallsBackToSingleBucket_WhenMultiBucketViewIsMissing()
    {
        var snapshot = Parse("""
            {
              "rateLimits": {
                "planType": "pro",
                "primary": { "usedPercent": 42, "windowDurationMins": 300, "resetsAt": 1800001000 },
                "secondary": null
              },
              "rateLimitsByLimitId": null
            }
            """);

        Assert.AreEqual("pro", snapshot.Plan);
        Assert.AreEqual(1, snapshot.Windows.Count);
        Assert.AreEqual("codex:primary", snapshot.Windows[0].Id);
        Assert.AreEqual(42, snapshot.Windows[0].UsedPercent);
    }

    [TestMethod]
    public void NamedBucket_UsesItsLimitNameAsLabel()
    {
        var snapshot = Parse("""
            {
              "rateLimits": {},
              "rateLimitsByLimitId": {
                "codex_other": {
                  "limitName": "code_review",
                  "primary": { "usedPercent": 5, "windowDurationMins": 10080, "resetsAt": 1800400000 }
                }
              }
            }
            """);

        Assert.AreEqual("code review", snapshot.Windows.Single().Label);
    }

    [TestMethod]
    public void SameWindowInTwoBuckets_IsShownOnce()
    {
        var snapshot = Parse("""
            {
              "rateLimits": {},
              "rateLimitsByLimitId": {
                "codex":  { "primary": { "usedPercent": 20, "windowDurationMins": 300, "resetsAt": 1800002000 } },
                "codex2": { "primary": { "usedPercent": 20, "windowDurationMins": 300, "resetsAt": 1800002000 } }
              }
            }
            """);

        Assert.AreEqual(1, snapshot.Windows.Count);
    }

    [TestMethod]
    public void OutOfRangePercent_IsClamped_AndMissingResetIsAllowed()
    {
        var snapshot = Parse("""
            {
              "rateLimits": {
                "primary":   { "usedPercent": 130, "windowDurationMins": 300 },
                "secondary": { "usedPercent": -4,  "windowDurationMins": 10080, "resetsAt": 1800500000 }
              }
            }
            """);

        var session = snapshot.Windows.Single(window => window.IsFiveHourWindow);
        Assert.AreEqual(100, session.UsedPercent);
        Assert.IsNull(session.ResetsAt);
        Assert.AreEqual(0, snapshot.Windows.Single(window => !window.IsFiveHourWindow).UsedPercent);

        // Windows with a known reset come first.
        Assert.AreEqual("Weekly", snapshot.Windows[0].Label);
    }

    [TestMethod]
    public void WindowWithoutUsedPercent_IsIgnored()
    {
        Assert.ThrowsException<InvalidOperationException>(() => Parse("""
            { "rateLimits": { "primary": { "windowDurationMins": 300, "resetsAt": 1800001000 } } }
            """));
    }

    [TestMethod]
    public void EmptyResponse_ThrowsFriendlyError()
    {
        var error = Assert.ThrowsException<InvalidOperationException>(() => Parse("""{ "rateLimits": {} }"""));
        StringAssert.Contains(error.Message, "signed in to Codex");
    }

    [TestMethod]
    [DataRow(300, "Session")]
    [DataRow(720, "12-hour window")]
    [DataRow(4320, "3-day window")]
    [DataRow(10080, "Weekly")]
    [DataRow(0, "fallback")]
    public void DurationLabels(int minutes, string expected) =>
        Assert.AreEqual(expected, QuotaLabels.ForDuration(minutes, "fallback"));

    [TestMethod]
    public void MiniMode_KeepsOnlyFiveHourWindows()
    {
        QuotaWindow[] windows =
        [
            new("session", "Session", 25, Now.AddHours(2), 300),
            new("weekly", "Weekly", 10, Now.AddDays(5), 10_080),
        ];

        Assert.AreEqual("session", QuotaLabels.Visible(windows, miniMode: true).Single().Id);
        Assert.AreEqual(2, QuotaLabels.Visible(windows, miniMode: false).Count());
    }
}
