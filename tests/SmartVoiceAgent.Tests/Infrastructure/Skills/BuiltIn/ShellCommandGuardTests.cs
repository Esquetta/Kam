using System.Text;
using FluentAssertions;
using SmartVoiceAgent.Infrastructure.Skills.BuiltIn.AgentTools;

namespace SmartVoiceAgent.Tests.Infrastructure.Skills.BuiltIn;

public class ShellCommandGuardTests
{
    [Theory]
    [InlineData("dotnet test --verbosity normal")]
    [InlineData("cat src/SmartVoiceAgent.Core/Models/AppInfo.cs")]
    [InlineData("git log --format oneline")]
    [InlineData("dotnet format whitespace")]
    [InlineData("dotnet build --platform x64")]
    [InlineData("Get-Process | Format-Table -AutoSize")]
    [InlineData("git status && git diff --stat")]
    [InlineData("npm rm left-pad")]
    [InlineData("docker rm old-container")]
    [InlineData("git clean -n")]
    [InlineData("git reset --soft HEAD~1")]
    [InlineData("grep -rn \"shutdown\" docs/")]
    [InlineData("echo firmware > notes.txt")]
    [InlineData("cmd /c dotnet format")]
    [InlineData("bash -c \"echo rm is a command\"")]
    [InlineData("git commit -m \"rm old file\"")]
    [InlineData("dotnet test --filter rm")]
    [InlineData("timeout 5 ls")]
    [InlineData("nice ls")]
    [InlineData("nohup dotnet run")]
    [InlineData("command -v rm")]
    [InlineData("busybox ls")]
    [InlineData("env FOO=1 dotnet test")]
    [InlineData("sudo -u root ls")]
    [InlineData("xargs -n 1 echo")]
    [InlineData("wsl ls")]
    [InlineData("iex 'Get-Date'")]
    [InlineData("Invoke-Expression 'Get-Date'")]
    [InlineData("Start-Process notepad")]
    [InlineData("Start-Process powershell -ArgumentList \"-Command\",\"Get-Date\"")]
    [InlineData("cmd /c \"echo a&echo b\"")]
    [InlineData("echo hi&echo there")]
    [InlineData("echo \"a & b\"")]
    [InlineData("dotnet build 2>&1 | tee build.log")]
    [InlineData("& ls")]
    [InlineData("echo r`m")]
    [InlineData("echo r''")]
    [InlineData("$c = 'rm'")]
    [InlineData("$c='ls'; & $c x")]
    [InlineData("a=ls; $a x")]
    [InlineData("[System.IO.File]::ReadAllText('a.txt')")]
    [InlineData("robocopy a b /e")]
    [InlineData("reg query HKCU\\Software\\X")]
    [InlineData("Remove-ItemProperty -Path HKCU:\\Software\\X -Name Y")]
    [InlineData("Get-Volume")]
    [InlineData("ls ./rm-notes.txt ./del.log")]
    public void FindBlockedRule_EverydayCommands_AreAllowed(string command)
    {
        ShellCommandGuard.FindBlockedRule(command).Should().BeNull();
    }

    [Theory]
    [InlineData("echo x`rm -rf dir`y")]
    [InlineData("echo `rm -rf dir`")]
    [InlineData("cmd /c ^del x")]
    public void FindBlockedRule_BacktickSubstitutionAndLeadingCaret_AreRefused(string command)
    {
        ShellCommandGuard.FindBlockedRule(command).Should().NotBeNull();
    }

    [Fact]
    public void FindBlockedRule_EncodedCommandThatIsHarmless_IsAllowed()
    {
        foreach (var flag in new[] { "-EncodedCommand", "-enc", "-e", "-ec" })
        {
            ShellCommandGuard.FindBlockedRule($"powershell -NoProfile {flag} {Encode("Get-Date")}").Should().BeNull(flag);
        }
    }

    [Theory]
    [InlineData("-EncodedCommand")]
    [InlineData("-enc")]
    [InlineData("-e")]
    [InlineData("-ec")]
    [InlineData("-en")]
    public void FindBlockedRule_EncodedCommandWithDestructiveText_IsBlocked(string flag)
    {
        ShellCommandGuard.FindBlockedRule($"powershell -NoProfile {flag} {Encode("Remove-Item -Recurse x")}")
            .Should().Be("remove-item");
        ShellCommandGuard.FindBlockedRule($"pwsh {flag} {Encode("echo hi; rm x")}").Should().Be("rm");
    }

    [Fact]
    public void FindBlockedRule_EncodedCommandThatDoesNotDecode_IsBlocked()
    {
        ShellCommandGuard.FindBlockedRule("powershell -enc not*base64!").Should().Be("powershell -encodedcommand");
        ShellCommandGuard.FindBlockedRule("powershell -EncodedCommand").Should().Be("powershell -encodedcommand");
    }

    [Fact]
    public void FindBlockedRule_ShortFlagThatIsNotPowerShell_IsAllowed()
    {
        ShellCommandGuard.FindBlockedRule("grep -e pattern file.txt").Should().BeNull();
    }

    [Theory]
    [InlineData("rm -rf build", "rm")]
    [InlineData("rm file.txt", "rm")]
    [InlineData("/bin/rm file.txt", "rm")]
    [InlineData("sudo rm -rf /var/x", "rm")]
    [InlineData("FOO=1 rm x", "rm")]
    [InlineData("bash -c \"rm -rf x\"", "rm")]
    [InlineData("bash -lc 'cd src && rm -rf x'", "rm")]
    [InlineData("cmd /c del /q \"C:\\temp\\a.txt\"", "del")]
    [InlineData("cmd.exe /c rd /s /q build", "rd")]
    [InlineData("powershell -NoProfile -Command Remove-Item -Recurse build", "remove-item")]
    [InlineData("Get-ChildItem *.log | Remove-Item", "remove-item")]
    [InlineData("ls | % { rm $_ }", "rm")]
    [InlineData("ri -Recurse build", "ri")]
    [InlineData("pwsh Remove-Item build", "remove-item")]
    [InlineData("\\rm file.txt", "rm")]
    [InlineData("npx rimraf build", "rimraf")]
    [InlineData("find . -name '*.tmp' -delete", "find -delete")]
    [InlineData("find . -name x -exec rm {} \\;", "rm")]
    [InlineData("ls *.tmp | xargs rm", "rm")]
    [InlineData("echo done; rm -rf out", "rm")]
    [InlineData("echo $(rm -rf out)", "rm")]
    [InlineData("git reset --hard", "git reset --hard")]
    [InlineData("git reset --hard origin/main", "git reset --hard")]
    [InlineData("git clean -fd", "git clean -f")]
    [InlineData("git clean -xdf", "git clean -f")]
    [InlineData("git clean --force", "git clean -f")]
    [InlineData("mkfs.ext4 /dev/sdb1", "mkfs")]
    [InlineData("dd if=/dev/zero of=/dev/sda", "dd if=")]
    [InlineData("format C:", "format")]
    [InlineData("shutdown /s /t 0", "shutdown")]
    [InlineData("Stop-Computer -Force", "stop-computer")]
    [InlineData(":(){ :|:& };:", "fork bomb")]
    [InlineData("iex 'rm -rf x'", "rm")]
    [InlineData("Invoke-Expression 'Remove-Item x'", "remove-item")]
    [InlineData("wsl rm -rf ~", "rm")]
    [InlineData("wsl -d ubuntu rm -rf ~", "rm")]
    [InlineData("timeout 5 rm -rf x", "rm")]
    [InlineData("timeout -s KILL 5 rm x", "rm")]
    [InlineData("nice rm x", "rm")]
    [InlineData("nice -n 10 rm x", "rm")]
    [InlineData("nohup rm x", "rm")]
    [InlineData("command rm x", "rm")]
    [InlineData("busybox rm x", "rm")]
    [InlineData("env rm x", "rm")]
    [InlineData("env -u FOO rm x", "rm")]
    [InlineData("sudo -u root rm x", "rm")]
    [InlineData("sudo -u root -g wheel rm x", "rm")]
    [InlineData("xargs -n 1 rm", "rm")]
    [InlineData("ls | xargs -P 4 -n 1 rm", "rm")]
    [InlineData("Start-Process powershell -ArgumentList \"-Command\",\"Remove-Item x\"", "remove-item")]
    [InlineData("start cmd /c del x", "del")]
    [InlineData("cmd /c \"echo a&del x\"", "del")]
    [InlineData("echo hi&rm -rf x", "rm")]
    [InlineData("&rm x", "rm")]
    [InlineData("& rm x", "rm")]
    [InlineData("d`el x", "del")]
    [InlineData("Remove-It`em x", "remove-item")]
    [InlineData("cmd /c d^el x", "del")]
    [InlineData("@del x", "del")]
    [InlineData("r\\m x", "rm")]
    [InlineData("r''m x", "rm")]
    [InlineData("r\"\"m x", "rm")]
    [InlineData("rm${IFS}-rf${IFS}x", "rm")]
    [InlineData("rm$IFS-rf$IFS/tmp/x", "rm")]
    [InlineData("& $c x; $c='rm'", "rm")]
    [InlineData("$c='rm'; & $c x", "rm")]
    [InlineData("$c = 'rm'; & $c x", "rm")]
    [InlineData("a=rm; $a x", "rm")]
    [InlineData("$c='rm'; . $c x", "rm")]
    [InlineData("Format-Volume -DriveLetter D", "format-volume")]
    [InlineData("Clear-Disk -Number 1 -RemoveData", "clear-disk")]
    [InlineData("Remove-Partition -DriveLetter D", "remove-partition")]
    [InlineData("Initialize-Disk -Number 1", "initialize-disk")]
    [InlineData("Clear-RecycleBin -Force", "clear-recyclebin")]
    [InlineData("reg delete HKCU\\Software\\X /f", "reg delete")]
    [InlineData("robocopy a b /MIR", "robocopy /mir")]
    [InlineData("robocopy a b /e /purge", "robocopy /mir")]
    [InlineData("[System.IO.File]::Delete('a.txt')", ".net file delete")]
    [InlineData("[IO.File]::Delete('a.txt')", ".net file delete")]
    [InlineData("[System.IO.Directory]::Delete('a', $true)", ".net file delete")]
    [InlineData("[io.directory]::delete('a')", ".net file delete")]
    public void FindBlockedRule_DestructiveCommands_AreBlocked(string command, string rule)
    {
        ShellCommandGuard.FindBlockedRule(command).Should().Be(rule);
    }

    private static string Encode(string script)
    {
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }
}
