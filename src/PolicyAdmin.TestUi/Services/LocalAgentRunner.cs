using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using PolicyAdmin.AgentCore;

namespace PolicyAdmin.TestUi.Services;

/// <summary>Settings for the local Ollama agent. Bound from the "LocalAgent" config section.</summary>
public sealed class LocalAgentOptions
{
    public string OllamaUrl { get; set; } = "http://localhost:11434";
    public string DefaultModel { get; set; } = "gpt-oss:20b";
    public int NumCtx { get; set; } = 16384;
    public int MaxIterationsPerRequest { get; set; } = 8;
}

public sealed record OllamaStatus(bool Ok, string? Version, IReadOnlyList<string> Models, string? Error);

/// <summary>One turn for the local agent. <see cref="History"/> belongs to the chat and grows with each turn.</summary>
public sealed record LocalTurnRequest(string Prompt, List<ChatMessage> History, string Model, bool WritesAllowed, string? Instructions);

/// <summary>
/// Runs the same agent as PolicyAdmin.Agent (from PolicyAdmin.AgentCore) inside the web app, and turns what it does
/// into <see cref="AgentEvent"/>s for the page. Write calls are refused when write tools are off, and otherwise wait
/// for the person on the page to approve them.
/// </summary>
public sealed class LocalAgentRunner(IOptions<LocalAgentOptions> localOptions, IOptions<ClaudeCliOptions> cliOptions,
                                     IHttpClientFactory httpFactory, ILogger<LocalAgentRunner> logger)
{
    private readonly LocalAgentOptions _o = localOptions.Value;
    private readonly string _serverName = cliOptions.Value.McpServerName;
    private readonly string _mcpUrl = cliOptions.Value.McpUrl;

    public string OllamaUrl => _o.OllamaUrl;
    public string DefaultModel => _o.DefaultModel;

    /// <summary>Whether Ollama is up, and which chat models it has (embedding models are left out).</summary>
    public async Task<OllamaStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var http = httpFactory.CreateClient("probe");
        try
        {
            var version = (await http.GetFromJsonAsync<JsonObject>(new Uri(new Uri(_o.OllamaUrl), "/api/version"), ct))?["version"]?.GetValue<string>();
            var tags = await http.GetFromJsonAsync<JsonObject>(new Uri(new Uri(_o.OllamaUrl), "/api/tags"), ct);
            var models = tags?["models"]?.AsArray()
                .Select(m => m?["name"]?.GetValue<string>())
                .OfType<string>()
                .Where(n => !n.Contains("embed", StringComparison.OrdinalIgnoreCase))
                .Order()
                .ToList() ?? [];
            return new OllamaStatus(true, version, models, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new OllamaStatus(false, null, [], ex is TaskCanceledException ? "timed out" : ex.Message);
        }
    }

    public async IAsyncEnumerable<AgentEvent> RunTurnAsync(LocalTurnRequest req, [EnumeratorCancellation] CancellationToken ct)
    {
        // The agent runs on its own task and reports through a channel, because tool calls (and approvals) happen
        // inside the model's streaming loop, interleaved with its text.
        var channel = Channel.CreateUnbounded<AgentEvent>();
        var observer = new ChannelObserver(channel.Writer, req.WritesAllowed, _serverName);

        var producer = Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var options = new PolicyAgentOptions
                {
                    McpUrl = _mcpUrl, OllamaUrl = _o.OllamaUrl, Model = req.Model,
                    NumCtx = _o.NumCtx, MaxIterationsPerRequest = _o.MaxIterationsPerRequest,
                };
                PolicyAgent agent;
                try { agent = await PolicyAgent.ConnectAsync(options, observer, ct); }
                catch (HttpRequestException ex) { throw new AgentSetupException($"Couldn't connect to the MCP server at {_mcpUrl} ({ex.Message}). Is PolicyAdmin.Mcp running?"); }

                await using var _ = agent;
                channel.Writer.TryWrite(new SessionStarted(req.Model, [new McpServerStatus(_serverName, "connected")],
                                                          agent.Tools.Select(t => t.Name).ToList()));

                // The system prompt is fixed for the chat, like Claude Code's: built on the first turn only.
                if (req.History.Count == 0) req.History.Add(new ChatMessage(ChatRole.System, agent.BuildSystemPrompt(req.Instructions)));
                req.History.Add(new ChatMessage(ChatRole.User, req.Prompt));

                long inputTokens = 0, outputTokens = 0;
                var reasoningChars = 0;
                await foreach (var update in agent.RunAsync(req.History, ct))
                {
                    foreach (var content in update.Contents)
                    {
                        switch (content)
                        {
                            case TextReasoningContent r when !string.IsNullOrEmpty(r.Text):
                                reasoningChars += r.Text.Length;
                                channel.Writer.TryWrite(new Thinking(reasoningChars / 4)); // roughly 4 characters a token
                                break;
                            case TextContent t when !string.IsNullOrEmpty(t.Text):
                                channel.Writer.TryWrite(new AssistantTextDelta(t.Text));
                                break;
                            case UsageContent u:
                                inputTokens += u.Details.InputTokenCount ?? 0;
                                outputTokens += u.Details.OutputTokenCount ?? 0;
                                break;
                        }
                    }
                }

                channel.Writer.TryWrite(new TurnCompleted(false, "success", null, (int)sw.ElapsedMilliseconds, observer.ModelTurns, null,
                                                          inputTokens > 0 ? inputTokens : null, outputTokens > 0 ? outputTokens : null));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                channel.Writer.TryWrite(new CliFailed("Stopped."));
            }
            catch (AgentSetupException ex)
            {
                channel.Writer.TryWrite(new CliFailed(ex.Message));
            }
            catch (HttpRequestException ex)
            {
                channel.Writer.TryWrite(new CliFailed($"Couldn't reach Ollama at {_o.OllamaUrl} ({ex.Message}). Is Ollama running, and is '{req.Model}' pulled?"));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Local agent turn failed");
                channel.Writer.TryWrite(new CliFailed($"{ex.GetType().Name}: {ex.Message}"));
            }
            finally
            {
                channel.Writer.Complete();
            }
        }, CancellationToken.None);

        await foreach (var e in channel.Reader.ReadAllAsync(CancellationToken.None))
            yield return e;
        await producer;
    }

    private sealed class AgentSetupException(string message) : Exception(message);

    /// <summary>Turns the agent's tool calls into page events, and makes the approval decision for write calls.</summary>
    private sealed class ChannelObserver(ChannelWriter<AgentEvent> writer, bool writesAllowed, string serverName) : IToolCallObserver
    {
        private int _maxIteration = -1;

        /// <summary>Model requests in this turn: one per round of tool calls, plus the final answer.</summary>
        public int ModelTurns => _maxIteration + 2;

        public void ToolCalled(AgentToolCall call)
        {
            _maxIteration = Math.Max(_maxIteration, call.Iteration);
            // Same naming as Claude Code's, so the page treats both agents' calls alike.
            writer.TryWrite(new ToolCallStarted(call.Id, $"mcp__{serverName}__{call.Name}", call.ArgumentsJson));
        }

        public async ValueTask<ToolDecision> ApproveAsync(AgentToolCall call, CancellationToken ct)
        {
            if (!writesAllowed)
                return ToolDecision.Decline("This tool is switched off in this session (write tools are off), so the call was not made. " +
                                            "Tell the user it couldn't be done here. Do not retry it.");

            var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            writer.TryWrite(new ApprovalRequested(call.Id, decision));
            using var _ = ct.Register(() => decision.TrySetCanceled(ct));
            return await decision.Task
                ? ToolDecision.Allow
                : ToolDecision.Decline("The user declined this tool call. Do not retry it. Ask the user what they would like to do instead.");
        }

        public void ToolDeclined(AgentToolCall call, string messageToModel) => writer.TryWrite(new ToolCallDenied(call.Id, messageToModel));

        public void ToolReturned(AgentToolCall call, string resultText, bool isError) =>
            writer.TryWrite(new ToolCallCompleted(call.Id, resultText, isError));
    }
}
