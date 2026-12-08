namespace AiLimitsWidget.Core.Claude;

/// <summary>
/// Shows the Claude limits that Claude Code itself passed to its status-line command.
/// </summary>
/// <remarks>
/// This provider only reads the small file written by the status-line bridge
/// (<c>ai-limits-claude-statusline.exe</c>). It does not contact any server and does not
/// touch Claude Code's credentials or configuration. Because Claude Code pushes the data,
/// the card is only as fresh as the last status-line update of a running session.
/// </remarks>
public sealed class ClaudeStatusLineProvider : IQuotaProvider
{
    private readonly string _snapshotPath;

    public ClaudeStatusLineProvider(string? snapshotPath = null)
    {
        _snapshotPath = snapshotPath ?? AppPaths.ClaudeSnapshotPath;
    }

    public string Name => ClaudeStatusLine.ProviderName;

    public string Owner => "ANTHROPIC";

    public Task<ProviderQuotaSnapshot> GetQuotaAsync(CancellationToken cancellationToken = default)
    {
        var record = ClaudeSnapshotStore.Read(_snapshotPath) ?? throw new InvalidOperationException(
            "No Claude data yet. Set the status-line bridge as Claude Code's statusLine command " +
            "(see README), then use Claude Code once.");
        return Task.FromResult(ClaudeStatusLine.ToSnapshot(record, DateTimeOffset.Now));
    }
}
