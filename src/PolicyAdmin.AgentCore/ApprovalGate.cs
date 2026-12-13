using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

namespace PolicyAdmin.AgentCore;

public enum ToolKind { Read, Write, Destructive }

/// <summary>One tool call the model asked for.</summary>
public sealed record AgentToolCall(string Id, string Name, ToolKind Kind, string ArgumentsJson, int Iteration);

/// <summary>Whether a write call may run. When it may not, <see cref="MessageToModel"/> is returned to the model as the tool result.</summary>
public sealed record ToolDecision(bool Allowed, string? MessageToModel = null)
{
    public static readonly ToolDecision Allow = new(true);
    public static ToolDecision Decline(string messageToModel) => new(false, messageToModel);
}

/// <summary>The host's view of tool calls: it's told about each one, and decides whether write calls run.</summary>
public interface IToolCallObserver
{
    void ToolCalled(AgentToolCall call);

    /// <summary>Only asked for tools that aren't marked read-only.</summary>
    ValueTask<ToolDecision> ApproveAsync(AgentToolCall call, CancellationToken ct);

    void ToolDeclined(AgentToolCall call, string messageToModel);
    void ToolReturned(AgentToolCall call, string resultText, bool isError);
}

/// <summary>
/// Wraps an MCP tool. Read-only tools run straight away; write and destructive tools only run if the observer
/// approves. This mirrors what Claude Code does with the MCP tool annotations, but it's enforced in code
/// rather than left to the model.
/// </summary>
internal sealed class ApprovalGate(McpClientTool tool, IToolCallObserver observer) : DelegatingAIFunction(tool)
{
    private static readonly JsonSerializerOptions Compact = new(AIJsonUtilities.DefaultOptions) { WriteIndented = false };

    private ToolKind Kind => tool.ProtocolTool.Annotations switch
    {
        { ReadOnlyHint: true } => ToolKind.Read,
        { DestructiveHint: true } => ToolKind.Destructive,
        _ => ToolKind.Write,
    };

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken ct)
    {
        var context = FunctionInvokingChatClient.CurrentContext;
        var args = JsonSerializer.Serialize(
            arguments.Where(kv => kv.Value is not null and not JsonElement { ValueKind: JsonValueKind.Null })
                     .ToDictionary(kv => kv.Key, kv => kv.Value),
            Compact);
        var call = new AgentToolCall(context?.CallContent.CallId ?? Guid.NewGuid().ToString("n"), tool.Name, Kind, args, context?.Iteration ?? 0);
        observer.ToolCalled(call);

        if (Kind != ToolKind.Read)
        {
            var decision = await observer.ApproveAsync(call, ct);
            if (!decision.Allowed)
            {
                var message = decision.MessageToModel ?? "This tool call was not allowed. Do not retry it.";
                observer.ToolDeclined(call, message);
                return message;
            }
        }

        object? result;
        try
        {
            result = await base.InvokeCoreAsync(arguments, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            observer.ToolReturned(call, ex.Message, isError: true);
            throw;
        }

        var (text, isError) = Describe(result);
        observer.ToolReturned(call, text, isError);
        return result;
    }

    /// <summary>The result as text, and whether the server flagged it as an error (CallToolResult.isError).</summary>
    private static (string Text, bool IsError) Describe(object? result)
    {
        switch (result)
        {
            case null: return ("", false);
            case string s: return (s, false);
            case TextContent t: return (t.Text, false);
            case JsonElement { ValueKind: JsonValueKind.Object } e when e.TryGetProperty("content", out var content)
                                                                       && content.ValueKind == JsonValueKind.Array:
                var text = string.Join("\n", content.EnumerateArray()
                    .Where(c => c.TryGetProperty("type", out var type) && type.GetString() == "text")
                    .Select(c => c.GetProperty("text").GetString()));
                var isError = e.TryGetProperty("isError", out var err) && err.ValueKind == JsonValueKind.True;
                return (text, isError);
            case JsonElement e: return (e.GetRawText(), false);
            default: return (JsonSerializer.Serialize(result, Compact), false);
        }
    }
}
