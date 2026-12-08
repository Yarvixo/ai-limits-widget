namespace AiLimitsWidget.Core.Claude;

/// <summary>
/// The file the status-line bridge writes and the widget reads.
/// Several Claude Code sessions may write it at once; each write goes to a temporary
/// file first and replaces the old one, so a reader never sees half a document.
/// </summary>
public static class ClaudeSnapshotStore
{
    public static void Write(string path, ClaudeRateLimitRecord record)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporaryPath, ClaudeStatusLine.Serialize(record));
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporaryPath, path, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    // Another session or the widget has the file open for a moment.
                    Thread.Sleep(20);
                }
                catch (UnauthorizedAccessException) when (attempt < 5)
                {
                    Thread.Sleep(20);
                }
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public static ClaudeRateLimitRecord? Read(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return File.Exists(path) ? ClaudeStatusLine.Deserialize(File.ReadAllText(path)) : null;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(20);
            }
        }
    }
}
