// Checks both data sources without opening the window and prints what the cards would show.
using AiLimitsWidget.Core;
using AiLimitsWidget.Core.Claude;
using AiLimitsWidget.Core.Codex;

await RunAsync("Codex", async () =>
{
    await using var provider = new CodexAppServerProvider();
    return await provider.GetQuotaAsync();
});

await RunAsync("Claude", () => new ClaudeStatusLineProvider().GetQuotaAsync());

static async Task RunAsync(string provider, Func<Task<ProviderQuotaSnapshot>> load)
{
    try
    {
        var snapshot = await load();
        var status = snapshot.Notice ?? snapshot.Plan ?? "plan unknown";
        Console.WriteLine($"{provider}: OK ({status}{(snapshot.IsStale ? ", stale" : string.Empty)})");
        foreach (var window in snapshot.Windows)
        {
            Console.WriteLine(
                $"  {window.Label}: {window.UsedPercent:0.#}% used; resets {window.ResetsAt?.ToLocalTime():g}");
        }
    }
    catch (Exception exception)
    {
        Console.WriteLine($"{provider}: ERROR - {exception.Message}");
    }
}
