// Status-line bridge for Claude Code.
//
// Claude Code runs this program as its statusLine command and writes a JSON document to
// its stdin. The program keeps only the documented `rate_limits` numbers, saves them for
// the widget, and prints a short status text such as "5h 20% | 7d 10%".
//
// It reads nothing but stdin, contacts no server, and never touches credentials.
// It always exits with code 0 so a problem here cannot break Claude Code's status line.

using System.Text;
using AiLimitsWidget.Core;
using AiLimitsWidget.Core.Claude;

const int MaxInputCharacters = 4 * 1024 * 1024;

if (args.Any(argument => argument is "-h" or "--help" or "/?"))
{
    Console.WriteLine("""
        ai-limits-claude-statusline: forwards Claude Code's rate limits to AI Limits Widget.

        Use it as the statusLine command in Claude Code's settings.json:

          "statusLine": { "type": "command", "command": "\"C:/path/to/ai-limits-claude-statusline.exe\"" }

        Options:
          --quiet   print nothing (for calling it from your own status-line script)
          --help    show this text

        Data file: the folder in AI_LIMITS_DATA_DIR, or %USERPROFILE%\.ai-limits-widget
        """);
    return 0;
}

var quiet = args.Any(argument => argument is "-q" or "--quiet");

try
{
    using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
    var input = new StringBuilder();
    var buffer = new char[16 * 1024];
    int read;
    while (input.Length < MaxInputCharacters && (read = await reader.ReadAsync(buffer.AsMemory())) > 0)
    {
        input.Append(buffer, 0, read);
    }

    var record = ClaudeStatusLine.ExtractRateLimits(input.ToString(), DateTimeOffset.UtcNow);
    if (record is not null)
    {
        try
        {
            ClaudeSnapshotStore.Write(AppPaths.ClaudeSnapshotPath, record);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Keep the status line working even if the data folder is not writable.
        }
    }

    if (!quiet)
    {
        Console.Out.Write(ClaudeStatusLine.FormatStatusText(record));
    }
}
catch (Exception exception)
{
    if (!quiet)
    {
        Console.Out.Write($"ai-limits: {exception.GetType().Name}");
    }
}

return 0;
