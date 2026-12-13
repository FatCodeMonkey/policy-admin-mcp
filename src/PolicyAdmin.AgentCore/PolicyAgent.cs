using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using OllamaSharp;
using OllamaSharp.Models;

namespace PolicyAdmin.AgentCore;

public sealed class PolicyAgentOptions
{
    public string McpUrl { get; set; } = "http://localhost:5090/mcp";
    public string OllamaUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "gpt-oss:20b";
    public int NumCtx { get; set; } = 16384;
    public int MaxIterationsPerRequest { get; set; } = 8;
    public float Temperature { get; set; } = 0.1f;

    /// <summary>How long to wait for Ollama to start replying. It sends nothing until the model has loaded, which can
    /// take minutes from cold, so this is well above HttpClient's default of 100 seconds.</summary>
    public TimeSpan OllamaTimeout { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// A minimal, fully local AI agent: a local Ollama model plus the PoC's MCP server. Nothing leaves the machine.
/// Shared by the console agent (PolicyAdmin.Agent) and the Test UI. The host supplies an
/// <see cref="IToolCallObserver"/>, which sees every tool call and approves the ones that write.
/// </summary>
public sealed class PolicyAgent : IAsyncDisposable
{
    /// <summary>The agent's own instructions. Today's date, a calendar and the MCP server's instructions are added by
    /// <see cref="BuildSystemPrompt"/>.</summary>
    public const string DefaultInstructions = """
        You are a policy administration assistant for an insurance team.
        - Answer only from tool results. Never invent policy numbers, customers, amounts or claims.
        - If you only know a customer's name, call SearchPolicies first to find the policy number.
        - Before calling FileClaim or CancelPolicy, show the user the exact details and ask them to confirm.
          Only call the tool after they say yes.
        - If a tool returns an error, explain the reason to the user in plain English. Don't retry blindly.
        - Use British English and £ amounts. Be brief.
        """;

    private readonly McpClient _mcp;
    private readonly HttpClient _ollamaHttp;
    private readonly IChatClient _chat;
    private readonly ChatOptions _chatOptions;

    private PolicyAgent(McpClient mcp, IList<McpClientTool> tools, HttpClient ollamaHttp, IChatClient chat, ChatOptions chatOptions, string model)
    {
        _mcp = mcp;
        Tools = tools.ToList();
        _ollamaHttp = ollamaHttp;
        _chat = chat;
        _chatOptions = chatOptions;
        Model = model;
    }

    public string Model { get; }
    public IReadOnlyList<McpClientTool> Tools { get; }
    public string? ServerName => _mcp.ServerInfo?.Name;
    public string? ServerInstructions => _mcp.ServerInstructions;

    public static async Task<PolicyAgent> ConnectAsync(PolicyAgentOptions o, IToolCallObserver observer, CancellationToken ct = default)
    {
        // 1. Connect to the MCP server and discover its tools (the same tools/list Claude Code does)
        var mcp = await McpClient.CreateAsync(new HttpClientTransport(new() { Endpoint = new Uri(o.McpUrl) }), cancellationToken: ct);
        try
        {
            var tools = await mcp.ListToolsAsync(cancellationToken: ct);

            // 2. Wrap every tool in an approval gate: the code, not the model, decides whether a call may run
            var gated = tools.Select(t => (AITool)new ApprovalGate(t, observer)).ToList();

            // 3. A local model behind the standard IChatClient interface; UseFunctionInvocation runs the tool-call loop
            var ollamaHttp = new HttpClient { BaseAddress = new Uri(o.OllamaUrl), Timeout = o.OllamaTimeout };
            IChatClient ollama = new OllamaApiClient(ollamaHttp, o.Model);
            var chat = ollama.AsBuilder()
                .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = o.MaxIterationsPerRequest)
                .Build();
            var options = new ChatOptions { Tools = gated, Temperature = o.Temperature }
                .AddOllamaOption(OllamaOption.NumCtx, o.NumCtx);

            return new PolicyAgent(mcp, tools, ollamaHttp, chat, options, o.Model);
        }
        catch
        {
            await mcp.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The system prompt: the instructions, then today's date and a calendar (small local models are poor at
    /// date arithmetic, so "on Tuesday" otherwise comes out wrong), then the MCP server's own instructions.
    /// </summary>
    public string BuildSystemPrompt(string? instructions = null)
    {
        var today = DateTime.Today;
        string Day(int offset) => today.AddDays(offset).ToString("ddd d MMM yyyy (yyyy-MM-dd)");
        var past = string.Join("; ", Enumerable.Range(1, 7).Select(i => $"{(i == 1 ? "yesterday" : $"{i} days ago")} = {Day(-i)}"));
        var ahead = string.Join("; ", Enumerable.Range(1, 7).Select(i => $"{(i == 1 ? "tomorrow" : $"in {i} days")} = {Day(i)}"));

        return $"""
            {(string.IsNullOrWhiteSpace(instructions) ? DefaultInstructions : instructions).Trim()}

            Today is {Day(0)}.
            Past week: {past}. A weekday name on its own ("on Tuesday") means the most recent one in the past week.
            Coming week: {ahead}. "Next Monday" means the first Monday after today.

            Instructions from the MCP server:
            {ServerInstructions}
            """;
    }

    /// <summary>
    /// Runs one user turn: streams the model's output while tools run through the observer. When the stream
    /// ends (or is abandoned), the reply, including tool calls and results, is appended to <paramref name="history"/>,
    /// so a follow-up like "yes, go ahead" has the context it needs.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> RunAsync(List<ChatMessage> history, [EnumeratorCancellation] CancellationToken ct = default)
    {
        List<ChatResponseUpdate> updates = [];
        try
        {
            await foreach (var u in _chat.GetStreamingResponseAsync(history, _chatOptions, ct))
            {
                updates.Add(u);
                yield return u;
            }
        }
        finally
        {
            history.AddMessages(updates);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _chat.Dispose();
        _ollamaHttp.Dispose();   // OllamaApiClient only disposes an HttpClient it created itself
        await _mcp.DisposeAsync();
    }
}
