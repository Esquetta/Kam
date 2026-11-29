namespace SmartVoiceAgent.Infrastructure.Mcp;

public class McpOptions
{
    public string TodoistApiKey { get; set; } = string.Empty;
    public string TodoistServerLink { get; set; } = string.Empty;

    /// <summary>Gets or sets how many seconds one MCP tool call may take before it returns an error result.</summary>
    public int ToolCallTimeoutSeconds { get; set; } = 120;
}
