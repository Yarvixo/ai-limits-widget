namespace AiLimitsWidget.Core;

/// <summary>
/// Where the widget keeps its own files.
/// </summary>
/// <remarks>
/// The folder is in the root of the user profile on purpose, not in %LOCALAPPDATA%:
/// packaged (MSIX) apps get their writes to AppData redirected into a private package
/// folder. A Claude Code session that runs inside a packaged desktop app would then write
/// its status-line snapshot somewhere the widget cannot see. The profile root is not redirected.
/// </remarks>
public static class AppPaths
{
    public const string DataDirectoryVariable = "AI_LIMITS_DATA_DIR";
    public const string CodexPathVariable = "AI_LIMITS_CODEX_PATH";

    public static string DataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(DataDirectoryVariable);
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                return overridden.Trim();
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".ai-limits-widget");
        }
    }

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public static string ClaudeSnapshotPath => Path.Combine(DataDirectory, "claude-rate-limits.json");

    /// <summary>The Codex executable: AI_LIMITS_CODEX_PATH if set, otherwise "codex" from PATH.</summary>
    public static string CodexExecutable
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(CodexPathVariable);
            return string.IsNullOrWhiteSpace(overridden) ? "codex" : overridden.Trim().Trim('"');
        }
    }
}
