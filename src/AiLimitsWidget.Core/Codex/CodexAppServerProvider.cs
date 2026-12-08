using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiLimitsWidget.Core.Codex;

/// <summary>
/// Reads Codex usage limits through the official Codex CLI.
/// </summary>
/// <remarks>
/// Starts <c>codex app-server --listen stdio://</c> as a child process and speaks its
/// JSON-RPC protocol (one JSON message per line) over stdin/stdout:
/// <c>initialize</c>, the <c>initialized</c> notification, then <c>account/rateLimits/read</c>.
/// The Codex process signs in with its own stored session; this class never opens,
/// reads, refreshes or copies any Codex credential file or token.
/// </remarks>
public sealed class CodexAppServerProvider : IQuotaProvider, IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private Process? _process;
    private StreamWriter? _input;
    private long _requestId;
    private bool _initialized;
    private string? _lastError;

    public string Name => CodexRateLimitParser.ProviderName;

    public string Owner => "OPENAI";

    public async Task<ProviderQuotaSnapshot> GetQuotaAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await EnsureStartedAsync(cancellationToken);
            var result = await SendRequestAsync("account/rateLimits/read", null, cancellationToken);
            return CodexRateLimitParser.Parse(result, DateTimeOffset.Now);
        }
        catch
        {
            await ResetAsync();
            throw;
        }
    }

    private async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (_initialized && _process is { HasExited: false })
        {
            return;
        }

        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized && _process is { HasExited: false })
            {
                return;
            }

            await ResetCoreAsync();

            var startInfo = CreateStartInfo(AppPaths.CodexExecutable, "app-server", "--listen", "stdio://");
            _process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start the Codex CLI.");
            _input = _process.StandardInput;
            _input.AutoFlush = true;
            _ = ReadLoopAsync(_process, _process.StandardOutput, _process.StandardError);

            await SendRequestAsync(
                "initialize",
                new JsonObject
                {
                    ["clientInfo"] = new JsonObject
                    {
                        ["name"] = "ai-limits-widget",
                        ["title"] = "AI Limits Widget",
                        ["version"] = "0.1.0",
                    },
                    ["capabilities"] = new JsonObject
                    {
                        // The widget only reads limits; skip conversation events.
                        ["optOutNotificationMethods"] = new JsonArray(
                            "thread/started",
                            "thread/status/changed",
                            "item/started",
                            "item/completed"),
                    },
                },
                cancellationToken);

            await SendNotificationAsync("initialized", new JsonObject(), cancellationToken);
            _initialized = true;
        }
        catch (Exception exception)
        {
            var detail = string.IsNullOrWhiteSpace(_lastError) ? exception.Message : _lastError;
            await ResetCoreAsync();
            throw new InvalidOperationException($"Codex is not available: {detail}", exception);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Builds a start command for the Codex CLI. A bare name is looked up on PATH;
    /// npm installs Codex as a .cmd shim, which has to be run through cmd.exe.
    /// </summary>
    internal static ProcessStartInfo CreateStartInfo(string executable, params string[] arguments)
    {
        var resolved = ResolveOnPath(executable) ?? executable;
        var isBatch = resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                      resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

        var startInfo = new ProcessStartInfo
        {
            FileName = isBatch ? "cmd.exe" : resolved,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (isBatch)
        {
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(resolved);
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    internal static string? ResolveOnPath(string executable)
    {
        if (Path.IsPathRooted(executable) || executable.Contains(Path.DirectorySeparatorChar) ||
            executable.Contains(Path.AltDirectorySeparatorChar))
        {
            return File.Exists(executable) ? executable : null;
        }

        var extensions = Path.HasExtension(executable) ? [string.Empty] : new[] { ".exe", ".cmd", ".bat" };
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), executable + extension);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry; skip it.
                }
            }
        }

        return null;
    }

    private async Task<JsonElement> SendRequestAsync(
        string method,
        JsonNode? parameters,
        CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _requestId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion))
        {
            throw new InvalidOperationException("Could not register the Codex request.");
        }

        var request = new JsonObject
        {
            ["method"] = method,
            ["id"] = id,
        };
        if (parameters is not null)
        {
            request["params"] = parameters;
        }

        try
        {
            await WriteMessageAsync(request, cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            return await completion.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private Task SendNotificationAsync(string method, JsonNode parameters, CancellationToken cancellationToken)
    {
        var notification = new JsonObject
        {
            ["method"] = method,
            ["params"] = parameters,
        };
        return WriteMessageAsync(notification, cancellationToken);
    }

    private async Task WriteMessageAsync(JsonObject message, CancellationToken cancellationToken)
    {
        if (_input is null || _process is null || _process.HasExited)
        {
            throw new InvalidOperationException("The Codex App Server process is not running.");
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await _input.WriteLineAsync(message.ToJsonString()).WaitAsync(cancellationToken);
            await _input.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync(Process process, StreamReader output, StreamReader error)
    {
        var errorTask = Task.Run(async () =>
        {
            while (await error.ReadLineAsync() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    _lastError = line.Trim();
                }
            }
        });

        try
        {
            while (await output.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (!root.TryGetProperty("id", out var idElement) ||
                        idElement.ValueKind != JsonValueKind.Number ||
                        !idElement.TryGetInt64(out var id) ||
                        !_pending.TryGetValue(id, out var completion))
                    {
                        // Notifications and server requests are not needed here.
                        continue;
                    }

                    if (root.TryGetProperty("error", out var errorElement))
                    {
                        var message = errorElement.ValueKind == JsonValueKind.Object &&
                                      errorElement.TryGetProperty("message", out var messageElement)
                            ? messageElement.GetString()
                            : errorElement.GetRawText();
                        completion.TrySetException(new InvalidOperationException(message ?? "Codex App Server error."));
                    }
                    else if (root.TryGetProperty("result", out var resultElement))
                    {
                        completion.TrySetResult(resultElement.Clone());
                    }
                }
                catch (JsonException)
                {
                    // The App Server speaks JSONL; ignore any non-protocol diagnostic line.
                }
            }

            if (!process.HasExited)
            {
                await process.WaitForExitAsync();
            }
        }
        catch (Exception exception)
        {
            FailPending(exception);
        }
        finally
        {
            await errorTask;
            FailPending(new InvalidOperationException(
                string.IsNullOrWhiteSpace(_lastError)
                    ? "The Codex App Server exited."
                    : _lastError));
        }
    }

    private void FailPending(Exception exception)
    {
        foreach (var completion in _pending.Values)
        {
            completion.TrySetException(exception);
        }
    }

    private async Task ResetAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            await ResetCoreAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task ResetCoreAsync()
    {
        _initialized = false;
        var process = _process;
        _process = null;
        _input = null;

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
            catch
            {
                // The process may already be gone.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _lifecycleGate.Dispose();
        _writeGate.Dispose();
    }
}
