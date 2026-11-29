using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartVoiceAgent.Core.Interfaces;
using SmartVoiceAgent.Core.Models.Agents;

namespace SmartVoiceAgent.Infrastructure.Agent.Runtime;

/// <summary>
/// Applies the user's deny rules, then allow rules, then the approval mode. Saved in
/// <c>%AppData%/Kam/agent-permissions.json</c>. A <see cref="ToolRisk.Delegate"/> tool hands work to another agent
/// Kam cannot gate, so it always asks unless a deny rule blocks it.
/// </summary>
public sealed class ToolPermissionService : IToolPermissionService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly ILogger? _logger;
    private PermissionState _state;

    /// <summary>
    /// Creates the service with the default file location.
    /// </summary>
    /// <param name="options">Runtime options; supplies the default mode when nothing is saved yet.</param>
    /// <param name="logger">Logger for unreadable files and rules that do not parse.</param>
    public ToolPermissionService(IOptions<AgentRuntimeOptions> options, ILogger<ToolPermissionService>? logger = null)
        : this(DefaultPath(), options.Value.ApprovalMode, logger)
    {
    }

    /// <summary>
    /// Creates the service with an explicit file location.
    /// </summary>
    /// <param name="filePath">Where rules are saved.</param>
    /// <param name="defaultMode">Mode used when the file does not exist.</param>
    /// <param name="logger">Logger for unreadable files and rules that do not parse.</param>
    public ToolPermissionService(string filePath, ApprovalMode defaultMode = ApprovalMode.Ask, ILogger? logger = null)
    {
        _filePath = filePath;
        _logger = logger;
        _state = Load(filePath) ?? new PermissionState { Mode = defaultMode };
    }

    /// <inheritdoc />
    public ApprovalMode Mode
    {
        get
        {
            lock (_gate)
            {
                return _state.Mode;
            }
        }
        set
        {
            lock (_gate)
            {
                _state.Mode = value;
                Save();
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> AllowRules
    {
        get
        {
            lock (_gate)
            {
                return _state.AllowedTools.OrderBy(rule => rule, StringComparer.Ordinal).ToArray();
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> DenyRules
    {
        get
        {
            lock (_gate)
            {
                return _state.DeniedTools.OrderBy(rule => rule, StringComparer.Ordinal).ToArray();
            }
        }
    }

    /// <inheritdoc />
    public ToolPermissionDecision Evaluate(AgentToolDescriptor tool, string argumentsJson)
    {
        lock (_gate)
        {
            if (Matches(_state.DeniedTools, tool.Name, argumentsJson, isDenyRule: true))
            {
                return ToolPermissionDecision.Deny;
            }

            if (tool.Risk == ToolRisk.Delegate)
            {
                return ToolPermissionDecision.Ask;
            }

            // Starting a subagent changes nothing by itself; each of its tool calls passes this gate.
            if (tool.Risk == ToolRisk.Agent)
            {
                return ToolPermissionDecision.Allow;
            }

            if (Matches(_state.AllowedTools, tool.Name, argumentsJson, isDenyRule: false))
            {
                return ToolPermissionDecision.Allow;
            }

            return (_state.Mode, tool.Risk) switch
            {
                (ApprovalMode.FullAuto, _) => ToolPermissionDecision.Allow,
                (_, ToolRisk.Read or ToolRisk.Network) => ToolPermissionDecision.Allow,
                (ApprovalMode.AutoEdit, ToolRisk.Write) => ToolPermissionDecision.Allow,
                _ => ToolPermissionDecision.Ask
            };
        }
    }

    /// <inheritdoc />
    public string SuggestAllowRule(AgentToolDescriptor tool, string argumentsJson) =>
        tool.Risk == ToolRisk.Delegate ? string.Empty : ToolPermissionRule.Suggest(tool.Name, argumentsJson);

    /// <inheritdoc />
    public void AddRule(string rule, bool allow)
    {
        var parsed = ToolPermissionRule.TryParse(rule)
            ?? throw new ArgumentException($"'{rule}' is not a permission rule.", nameof(rule));

        lock (_gate)
        {
            (allow ? _state.DeniedTools : _state.AllowedTools).Remove(parsed.Text);
            if ((allow ? _state.AllowedTools : _state.DeniedTools).Add(parsed.Text))
            {
                Save();
            }
        }
    }

    /// <inheritdoc />
    public void RemoveRule(string rule)
    {
        lock (_gate)
        {
            var removed = _state.AllowedTools.Remove(rule.Trim()) | _state.DeniedTools.Remove(rule.Trim());
            if (removed)
            {
                Save();
            }
        }
    }

    private static bool Matches(IEnumerable<string> rules, string toolName, string argumentsJson, bool isDenyRule) =>
        rules.Any(rule => ToolPermissionRule.TryParse(rule)?.Matches(toolName, argumentsJson, isDenyRule) == true);

    private void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write beside the file and swap it in, so a crash never leaves half a file.
            var temp = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(_state, JsonOptions));
                File.Move(temp, _filePath, overwrite: true);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        }
        catch (IOException)
        {
            // Rules still apply for this session when the file cannot be written.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private PermissionState? Load(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            var state = JsonSerializer.Deserialize<PermissionState>(File.ReadAllText(filePath), JsonOptions);
            if (state is null)
            {
                return null;
            }

            state.AllowedTools = new HashSet<string>(state.AllowedTools ?? [], StringComparer.Ordinal);
            state.DeniedTools = new HashSet<string>(state.DeniedTools ?? [], StringComparer.Ordinal);
            foreach (var rule in state.DeniedTools.Concat(state.AllowedTools).Where(rule => ToolPermissionRule.TryParse(rule) is null))
            {
                // An unparsable deny rule blocks nothing, so say so instead of dropping it quietly.
                _logger?.LogWarning("Permission rule '{Rule}' in {Path} is not valid and is ignored", rule, filePath);
            }

            return state;
        }
        catch (JsonException ex)
        {
            KeepCorruptFile(filePath, ex);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void KeepCorruptFile(string filePath, Exception error)
    {
        // The next save would overwrite the file, so keep what the user had.
        try
        {
            File.Copy(filePath, filePath + ".corrupt", overwrite: true);
            _logger?.LogWarning(error, "Could not read {Path}; kept a copy as {Copy} and started with defaults", filePath, filePath + ".corrupt");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not read {Path} and could not keep a copy", filePath);
        }
    }

    private static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Kam",
        "agent-permissions.json");

    private sealed class PermissionState
    {
        public ApprovalMode Mode { get; set; } = ApprovalMode.Ask;

        // Allow rules; the name predates argument patterns and is kept so saved files still load.
        public HashSet<string> AllowedTools { get; set; } = new(StringComparer.Ordinal);

        public HashSet<string> DeniedTools { get; set; } = new(StringComparer.Ordinal);
    }
}
