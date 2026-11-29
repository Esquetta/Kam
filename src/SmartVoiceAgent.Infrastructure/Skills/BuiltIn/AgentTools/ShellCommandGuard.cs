using System.Text;
using System.Text.RegularExpressions;

namespace SmartVoiceAgent.Infrastructure.Skills.BuiltIn.AgentTools;

/// <summary>
/// Spots destructive shell commands by looking at the command word of each pipeline segment,
/// so that "rm" blocks <c>rm file</c> but not <c>--verbosity normal</c> or <c>Models/</c>.
/// The command text is first normalised against the cheap well-known disguises (<c>d`el</c>, <c>d^el</c>,
/// <c>r''m</c>, <c>r\m</c>, <c>${IFS}</c>, a variable that holds the command name, an encoded PowerShell command).
/// This is a safety net behind the approval prompt, not a sandbox.
/// </summary>
public static class ShellCommandGuard
{
    private const int MaxDepth = 4;

    private static readonly BlockRule[] Rules =
    [
        new("rm"),
        new("unlink"),
        new("shred"),
        new("rimraf"),
        new("del"),
        new("erase"),
        new("rd"),
        new("rmdir"),
        new("remove-item"),
        new("ri"),
        new("format"),
        new("format-volume"),
        new("clear-disk"),
        new("remove-partition"),
        new("initialize-disk"),
        new("clear-recyclebin"),
        new("diskpart"),
        new("shutdown"),
        new("restart-computer"),
        new("stop-computer"),
        new("mkfs", CommandIsPrefix: true),
        new("dd", "if="),
        new("find", "-delete"),
        new("git", "reset", "--hard"),
        new("git", "clean", "-f|--force"),
        new("reg", "delete"),
        new("robocopy", "/mir|/purge")
    ];

    // Tokens after which the next token is again a command word: privilege and process wrappers,
    // "cmd /c", "sh -c", "powershell -Command", PowerShell's call operator and shell keywords.
    // "iex" and "start-process" are here so that the string they run is checked as a command.
    private static readonly HashSet<string> CommandPrefixes = new(StringComparer.Ordinal)
    {
        "sudo", "doas", "nohup", "time", "env", "exec", "xargs", "npx", "pnpx", "bunx", "call", "start",
        "timeout", "nice", "command", "busybox", "wsl", "iex", "invoke-expression", "start-process",
        "eval", "/c", "/k", "-c", "-command", "-exec", "-execdir", "-ok", "&", "then", "do", "else", "!"
    };

    // Shells that run their argument as a command, as in "bash -lc 'rm -rf x'" or "pwsh Remove-Item x".
    private static readonly HashSet<string> Interpreters = new(StringComparer.Ordinal)
    {
        "sh", "bash", "zsh", "dash", "ksh", "fish", "cmd", "powershell", "pwsh"
    };

    // Options of a wrapper that take a value ("sudo -u root rm", "xargs -n 1 rm"), so the value is not
    // mistaken for the command.
    private static readonly Dictionary<string, HashSet<string>> WrapperValueOptions = new(StringComparer.Ordinal)
    {
        ["sudo"] = ["-u", "-g", "-h", "-p", "-r", "-t", "-d", "--user", "--group", "--host", "--prompt", "--role", "--type", "--chdir"],
        ["doas"] = ["-u"],
        ["xargs"] = ["-n", "-l", "-i", "-p", "-s", "-d", "-e", "-a", "--max-args", "--max-lines", "--max-procs", "--max-chars", "--delimiter", "--arg-file"],
        ["timeout"] = ["-s", "-k", "--signal", "--kill-after"],
        ["nice"] = ["-n", "--adjustment"],
        ["env"] = ["-u", "-s", "--unset", "--chdir", "--split-string"],
        ["wsl"] = ["-d", "-u", "--distribution", "--user", "--cd"]
    };

    private static readonly HashSet<string> AllValueOptions =
        new(WrapperValueOptions.Values.SelectMany(options => options), StringComparer.Ordinal);

    // PowerShell accepts any unambiguous prefix of -EncodedCommand, and -ec.
    private static readonly HashSet<string> EncodedCommandFlags = new(
        Enumerable.Range(1, "encodedcommand".Length)
            .Select(length => "-" + "encodedcommand"[..length])
            .Append("-ec"),
        StringComparer.Ordinal);

    private static readonly Regex SegmentSeparators = new(@"(?:\$\(|&&|\|\||[;|`(){}&\r\n])", RegexOptions.Compiled);
    private static readonly Regex ForkBomb = new(@":\s*\(\s*\)\s*\{", RegexOptions.Compiled);
    private static readonly Regex IfsVariable = new(@"\$\{IFS\}|\$IFS\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BracedVariable = new(@"\$\{(\w+)\}", RegexOptions.Compiled);
    private static readonly Regex InWordEscape = new(@"(?<=\w)[`^](?=\w)", RegexOptions.Compiled);
    private static readonly Regex EmptyQuotePair = new(@"(?<=\w)(?:''|"""")|(?:''|"""")(?=\w)", RegexOptions.Compiled);
    private static readonly Regex DotNetDelete = new(
        @"\[(?:system\.)?io\.(?:file|directory)\]\s*::\s*delete\s*\(",
        RegexOptions.Compiled);
    private static readonly Regex Assignment = new(
        @"(?<![\w$-])\$?(\w+)\s*=\s*(?:'([^']*)'|""([^""]*)""|([^\s;&|)'""]+))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex VariableReference = new(@"^\$(\w+)$", RegexOptions.Compiled);
    private static readonly Regex Duration = new(@"^\d+(\.\d+)?[smhd]?$", RegexOptions.Compiled);

    /// <summary>
    /// Returns the rule a command breaks, or <c>null</c> when none applies.
    /// </summary>
    /// <param name="command">The shell command line.</param>
    public static string? FindBlockedRule(string command)
    {
        // A backtick is an escape in PowerShell and a command substitution in sh, so both readings are scanned:
        // once with in-word backticks removed, once with every backtick as a separator.
        return Scan(command, 0)
            ?? (command.Contains('`') ? Scan(command.Replace('`', ';'), 0) : null);
    }

    private static string? Scan(string command, int depth)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        if (depth > MaxDepth)
        {
            return "nested command";
        }

        if (ForkBomb.IsMatch(command.ToLowerInvariant()))
        {
            return "fork bomb";
        }

        var normalized = Normalize(command);
        if (DotNetDelete.IsMatch(normalized.ToLowerInvariant()))
        {
            return ".net file delete";
        }

        var variables = ReadVariables(normalized);
        foreach (var segment in SegmentSeparators.Split(normalized))
        {
            var rawTokens = Tokenize(segment);
            var tokens = rawTokens.Select(token => token.ToLowerInvariant()).ToList();
            for (var index = 0; index < tokens.Count; index++)
            {
                if (!IsCommandPosition(tokens, index))
                {
                    continue;
                }

                var rule = CheckCommand(rawTokens, tokens, index, variables, depth);
                if (rule is not null)
                {
                    return rule;
                }
            }
        }

        return null;
    }

    // Undoes the cheap in-word disguises, so "d`el", "d^el", "r''m" and "rm${IFS}-rf" read as plain commands.
    private static string Normalize(string command)
    {
        var text = IfsVariable.Replace(command, " ");
        text = BracedVariable.Replace(text, "$$$1");
        text = InWordEscape.Replace(text, string.Empty);
        return EmptyQuotePair.Replace(text, string.Empty);
    }

    // Simple "name=value" and "$name = 'value'" assignments anywhere in the command text.
    private static Dictionary<string, List<string>> ReadVariables(string normalized)
    {
        var variables = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (Match match in Assignment.Matches(normalized))
        {
            var value = match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Success ? match.Groups[3].Value
                : match.Groups[4].Value;
            var name = match.Groups[1].Value.ToLowerInvariant();
            if (!variables.TryGetValue(name, out var values))
            {
                variables[name] = values = [];
            }

            values.Add(value.ToLowerInvariant());
        }

        return variables;
    }

    private static string? CheckCommand(
        List<string> rawTokens,
        List<string> tokens,
        int index,
        Dictionary<string, List<string>> variables,
        int depth)
    {
        var reference = VariableReference.Match(tokens[index]);
        if (reference.Success)
        {
            // "$c = 'rm'" is the assignment itself, not a call.
            var isAssignment = index + 1 < tokens.Count && tokens[index + 1].StartsWith('=');
            if (isAssignment || !variables.TryGetValue(reference.Groups[1].Value, out var values))
            {
                return null;
            }

            foreach (var value in values)
            {
                var expanded = tokens.Take(index)
                    .Concat(Tokenize(value))
                    .Concat(tokens.Skip(index + 1))
                    .ToList();
                var rule = MatchRules(expanded, index);
                if (rule is not null)
                {
                    return rule;
                }
            }

            return null;
        }

        var matched = MatchRules(tokens, index);
        if (matched is not null)
        {
            return matched;
        }

        return CommandNames(tokens[index]).Any(name => name is "powershell" or "pwsh")
            ? CheckEncodedCommand(rawTokens, tokens, index, depth)
            : null;
    }

    // "powershell -EncodedCommand <base64>" hides the command from every other check: decode and scan it.
    private static string? CheckEncodedCommand(List<string> rawTokens, List<string> tokens, int index, int depth)
    {
        for (var next = index + 1; next < tokens.Count; next++)
        {
            if (!EncodedCommandFlags.Contains(tokens[next]))
            {
                continue;
            }

            try
            {
                if (next + 1 >= tokens.Count)
                {
                    throw new FormatException();
                }

                var decoded = Encoding.Unicode.GetString(Convert.FromBase64String(rawTokens[next + 1]));
                return Scan(decoded, depth + 1);
            }
            catch (FormatException)
            {
                return "powershell -encodedcommand";
            }
        }

        return null;
    }

    private static string? MatchRules(IReadOnlyList<string> tokens, int index)
    {
        foreach (var commandWord in CommandNames(tokens[index]))
        {
            foreach (var rule in Rules)
            {
                if (rule.Matches(commandWord, tokens, index))
                {
                    return rule.Describe();
                }
            }
        }

        return null;
    }

    private static List<string> Tokenize(string segment)
    {
        return segment
            .Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token.Trim('"', '\''))
            .Where(token => token.Length > 0)
            .ToList();
    }

    private static bool IsCommandPosition(IReadOnlyList<string> tokens, int index)
    {
        // Walk back over flags and "FOO=bar" assignments. The word is a command if that reaches
        // the start of the segment, a wrapper such as "sudo" or "-c", or a shell such as "bash -lc".
        // An option value of a wrapper ("sudo -u root rm", "timeout 5 rm") is skipped as well.
        List<string>? valueOptions = null;
        var sawDuration = false;
        var sawVersionFlag = false;
        for (var previous = index - 1; previous >= 0; previous--)
        {
            var token = tokens[previous];

            // ". $c" dot-sources the command a variable holds.
            if (token == "." && previous == 0)
            {
                return valueOptions is null && !sawDuration;
            }

            if (IsWrapper(token, out var wrapper))
            {
                return WrapperAccepts(wrapper, valueOptions, sawDuration, sawVersionFlag);
            }

            if (IsAssignment(token) || IsFlag(token))
            {
                sawVersionFlag |= token == "-v";
                continue;
            }

            if (previous > 0 && AllValueOptions.Contains(tokens[previous - 1]) && !CommandPrefixes.Contains(tokens[previous - 1]))
            {
                (valueOptions ??= []).Add(tokens[previous - 1]);
                previous--;
                continue;
            }

            if (Duration.IsMatch(token))
            {
                sawDuration = true;
                continue;
            }

            return false;
        }

        return valueOptions is null && !sawDuration && !IsAssignment(tokens[index]);
    }

    private static bool WrapperAccepts(string wrapper, List<string>? valueOptions, bool sawDuration, bool sawVersionFlag)
    {
        if (Interpreters.Contains(wrapper))
        {
            return true;
        }

        // "command -v rm" only looks the name up.
        if ((wrapper == "command" && sawVersionFlag) || (sawDuration && wrapper != "timeout"))
        {
            return false;
        }

        return valueOptions is null
            || (WrapperValueOptions.TryGetValue(wrapper, out var options) && valueOptions.All(options.Contains));
    }

    private static bool IsWrapper(string token, out string wrapper)
    {
        if (CommandPrefixes.Contains(token))
        {
            wrapper = token;
            return true;
        }

        foreach (var name in CommandNames(token))
        {
            if (CommandPrefixes.Contains(name) || Interpreters.Contains(name))
            {
                wrapper = name;
                return true;
            }
        }

        wrapper = string.Empty;
        return false;
    }

    private static bool IsFlag(string token)
    {
        return (token.Length > 1 && token[0] == '-')
            || (token.Length is 2 or 3 && token[0] == '/' && char.IsLetter(token[1]));
    }

    private static bool IsAssignment(string token)
    {
        var equals = token.IndexOf('=');
        return equals > 0 && !token.StartsWith('-') && !token.Contains('/') && !token.Contains('\\');
    }

    // The command name of a token: without a path, a cmd "@" prefix or an extension. A token with a backslash
    // also counts without it, because on POSIX "r\m" is "rm" (and "\rm" skips an alias).
    private static IEnumerable<string> CommandNames(string token)
    {
        var trimmed = token.TrimStart('@', '^');
        yield return CommandName(trimmed);
        if (trimmed.Contains('\\'))
        {
            yield return CommandName(trimmed.Replace("\\", string.Empty));
        }
    }

    private static string CommandName(string token)
    {
        var name = token[(Math.Max(token.LastIndexOf('/'), token.LastIndexOf('\\')) + 1)..];
        foreach (var extension in new[] { ".exe", ".cmd", ".bat", ".ps1" })
        {
            if (name.EndsWith(extension, StringComparison.Ordinal))
            {
                return name[..^extension.Length];
            }
        }

        return name;
    }

    private sealed record BlockRule(string Command, bool CommandIsPrefix, params string[] Arguments)
    {
        public BlockRule(string command, params string[] arguments)
            : this(command, false, arguments)
        {
        }

        public bool Matches(string commandWord, IReadOnlyList<string> tokens, int commandIndex)
        {
            var commandMatches = CommandIsPrefix
                ? commandWord.StartsWith(Command, StringComparison.Ordinal)
                : commandWord.Equals(Command, StringComparison.Ordinal);
            if (!commandMatches)
            {
                return false;
            }

            // Each required argument must appear, in order, later in the same segment.
            var next = commandIndex + 1;
            foreach (var argument in Arguments)
            {
                while (next < tokens.Count && !MatchesArgument(tokens[next], argument))
                {
                    next++;
                }

                if (next >= tokens.Count)
                {
                    return false;
                }

                next++;
            }

            return true;
        }

        // "a|b" lists alternatives. A short flag such as "-f" also matches clusters like "-xdf".
        private static bool MatchesArgument(string token, string argument)
        {
            foreach (var alternative in argument.Split('|'))
            {
                if (token.StartsWith(alternative, StringComparison.Ordinal))
                {
                    return true;
                }

                if (alternative.Length == 2
                    && alternative[0] == '-'
                    && token.Length > 1
                    && token[0] == '-'
                    && token[1] != '-'
                    && token.Contains(alternative[1]))
                {
                    return true;
                }
            }

            return false;
        }

        public string Describe() =>
            Arguments.Length == 0
                ? Command
                : $"{Command} {string.Join(' ', Arguments.Select(argument => argument.Split('|')[0]))}";
    }
}
