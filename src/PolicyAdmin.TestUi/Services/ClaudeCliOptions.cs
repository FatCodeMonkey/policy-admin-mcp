namespace PolicyAdmin.TestUi.Services;

/// <summary>Settings for running the Claude Code CLI headless. Bound from the "ClaudeCli" config section.</summary>
public sealed class ClaudeCliOptions
{
    /// <summary>The claude executable. A bare name is looked up on PATH.</summary>
    public string Executable { get; set; } = "claude";

    /// <summary>Folder the CLI runs in. Kept away from the repo so the CLI doesn't pick up its CLAUDE.md or .mcp.json.
    /// Empty means %TEMP%\PolicyAdmin.TestUi.</summary>
    public string WorkingDirectory { get; set; } = "";

    public string McpServerName { get; set; } = "policy-admin";
    public string McpUrl { get; set; } = "http://localhost:5090/mcp";

    /// <summary>Only used for the status check in the header. The CLI never talks to the API directly.</summary>
    public string PolicyApiUrl { get; set; } = "http://localhost:5080";

    /// <summary>Tools allowed when write tools are off, used only if the MCP server's tool list can't be read
    /// (normally the tools marked readOnlyHint are used). With write tools on, every tool on the server is allowed.</summary>
    public string[] ReadOnlyTools { get; set; } = ["SearchPolicies", "GetPolicy"];

    public string[] Models { get; set; } = ["sonnet", "haiku", "opus"];
    public string DefaultModel { get; set; } = "sonnet";

    /// <summary>Starting text for the agent system prompt. Empty means Claude Code's own default prompt.</summary>
    public string DefaultSystemPrompt { get; set; } = "";

    /// <summary>When false (the default), ANTHROPIC_API_KEY is removed from the CLI's environment so it uses
    /// your Claude subscription sign-in rather than billing an API key.</summary>
    public bool PassApiKey { get; set; }
}
