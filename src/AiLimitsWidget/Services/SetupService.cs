using System.Diagnostics;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using AiLimitsWidget.Core;

namespace AiLimitsWidget.Services;

public static class SetupService
{
    public const string BridgeFileName = "ai-limits-claude-statusline.exe";

    /// <summary>
    /// Opens a PowerShell window with the official interactive <c>codex login</c>.
    /// The sign-in happens entirely inside the Codex CLI; the widget sees none of it.
    /// </summary>
    public static void OpenCodexLogin()
    {
        var codex = AppPaths.CodexExecutable.Replace("'", "''");
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal,
        };
        startInfo.ArgumentList.Add("-NoExit");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(
            "$Host.UI.RawUI.WindowTitle = 'Codex login'; " +
            $"& '{codex}' login; " +
            "Write-Host ''; Write-Host 'You can close this window and press refresh in the widget.'");
        Process.Start(startInfo);
    }

    /// <summary>
    /// The <c>statusLine</c> entry for Claude Code's settings.json, pointing at the bridge
    /// next to the widget executable (or a placeholder path if it is not there).
    /// </summary>
    public static string BuildClaudeStatusLineSetting()
    {
        var bridgePath = Path.Combine(AppContext.BaseDirectory, BridgeFileName);
        if (!File.Exists(bridgePath))
        {
            bridgePath = "C:/path/to/" + BridgeFileName;
        }

        // Forward slashes work both in cmd and in the Git Bash that Claude Code may use on Windows.
        var command = $"\"{bridgePath.Replace('\\', '/')}\"";
        var setting = new Dictionary<string, object>
        {
            ["statusLine"] = new Dictionary<string, string>
            {
                ["type"] = "command",
                ["command"] = command,
            },
        };
        return JsonSerializer.Serialize(setting, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }
}
