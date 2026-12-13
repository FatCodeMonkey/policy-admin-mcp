using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using PolicyAdmin.Agent;
using PolicyAdmin.AgentCore;

// A minimal, fully local AI agent: a local Ollama model + the PoC's MCP server. Nothing leaves the machine.
// The agent itself (MCP client, approval gate, Ollama chat client, system prompt) is in PolicyAdmin.AgentCore,
// shared with the Test UI. This file is the console front end.
//
//   dotnet run --project src/PolicyAdmin.Agent [-- --model mistral-small3.2:24b]

Console.OutputEncoding = System.Text.Encoding.UTF8;   // for £ and the ⚙ ← ✗ markers
var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json")
    .AddCommandLine(args, new Dictionary<string, string> { ["--model"] = "Ollama:Model", ["--mcp"] = "Mcp:Url" })
    .Build();

var options = new PolicyAgentOptions
{
    McpUrl = config["Mcp:Url"]!,
    OllamaUrl = config["Ollama:Url"]!,
    Model = config["Ollama:Model"]!,
    NumCtx = int.Parse(config["Ollama:NumCtx"] ?? "16384"),
};

await using var agent = await PolicyAgent.ConnectAsync(options, new ConsoleApprovals());
Ui.Info($"Connected to MCP server '{agent.ServerName}' · {agent.Tools.Count} tools: {string.Join(", ", agent.Tools.Select(t => t.Name))}");
Ui.Info($"Model: {agent.Model} on {options.OllamaUrl} (local)");

List<ChatMessage> history = [new(ChatRole.System, agent.BuildSystemPrompt())];

Ui.Info("Ask a question about policies, or type 'exit'.\n");
while (true)
{
    var question = Ui.Prompt("You");
    if (question is null || question.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase)) break;
    if (string.IsNullOrWhiteSpace(question)) continue;
    history.Add(new(ChatRole.User, question));

    Ui.AgentStart();
    try
    {
        await foreach (var u in agent.RunAsync(history))
            if (!string.IsNullOrEmpty(u.Text)) Ui.AgentText(u.Text);
    }
    catch (Exception ex) { Ui.Error($"{ex.GetType().Name}: {ex.Message}"); }
    Ui.AgentEnd();
}

namespace PolicyAdmin.Agent
{
    /// <summary>Shows each tool call, and asks the person at the keyboard before any write or destructive one runs.</summary>
    sealed class ConsoleApprovals : IToolCallObserver
    {
        public void ToolCalled(AgentToolCall call) => Ui.ToolCall(call.Name, Label(call.Kind), call.ArgumentsJson);

        public ValueTask<ToolDecision> ApproveAsync(AgentToolCall call, CancellationToken ct) =>
            ValueTask.FromResult(Ui.Confirm($"Allow {Label(call.Kind)} tool {call.Name}?")
                ? ToolDecision.Allow
                : ToolDecision.Decline("The user declined this tool call. Do not retry it. Ask the user what they would like to do instead."));

        public void ToolDeclined(AgentToolCall call, string messageToModel) => Ui.ToolResult(false, "declined by the user");

        public void ToolReturned(AgentToolCall call, string resultText, bool isError) => Ui.ToolResult(!isError, Ui.Shorten(resultText));

        static string Label(ToolKind kind) => kind switch
        {
            ToolKind.Read => "read-only",
            ToolKind.Destructive => "DESTRUCTIVE",
            _ => "write",
        };
    }

    static class Ui
    {
        static bool midLine;
        public static void Info(string s) => Write(ConsoleColor.DarkGray, s + "\n");
        public static void Error(string s) => Write(ConsoleColor.Red, "\n  ! " + s + "\n");
        public static string? Prompt(string who) { Write(ConsoleColor.Cyan, $"{who}> "); var s = Console.ReadLine(); Echo(s); return s; }
        public static void AgentStart() { Write(ConsoleColor.Green, "Agent> "); midLine = true; }
        public static void AgentText(string s) { if (!midLine) { Write(ConsoleColor.Green, "Agent> "); midLine = true; } Console.Write(s); }
        public static void AgentEnd() { Console.WriteLine("\n"); midLine = false; }

        public static void ToolCall(string name, string kind, string args)
        {
            if (midLine) { Console.WriteLine(); midLine = false; }
            Write(kind == "read-only" ? ConsoleColor.DarkCyan : ConsoleColor.Yellow, $"  ⚙ {name} [{kind}] {args}\n");
        }
        public static void ToolResult(bool ok, string text) =>
            Write(ok ? ConsoleColor.DarkGray : ConsoleColor.Red, $"    {(ok ? "←" : "✗")} {text}\n");

        public static bool Confirm(string question)
        {
            Write(ConsoleColor.Yellow, $"    {question} (y/n) ");
            var s = Console.ReadLine(); Echo(s);
            return s?.Trim().StartsWith('y') == true;
        }

        public static string Shorten(string text)
        {
            text = text.ReplaceLineEndings(" ");
            return text.Length > 160 ? text[..160] + "…" : text;
        }

        // When input is piped (scripted runs), echo it so the transcript reads like a conversation
        static void Echo(string? s) { if (Console.IsInputRedirected) Console.WriteLine(s); }
        static void Write(ConsoleColor c, string s) { var old = Console.ForegroundColor; Console.ForegroundColor = c; Console.Write(s); Console.ForegroundColor = old; }
    }
}
