using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using SmartVoiceAgent.Core.Interfaces;
using SmartVoiceAgent.Core.Models.Skills;
using SmartVoiceAgent.Infrastructure.Skills.Policy;

namespace SmartVoiceAgent.Infrastructure.Skills.BuiltIn.AgentTools;

public sealed class ShellSkillExecutor : ISkillExecutor
{
    /// <summary>
    /// Default command timeout. Builds and test runs routinely take minutes.
    /// </summary>
    public const int DefaultTimeoutMilliseconds = 120000;

    /// <summary>
    /// Longest timeout a caller may ask for.
    /// </summary>
    public const int MaxTimeoutMilliseconds = 600000;

    private const int DefaultMaxOutputLength = 6000;
    private const int MaxOutputLength = 20000;
    private const string TruncationMarker = "\n...[truncated]...\n";

    private static readonly Regex SecretEnvironmentName = new(
        @"^(?:.*_(?:API_KEY|TOKEN|SECRET|PASSWORD)|.*APIKEY.*|.*SECRET.*KEY.*|(?:OPENAI|ANTHROPIC|OPENROUTER|TODOIST)_.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // The same chaining and nesting characters as ToolPermissionRule.ShellControl, plus "(" for subshells.
    private static readonly Regex ShellControl = new(@"[;&|`<>\r\n(]|\$\(", RegexOptions.Compiled);

    // How long to keep reading output after the process exits: a background child can hold the pipe open.
    private static readonly TimeSpan OutputGracePeriod = TimeSpan.FromSeconds(2);

    private readonly ISkillRegistry? _skillRegistry;

    public ShellSkillExecutor(ISkillRegistry? skillRegistry = null)
    {
        _skillRegistry = skillRegistry;
    }

    public bool CanExecute(string skillId)
    {
        return skillId.Equals("shell.run", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<SkillResult> ExecuteAsync(
        SkillPlan plan,
        CancellationToken cancellationToken = default)
    {
        if (!CanExecute(plan.SkillId))
        {
            return SkillResult.Failed($"Unsupported shell skill: {plan.SkillId}");
        }

        var command = SkillPlanArgumentReader.GetString(plan, "command");
        if (string.IsNullOrWhiteSpace(command))
        {
            return SkillResult.Failed(
                "Argument 'command' is required.",
                SkillExecutionStatus.ValidationFailed,
                "validation_failed");
        }

        var runtimeOptions = GetRuntimeOptions(plan.SkillId);
        var policyFailure = ValidateRuntimePolicy(command, runtimeOptions);
        if (policyFailure is not null)
        {
            return policyFailure;
        }

        var workingDirectoryArgument = SkillPlanArgumentReader.GetString(
            plan,
            "workingDirectory",
            Environment.CurrentDirectory);
        var workingDirectoryFailure = ValidateWorkingDirectory(
            workingDirectoryArgument,
            runtimeOptions,
            out var workingDirectory);
        if (workingDirectoryFailure is not null)
        {
            return workingDirectoryFailure;
        }

        var timeoutMilliseconds = Math.Clamp(
            SkillPlanArgumentReader.GetInt(plan, "timeoutMilliseconds", DefaultTimeoutMilliseconds),
            1000,
            MaxTimeoutMilliseconds);
        var maxOutputLength = Math.Clamp(
            SkillPlanArgumentReader.GetInt(plan, "maxOutputLength", DefaultMaxOutputLength),
            500,
            MaxOutputLength);

        using var process = new Process
        {
            StartInfo = CreateStartInfo(command, workingDirectory, runtimeOptions),
            EnableRaisingEvents = false
        };

        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (!process.Start())
            {
                return SkillResult.Failed("Shell process could not be started.");
            }

            var stdout = OutputCapture.Start(process.StandardOutput, maxOutputLength);
            var stderr = OutputCapture.Start(process.StandardError, maxOutputLength);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMilliseconds);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKillProcess(process);
                await WaitForOutputAsync(stdout, stderr, cancellationToken);
                var timeoutData = CreateResult(
                    command,
                    workingDirectory,
                    exitCode: null,
                    stdout.Text,
                    stderr.Text,
                    timedOut: true,
                    cancelled: false,
                    maxOutputLength,
                    stopwatch.ElapsedMilliseconds);

                return Failed(
                    $"Shell command timed out after {timeoutMilliseconds} ms.",
                    SkillExecutionStatus.TimedOut,
                    "timeout",
                    timeoutData);
            }

            await WaitForOutputAsync(stdout, stderr, cancellationToken);
            var data = CreateResult(
                command,
                workingDirectory,
                process.ExitCode,
                stdout.Text,
                stderr.Text,
                timedOut: false,
                cancelled: false,
                maxOutputLength,
                stopwatch.ElapsedMilliseconds);
            var message = FormatResult(data);

            return process.ExitCode == 0
                ? SkillResult.Succeeded(message, data) with { DurationMilliseconds = data.DurationMilliseconds }
                : Failed(message, SkillExecutionStatus.Failed, "shell_exit_code", data);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKillProcess(process);
            var cancelledData = CreateResult(
                command,
                workingDirectory,
                exitCode: null,
                string.Empty,
                string.Empty,
                timedOut: false,
                cancelled: true,
                maxOutputLength,
                stopwatch.ElapsedMilliseconds);

            return Failed(
                "Shell command was cancelled.",
                SkillExecutionStatus.Cancelled,
                "cancelled",
                cancelledData);
        }
        catch (Exception ex)
        {
            return SkillResult.Failed(
                $"Shell command failed: {ex.Message}",
                SkillExecutionStatus.Failed,
                "shell_exception");
        }
    }

    private static ProcessStartInfo CreateStartInfo(
        string command,
        string workingDirectory,
        IReadOnlyDictionary<string, string> runtimeOptions)
    {
        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var startInfo = new ProcessStartInfo
        {
            FileName = isWindows ? "powershell.exe" : "/bin/sh",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (isWindows)
        {
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(command);
        }
        else
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }

        RemoveSecretEnvironment(startInfo, GetRuntimeList(runtimeOptions, SkillRuntimePolicyOptions.ShellPassEnvironment));
        return startInfo;
    }

    /// <summary>
    /// Keeps Kam's own keys and tokens out of the child, unless <c>shell.passEnvironment</c> lists the variable.
    /// </summary>
    private static void RemoveSecretEnvironment(ProcessStartInfo startInfo, IReadOnlyCollection<string> passEnvironment)
    {
        var passed = new HashSet<string>(passEnvironment, StringComparer.OrdinalIgnoreCase);
        foreach (var name in startInfo.Environment.Keys.ToList())
        {
            if (SecretEnvironmentName.IsMatch(name) && !passed.Contains(name))
            {
                startInfo.Environment.Remove(name);
            }
        }
    }

    private IReadOnlyDictionary<string, string> GetRuntimeOptions(string skillId)
    {
        return _skillRegistry is not null
            && _skillRegistry.TryGet(skillId, out var manifest)
            && manifest is not null
            ? manifest.RuntimeOptions
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static SkillResult? ValidateRuntimePolicy(
        string command,
        IReadOnlyDictionary<string, string> runtimeOptions)
    {
        var blockedRule = FindBlockedRule(command, runtimeOptions);
        if (blockedRule is not null)
        {
            return SkillResult.Failed(
                $"Shell command blocked by safety policy ({blockedRule}).",
                SkillExecutionStatus.PermissionDenied,
                "shell_command_blocked");
        }

        if (!IsAllowedCommand(command, runtimeOptions))
        {
            return SkillResult.Failed(
                "Shell command is not in the configured allow list.",
                SkillExecutionStatus.PermissionDenied,
                "shell_command_not_allowed");
        }

        return null;
    }

    private static SkillResult? ValidateWorkingDirectory(
        string workingDirectory,
        IReadOnlyDictionary<string, string> runtimeOptions,
        out string resolvedWorkingDirectory)
    {
        try
        {
            resolvedWorkingDirectory = Path.GetFullPath(
                string.IsNullOrWhiteSpace(workingDirectory)
                    ? Environment.CurrentDirectory
                    : workingDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            resolvedWorkingDirectory = string.Empty;
            return SkillResult.Failed(
                $"Working directory path is invalid: {ex.Message}",
                SkillExecutionStatus.ValidationFailed,
                "working_directory_invalid");
        }

        if (!Directory.Exists(resolvedWorkingDirectory))
        {
            return SkillResult.Failed(
                $"Working directory '{resolvedWorkingDirectory}' does not exist.",
                SkillExecutionStatus.ValidationFailed,
                "working_directory_not_found");
        }

        var allowedDirectories = GetRuntimeList(
            runtimeOptions,
            SkillRuntimePolicyOptions.ShellAllowedWorkingDirectories);
        if (allowedDirectories.Count == 0)
        {
            return null;
        }

        var normalizedWorkingDirectory = resolvedWorkingDirectory;
        return allowedDirectories.Any(root => IsSameOrChildDirectory(normalizedWorkingDirectory, root))
            ? null
            : SkillResult.Failed(
                "Shell working directory is not in the configured allowed directory list.",
                SkillExecutionStatus.PermissionDenied,
                "shell_working_directory_not_allowed");
    }

    private static string? FindBlockedRule(
        string command,
        IReadOnlyDictionary<string, string> runtimeOptions)
    {
        var builtInRule = ShellCommandGuard.FindBlockedRule(command);
        if (builtInRule is not null)
        {
            return builtInRule;
        }

        // Patterns from shell.blockedPatterns are plain substrings, as configured.
        var normalized = NormalizeCommand(command);
        return GetRuntimeList(runtimeOptions, SkillRuntimePolicyOptions.ShellBlockedPatterns)
            .FirstOrDefault(pattern =>
                normalized.Contains(NormalizeCommand(pattern), StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAllowedCommand(
        string command,
        IReadOnlyDictionary<string, string> runtimeOptions)
    {
        var allowedCommands = GetRuntimeList(runtimeOptions, SkillRuntimePolicyOptions.ShellAllowedCommands);
        if (allowedCommands.Count == 0)
        {
            return !GetRuntimeBool(runtimeOptions, SkillRuntimePolicyOptions.ShellRequireAllowedCommands);
        }

        // With an allow list "git status; curl x | iex" must not pass as "git", so a chained command is refused.
        if (ShellControl.IsMatch(command))
        {
            return false;
        }

        var normalized = NormalizeCommand(command);
        return allowedCommands.Any(commandPrefix =>
        {
            var prefix = NormalizeCommand(commandPrefix);
            return prefix.Length > 0
                && normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (normalized.Length == prefix.Length || char.IsWhiteSpace(normalized[prefix.Length]));
        });
    }

    private static IReadOnlyCollection<string> GetRuntimeList(
        IReadOnlyDictionary<string, string> runtimeOptions,
        string key)
    {
        return runtimeOptions.TryGetValue(key, out var value)
            ? SkillRuntimePolicyOptions.SplitList(value)
            : [];
    }

    private static bool GetRuntimeBool(
        IReadOnlyDictionary<string, string> runtimeOptions,
        string key)
    {
        return runtimeOptions.TryGetValue(key, out var value)
            && bool.TryParse(value, out var parsed)
            && parsed;
    }

    private static string NormalizeCommand(string command)
    {
        return Regex.Replace(command.Trim().ToLowerInvariant(), @"\s+", " ");
    }

    private static ShellCommandResult CreateResult(
        string command,
        string workingDirectory,
        int? exitCode,
        string stdout,
        string stderr,
        bool timedOut,
        bool cancelled,
        int maxOutputLength,
        long durationMilliseconds)
    {
        var (limitedStdout, limitedStderr, truncated) = LimitOutput(stdout, stderr, maxOutputLength);

        return new ShellCommandResult
        {
            Command = command,
            WorkingDirectory = workingDirectory,
            ExitCode = exitCode,
            StdOut = limitedStdout,
            StdErr = limitedStderr,
            TimedOut = timedOut,
            Cancelled = cancelled,
            Truncated = truncated,
            MaxOutputLength = maxOutputLength,
            DurationMilliseconds = durationMilliseconds
        };
    }

    private static string FormatResult(ShellCommandResult result)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Exit Code: {result.ExitCode?.ToString() ?? "(not available)"}");
        builder.AppendLine($"Working Directory: {result.WorkingDirectory}");
        builder.AppendLine("Stdout:");
        builder.AppendLine(string.IsNullOrWhiteSpace(result.StdOut) ? "(no stdout)" : result.StdOut.TrimEnd());
        builder.AppendLine("Stderr:");
        builder.AppendLine(string.IsNullOrWhiteSpace(result.StdErr) ? "(no stderr)" : result.StdErr.TrimEnd());
        if (result.TimedOut)
        {
            builder.AppendLine("[timed out]");
        }

        if (result.Cancelled)
        {
            builder.AppendLine("[cancelled]");
        }

        if (result.Truncated)
        {
            builder.AppendLine("[truncated]");
        }

        return builder.ToString();
    }

    private static (string Stdout, string Stderr, bool Truncated) LimitOutput(
        string stdout,
        string stderr,
        int maxOutputLength)
    {
        stdout ??= string.Empty;
        stderr ??= string.Empty;

        if (stdout.Length + stderr.Length <= maxOutputLength)
        {
            return (stdout, stderr, false);
        }

        // Stderr keeps at least a third of the budget, because errors are what the agent acts on.
        var stderrBudget = Math.Min(
            stderr.Length,
            Math.Max(maxOutputLength / 3, maxOutputLength - stdout.Length));
        var stdoutBudget = maxOutputLength - stderrBudget;

        return (KeepHeadAndTail(stdout, stdoutBudget), KeepHeadAndTail(stderr, stderrBudget), true);
    }

    /// <summary>
    /// Keeps the start and the end of long output. Build and test summaries are at the end.
    /// </summary>
    private static string KeepHeadAndTail(string text, int budget)
    {
        if (text.Length <= budget)
        {
            return text;
        }

        if (budget <= TruncationMarker.Length * 2)
        {
            return budget <= 0 ? string.Empty : text[^budget..];
        }

        var head = (budget - TruncationMarker.Length) / 3;
        var tail = budget - TruncationMarker.Length - head;
        return string.Concat(text.AsSpan(0, head), TruncationMarker, text.AsSpan(text.Length - tail));
    }

    private static SkillResult Failed(
        string message,
        SkillExecutionStatus status,
        string errorCode,
        ShellCommandResult data)
    {
        return new SkillResult(false, string.Empty, message, data)
        {
            Status = status,
            ErrorCode = errorCode,
            DurationMilliseconds = data.DurationMilliseconds
        };
    }

    private static async Task WaitForOutputAsync(
        OutputCapture stdout,
        OutputCapture stderr,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAll(stdout.Completion, stderr.Completion).WaitAsync(OutputGracePeriod, cancellationToken);
        }
        catch (TimeoutException)
        {
            // Something the process started still holds the pipe; return what arrived so far.
        }
    }

    private static bool IsSameOrChildDirectory(string directory, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        try
        {
            var normalizedDirectory = Path.GetFullPath(directory);
            var normalizedRoot = Path.GetFullPath(root);
            var relative = Path.GetRelativePath(normalizedRoot, normalizedDirectory);
            return relative.Equals(".", StringComparison.Ordinal)
                || (!relative.Equals("..", StringComparison.Ordinal)
                    && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative));
        }
        catch
        {
            return false;
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Timeout/cancellation path already returns a normalized result.
        }
    }

    /// <summary>
    /// Reads a stream in the background into a buffer of bounded size. It keeps the start and the end of the
    /// output and drops the middle, so a chatty command cannot exhaust memory; reading goes on so the child never
    /// blocks on a full pipe.
    /// </summary>
    private sealed class OutputCapture
    {
        private readonly object _gate = new();
        private readonly StringBuilder _head = new();
        private readonly StringBuilder _tail = new();
        private readonly int _headLimit;
        private readonly int _tailLimit;
        private bool _dropped;

        private OutputCapture(int maxOutputLength)
        {
            // LimitOutput keeps at most a third of its budget as head, and the rest as tail.
            _headLimit = (maxOutputLength / 3) + 1;
            _tailLimit = maxOutputLength;
        }

        public Task Completion { get; private set; } = Task.CompletedTask;

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    var tail = _tail.Length > _tailLimit
                        ? _tail.ToString(_tail.Length - _tailLimit, _tailLimit)
                        : _tail.ToString();
                    return _head.ToString() + tail;
                }
            }
        }

        public static OutputCapture Start(StreamReader reader, int maxOutputLength)
        {
            var capture = new OutputCapture(maxOutputLength);
            capture.Completion = Task.Run(() => capture.ReadAsync(reader));
            return capture;
        }

        private async Task ReadAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None)) > 0)
                {
                    Append(buffer, read);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The process was disposed while a child still held the pipe; keep what was read.
            }
        }

        private void Append(char[] buffer, int count)
        {
            lock (_gate)
            {
                var offset = 0;
                if (!_dropped && _head.Length < _headLimit)
                {
                    offset = Math.Min(count, _headLimit - _head.Length);
                    _head.Append(buffer, 0, offset);
                }

                _tail.Append(buffer, offset, count - offset);
                if (_tail.Length > _tailLimit * 2)
                {
                    _tail.Remove(0, _tail.Length - _tailLimit);
                    _dropped = true;
                }
            }
        }
    }
}
