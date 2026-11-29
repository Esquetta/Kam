using FluentAssertions;
using SmartVoiceAgent.Core.Models.Skills;
using SmartVoiceAgent.Infrastructure.Skills;
using SmartVoiceAgent.Infrastructure.Skills.BuiltIn.AgentTools;
using SmartVoiceAgent.Infrastructure.Skills.Policy;
using System.Runtime.InteropServices;

namespace SmartVoiceAgent.Tests.Infrastructure.Skills.BuiltIn;

public class ShellSkillExecutorTests : IDisposable
{
    private readonly string _workspace;
    private readonly string _otherWorkspace;

    public ShellSkillExecutorTests()
    {
        var id = Guid.NewGuid().ToString("N");
        _workspace = Path.Combine(Path.GetTempPath(), $"kam-shell-tests-{id}");
        _otherWorkspace = Path.Combine(Path.GetTempPath(), $"kam-shell-tests-other-{id}");
        Directory.CreateDirectory(_workspace);
        Directory.CreateDirectory(_otherWorkspace);
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_ReturnsExitCodeAndOutput()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = "echo kam-shell-test",
                timeoutMilliseconds = 30000,
                maxOutputLength = 2000
            }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Exit Code: 0");
        result.Message.Should().Contain("kam-shell-test");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_ReturnsStructuredExecutionData()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = EchoStdOutCommand("kam-structured-output"),
                workingDirectory = _workspace,
                timeoutMilliseconds = 30000,
                maxOutputLength = 2000
            }));

        result.Success.Should().BeTrue();
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.Command.Should().Be(EchoStdOutCommand("kam-structured-output"));
        data.WorkingDirectory.Should().Be(Path.GetFullPath(_workspace));
        data.ExitCode.Should().Be(0);
        data.StdOut.Should().Contain("kam-structured-output");
        data.StdErr.Should().BeEmpty();
        data.TimedOut.Should().BeFalse();
        data.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_SeparatesStdoutAndStderr()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = StdOutAndStdErrCommand(),
                workingDirectory = _workspace,
                timeoutMilliseconds = 30000,
                maxOutputLength = 2000
            }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Stdout:");
        result.Message.Should().Contain("Stderr:");
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.StdOut.Should().Contain("kam-stdout");
        data.StdErr.Should().Contain("kam-stderr");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_TimesOutWithStructuredResult()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = SleepCommand(),
                workingDirectory = _workspace,
                timeoutMilliseconds = 1000,
                maxOutputLength = 2000
            }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.TimedOut);
        result.ErrorCode.Should().Be("timeout");
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.TimedOut.Should().BeTrue();
        data.ExitCode.Should().BeNull();
        data.WorkingDirectory.Should().Be(Path.GetFullPath(_workspace));
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_TruncatesStructuredOutput()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = LongStdOutCommand(new string('x', 700)),
                workingDirectory = _workspace,
                timeoutMilliseconds = 30000,
                maxOutputLength = 500
            }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("[truncated]");
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.Truncated.Should().BeTrue();
        (data.StdOut.Length + data.StdErr.Length).Should().BeLessThanOrEqualTo(500);
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_TruncationKeepsTheEndOfOutput()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = EchoStdOutCommand(new string('x', 900) + "kam-last-line"),
                workingDirectory = _workspace,
                timeoutMilliseconds = 30000,
                maxOutputLength = 500
            }));

        result.Success.Should().BeTrue();
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.Truncated.Should().BeTrue();
        data.StdOut.Should().Contain("[truncated]");
        data.StdOut.TrimEnd().Should().EndWith("kam-last-line");
        (data.StdOut.Length + data.StdErr.Length).Should().BeLessThanOrEqualTo(500);
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_AllowsCommandsThatOnlyContainBlockedWords()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = "echo normal Models format",
                workingDirectory = _workspace,
                timeoutMilliseconds = 30000
            }));

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Message.Should().Contain("Models");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_BlocksDangerousCommands()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new { command = "git reset --hard" }));

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("blocked");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_BlocksDeleteCommandBeforeItTouchesDisk()
    {
        var filePath = Path.Combine(_workspace, "keep-me.txt");
        await File.WriteAllTextAsync(filePath, "do not delete");
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new { command = DeleteFileCommand(filePath), workingDirectory = _workspace }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.PermissionDenied);
        result.ErrorCode.Should().Be("shell_command_blocked");
        File.Exists(filePath).Should().BeTrue("destructive shell deletes must be blocked before execution");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_BlocksRuntimePolicyPatterns()
    {
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "shell.run",
            RuntimeOptions = new Dictionary<string, string>
            {
                ["shell.blockedPatterns"] = "kam-blocked-token"
            }
        });
        var executor = new ShellSkillExecutor(registry);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new { command = "echo kam-blocked-token" }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.PermissionDenied);
        result.ErrorCode.Should().Be("shell_command_blocked");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_RequiresConfiguredAllowedCommandPrefix()
    {
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "shell.run",
            RuntimeOptions = new Dictionary<string, string>
            {
                ["shell.allowedCommands"] = "dotnet;git status"
            }
        });
        var executor = new ShellSkillExecutor(registry);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new { command = "powershell -Command Get-Process" }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.PermissionDenied);
        result.ErrorCode.Should().Be("shell_command_not_allowed");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_AllowListNeedsAWordBoundaryAndNoChaining()
    {
        var executor = new ShellSkillExecutor(RegistryWith(("shell.allowedCommands", "git")));

        foreach (var command in new[] { "git status; echo x", "gitx", "git status && echo x", "git status | more", "git (echo x)" })
        {
            var refused = await executor.ExecuteAsync(SkillPlan.FromObject(
                "shell.run",
                new { command, workingDirectory = _workspace, timeoutMilliseconds = 30000 }));

            refused.Success.Should().BeFalse(command);
            refused.ErrorCode.Should().Be("shell_command_not_allowed", command);
        }

        // "git status" outside a repository exits non-zero, but it must get past the allow list.
        var allowed = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new { command = "git status", workingDirectory = _workspace, timeoutMilliseconds = 30000 }));

        allowed.ErrorCode.Should().NotBe("shell_command_not_allowed");
        allowed.Data.Should().BeOfType<ShellCommandResult>();
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_CapsOutputOfAChattyCommand()
    {
        var executor = new ShellSkillExecutor();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = ChattyCommand(),
                workingDirectory = _workspace,
                timeoutMilliseconds = 60000,
                maxOutputLength = 1000
            }));

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Message.Should().Contain("[truncated]");
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.Truncated.Should().BeTrue();
        (data.StdOut.Length + data.StdErr.Length).Should().BeLessThanOrEqualTo(1000);
        data.StdOut.Should().Contain("[truncated]");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_ReturnsSoonAfterExitWhenABackgroundChildHoldsTheOutput()
    {
        var executor = new ShellSkillExecutor();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = BackgroundChildCommand(),
                workingDirectory = _workspace,
                timeoutMilliseconds = 60000
            }));

        stopwatch.Stop();
        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Message.Should().Contain("kam-before-background");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_RemovesSecretEnvironmentFromTheChild()
    {
        const string name = "KAM_TEST_API_KEY";
        const string value = "kam-secret-value-123";
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            var hidden = await new ShellSkillExecutor().ExecuteAsync(SkillPlan.FromObject(
                "shell.run",
                new { command = PrintEnvironmentCommand(name), workingDirectory = _workspace, timeoutMilliseconds = 30000 }));
            var passed = await new ShellSkillExecutor(RegistryWith(("shell.passEnvironment", "kam_test_api_key;OTHER")))
                .ExecuteAsync(SkillPlan.FromObject(
                    "shell.run",
                    new { command = PrintEnvironmentCommand(name), workingDirectory = _workspace, timeoutMilliseconds = 30000 }));

            hidden.Success.Should().BeTrue(hidden.ErrorMessage);
            hidden.Message.Should().Contain("value=<>").And.NotContain(value);
            passed.Success.Should().BeTrue(passed.ErrorMessage);
            passed.Message.Should().Contain($"value=<{value}>");
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_KeepsOrdinaryEnvironment()
    {
        var result = await new ShellSkillExecutor().ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new { command = PrintEnvironmentCommand("PATH"), workingDirectory = _workspace, timeoutMilliseconds = 30000 }));

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Message.Should().NotContain("value=<>");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_RequiresAllowListWhenPolicyIsFailClosed()
    {
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "shell.run",
            RuntimeOptions = new Dictionary<string, string>
            {
                [SkillRuntimePolicyOptions.ShellRequireAllowedCommands] = "true"
            }
        });
        var executor = new ShellSkillExecutor(registry);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = EchoStdOutCommand("blocked-without-allow-list"),
                workingDirectory = _workspace
            }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.PermissionDenied);
        result.ErrorCode.Should().Be("shell_command_not_allowed");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_BlocksWorkingDirectoryOutsideConfiguredAllowedRoots()
    {
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "shell.run",
            RuntimeOptions = new Dictionary<string, string>
            {
                [SkillRuntimePolicyOptions.ShellAllowedWorkingDirectories] = _workspace
            }
        });
        var executor = new ShellSkillExecutor(registry);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = EchoStdOutCommand("blocked-working-directory"),
                workingDirectory = _otherWorkspace
            }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.PermissionDenied);
        result.ErrorCode.Should().Be("shell_working_directory_not_allowed");
    }

    [Fact]
    public async Task ExecuteAsync_ShellRun_AllowsWorkingDirectoryInsideConfiguredAllowedRoot()
    {
        var childDirectory = Path.Combine(_workspace, "child");
        Directory.CreateDirectory(childDirectory);
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "shell.run",
            RuntimeOptions = new Dictionary<string, string>
            {
                [SkillRuntimePolicyOptions.ShellAllowedWorkingDirectories] = _workspace
            }
        });
        var executor = new ShellSkillExecutor(registry);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "shell.run",
            new
            {
                command = EchoStdOutCommand("allowed-working-directory"),
                workingDirectory = childDirectory
            }));

        result.Success.Should().BeTrue();
        var data = result.Data.Should().BeOfType<ShellCommandResult>().Subject;
        data.WorkingDirectory.Should().Be(Path.GetFullPath(childDirectory));
    }

    public void Dispose()
    {
        TryDeleteDirectory(_workspace);
        TryDeleteDirectory(_otherWorkspace);
    }

    private static string EchoStdOutCommand(string value)
    {
        return IsWindows()
            ? $"Write-Output '{value}'"
            : $"printf '{value}\\n'";
    }

    private static string StdOutAndStdErrCommand()
    {
        return IsWindows()
            ? "Write-Output 'kam-stdout'; [Console]::Error.WriteLine('kam-stderr')"
            : "printf 'kam-stdout\\n'; printf 'kam-stderr\\n' 1>&2";
    }

    private static string LongStdOutCommand(string value)
    {
        return IsWindows()
            ? $"Write-Output '{value}'"
            : $"printf '{value}'";
    }

    private static InMemorySkillRegistry RegistryWith(params (string Key, string Value)[] options)
    {
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "shell.run",
            RuntimeOptions = options.ToDictionary(option => option.Key, option => option.Value)
        });
        return registry;
    }

    private static string ChattyCommand()
    {
        return IsWindows()
            ? "$line = 'x' * 1000; 1..3000 | ForEach-Object { $line }"
            : "yes xxxxxxxxxx | head -c 3000000";
    }

    private static string BackgroundChildCommand()
    {
        return IsWindows()
            ? "Write-Output 'kam-before-background'; Start-Process -NoNewWindow -FilePath ping -ArgumentList '-n','20','127.0.0.1'"
            : "echo kam-before-background; sleep 20 &";
    }

    private static string PrintEnvironmentCommand(string name)
    {
        return IsWindows()
            ? $"Write-Output \"value=<$env:{name}>\""
            : $"printf 'value=<%s>\\n' \"${name}\"";
    }

    private static string SleepCommand()
    {
        return IsWindows()
            ? "Start-Sleep -Seconds 2"
            : "sleep 2";
    }

    private static string DeleteFileCommand(string filePath)
    {
        return IsWindows()
            ? $"cmd /c del /q \"{filePath}\""
            : $"rm \"{filePath}\"";
    }

    private static bool IsWindows()
    {
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Test cleanup should not hide assertion failures.
        }
    }
}
