namespace PolicyAdmin.TestUi.Services;

/// <summary>
/// What one chat turn produced, from either agent: parsed from the Claude Code CLI's stream-json output
/// (<see cref="ClaudeCliRunner"/>) or raised by the local Ollama agent (<see cref="LocalAgentRunner"/>).
/// </summary>
public abstract record AgentEvent;

public sealed record SessionStarted(string Model, IReadOnlyList<McpServerStatus> McpServers, IReadOnlyList<string> Tools) : AgentEvent;
public sealed record McpServerStatus(string Name, string Status);

public sealed record Thinking(int EstimatedTokens) : AgentEvent;

/// <summary>A complete text block (Claude Code sends whole blocks).</summary>
public sealed record AssistantText(string Text) : AgentEvent;

/// <summary>A streamed piece of text, to append to the text so far (the local agent streams).</summary>
public sealed record AssistantTextDelta(string Text) : AgentEvent;

public sealed record ToolCallStarted(string Id, string Name, string InputJson) : AgentEvent;
public sealed record ToolCallCompleted(string Id, string Output, bool IsError) : AgentEvent;
public sealed record ToolCallDenied(string Id, string Message) : AgentEvent;

/// <summary>A write call is waiting for the person using the page. Set the result to true to let it run.</summary>
public sealed record ApprovalRequested(string Id, TaskCompletionSource<bool> Decision) : AgentEvent;

/// <summary>End of the turn. Claude Code reports an API-equivalent cost; the local agent reports token counts.</summary>
public sealed record TurnCompleted(bool IsError, string Subtype, decimal? CostUsd, int DurationMs, int ModelTurns, string? ResultText,
                                   long? InputTokens = null, long? OutputTokens = null) : AgentEvent;

/// <summary>The agent couldn't start, stopped without a result, or was stopped by the user.</summary>
public sealed record CliFailed(string Message) : AgentEvent;

public sealed record CliTurnRequest(
    string Prompt,
    Guid SessionId,
    bool ResumeSession,
    string Model,
    string? Effort,
    IReadOnlyList<string>? AllowedTools, // bare tool names; null allows every tool on the server
    string? SystemPrompt);
