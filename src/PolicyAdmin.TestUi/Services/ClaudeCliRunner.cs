using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace PolicyAdmin.TestUi.Services;

/// <summary>
/// Runs one chat turn by starting `claude -p` (Claude Code in headless mode) with only the policy-admin
/// MCP server attached, and turns its stream-json output into <see cref="AgentEvent"/>s.
/// Each turn is a new process; follow-up turns pass --resume so the CLI reloads the conversation.
/// </summary>
public sealed class ClaudeCliRunner(IOptions<ClaudeCliOptions> options, ILogger<ClaudeCliRunner> logger)
{
    private readonly ClaudeCliOptions _o = options.Value;

    public string WorkingDirectory => string.IsNullOrWhiteSpace(_o.WorkingDirectory)
        ? Path.Combine(Path.GetTempPath(), "PolicyAdmin.TestUi")
        : _o.WorkingDirectory;

    private Task<string?>? _version;

    /// <summary>`claude --version`, or null if the CLI can't be started. Checked once.</summary>
    public Task<string?> GetVersionAsync() => _version ??= Task.Run(async () =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(_o.Executable, "--version")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? output.Trim().Split(' ')[0] : null;
        }
        catch (Win32Exception) { return null; }
    });

    public async IAsyncEnumerable<AgentEvent> RunTurnAsync(CliTurnRequest req, [EnumeratorCancellation] CancellationToken ct)
    {
        var psi = BuildStartInfo(req);
        using var process = new Process { StartInfo = psi };

        string? startError = null;
        try { process.Start(); }
        catch (Win32Exception ex)
        {
            startError = $"Couldn't start '{_o.Executable}' ({ex.Message}). Install Claude Code and sign in, " +
                         "or set ClaudeCli:Executable in appsettings.json to the full path of claude.exe.";
        }
        if (startError is not null) { yield return new CliFailed(startError); yield break; }

        // Kill the whole process tree if the user presses Stop or closes the page.
        using var _ = ct.Register(() => { try { process.Kill(entireProcessTree: true); } catch { /* already gone */ } });

        var stderr = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line) stderr.AppendLine(line);
        });

        // The prompt goes in on stdin, which avoids any command-line quoting problems.
        await process.StandardInput.WriteAsync(req.Prompt);
        process.StandardInput.Close();

        var sawResult = false;
        while (true)
        {
            string? line;
            try { line = await process.StandardOutput.ReadLineAsync(ct); }
            catch (OperationCanceledException) { break; }
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            List<AgentEvent> events;
            try { events = Parse(line); }
            catch (JsonException) { logger.LogWarning("Unparseable CLI output: {Line}", line); continue; }

            foreach (var e in events)
            {
                if (e is TurnCompleted) sawResult = true;
                yield return e;
            }
        }

        await process.WaitForExitAsync(CancellationToken.None);
        await stderrTask;

        if (ct.IsCancellationRequested)
            yield return new CliFailed("Stopped.");
        else if (!sawResult)
            yield return new CliFailed($"claude exited with code {process.ExitCode} without a result." +
                                       (stderr.Length > 0 ? $"\n{stderr.ToString().Trim()}" : ""));
    }

    private ProcessStartInfo BuildStartInfo(CliTurnRequest req)
    {
        Directory.CreateDirectory(WorkingDirectory);
        var mcpConfigPath = Path.Combine(WorkingDirectory, "mcp.json");
        File.WriteAllText(mcpConfigPath, new JsonObject
        {
            ["mcpServers"] = new JsonObject { [_o.McpServerName] = new JsonObject { ["type"] = "http", ["url"] = _o.McpUrl } },
        }.ToJsonString());

        var prefix = $"mcp__{_o.McpServerName}__";
        var allowed = req.AllowedTools is null
            ? $"mcp__{_o.McpServerName}" // every tool on the server
            : string.Join(',', req.AllowedTools.Select(t => prefix + t));

        var psi = new ProcessStartInfo(_o.Executable)
        {
            WorkingDirectory = WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        string[] args =
        [
            "-p",
            "--output-format", "stream-json", "--verbose",
            // Only the policy-admin MCP server: no built-in tools (Bash, Read, ...), no other MCP servers,
            // no user/project settings, hooks or slash commands.
            "--tools", "",
            "--strict-mcp-config", "--mcp-config", mcpConfigPath,
            "--setting-sources", "",
            "--disable-slash-commands", "--no-chrome",
            // A tool not in this list is refused automatically (nobody can answer a permission prompt here),
            // and the model is told it was refused.
            "--allowedTools", allowed,
            "--permission-prompts", "none",
            "--model", req.Model,
        ];
        foreach (var a in args) psi.ArgumentList.Add(a);

        if (!string.IsNullOrWhiteSpace(req.Effort)) { psi.ArgumentList.Add("--effort"); psi.ArgumentList.Add(req.Effort); }

        // The CLI records the system prompt on the first turn and reuses it on resume, so it's only sent then.
        if (!req.ResumeSession && !string.IsNullOrWhiteSpace(req.SystemPrompt))
        {
            psi.ArgumentList.Add("--system-prompt");
            psi.ArgumentList.Add($"{req.SystemPrompt.Trim()}\n\nToday's date is {DateTime.Now:yyyy-MM-dd} ({DateTime.Now:dddd}).");
        }

        psi.ArgumentList.Add(req.ResumeSession ? "--resume" : "--session-id");
        psi.ArgumentList.Add(req.SessionId.ToString());

        if (!_o.PassApiKey) psi.Environment.Remove("ANTHROPIC_API_KEY");

        logger.LogInformation("Starting {Exe} {Args}", _o.Executable,
            string.Join(' ', psi.ArgumentList.Select(a => a.Contains(' ') || a.Length == 0 ? $"\"{a}\"" : a)));
        return psi;
    }

    // ------------------------------------------------------------ stream-json parsing

    private static List<AgentEvent> Parse(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        var events = new List<AgentEvent>();

        switch (Str(root, "type"))
        {
            case "system":
                switch (Str(root, "subtype"))
                {
                    case "init":
                        var servers = Arr(root, "mcp_servers")
                            .Select(s => new McpServerStatus(Str(s, "name") ?? "?", Str(s, "status") ?? "?")).ToList();
                        var tools = Arr(root, "tools").Select(t => t.GetString() ?? "").ToList();
                        events.Add(new SessionStarted(Str(root, "model") ?? "", servers, tools));
                        break;
                    case "thinking_tokens":
                        events.Add(new Thinking(Int(root, "estimated_tokens")));
                        break;
                    case "permission_denied":
                        events.Add(new ToolCallDenied(Str(root, "tool_use_id") ?? "", Str(root, "message") ?? "Permission denied."));
                        break;
                }
                break;

            case "assistant":
                foreach (var block in Content(root))
                {
                    switch (Str(block, "type"))
                    {
                        case "text" when Str(block, "text") is { Length: > 0 } text:
                            events.Add(new AssistantText(text));
                            break;
                        case "tool_use":
                            var input = block.TryGetProperty("input", out var i) ? i.GetRawText() : "{}";
                            events.Add(new ToolCallStarted(Str(block, "id") ?? "", Str(block, "name") ?? "", input));
                            break;
                    }
                }
                break;

            case "user":
                foreach (var block in Content(root).Where(b => Str(b, "type") == "tool_result"))
                {
                    var isError = block.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
                    events.Add(new ToolCallCompleted(Str(block, "tool_use_id") ?? "", ToolResultText(block), isError));
                }
                break;

            case "result":
                events.Add(new TurnCompleted(
                    IsError: root.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True,
                    Subtype: Str(root, "subtype") ?? "",
                    CostUsd: root.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : 0,
                    DurationMs: Int(root, "duration_ms"),
                    ModelTurns: Int(root, "num_turns"),
                    ResultText: Str(root, "result")));
                break;
        }
        return events;
    }

    private static string ToolResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return content.GetRawText();
        return string.Join("\n", content.EnumerateArray()
            .Select(p => Str(p, "type") == "text" ? Str(p, "text") ?? "" : p.GetRawText()));
    }

    private static IEnumerable<JsonElement> Content(JsonElement root) =>
        root.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Select(x => x.Clone()).ToList()
            : [];

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.Clone()).ToList() : [];

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
}
