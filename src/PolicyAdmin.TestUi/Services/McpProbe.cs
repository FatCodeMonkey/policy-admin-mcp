using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace PolicyAdmin.TestUi.Services;

public sealed record McpToolParam(string Name, string? Type, string? Description, bool Required);

public sealed record McpToolInfo(string Name, string? Description, bool ReadOnly, bool Destructive, bool Idempotent,
                                 IReadOnlyList<McpToolParam> Params);

public sealed record ProbeResult(
    bool McpOk, string? McpError, string? ServerName, string? ServerVersion, string? Instructions,
    IReadOnlyList<McpToolInfo> Tools,
    bool ApiOk, string? ApiError);

/// <summary>
/// Checks that the MCP server and the API behind it are up, and reads the tool list the way an agent
/// would (MCP initialize + tools/list over Streamable HTTP), so the page can show the descriptions and
/// hints the model actually sees.
/// </summary>
public sealed class McpProbe(IHttpClientFactory httpFactory, IOptions<ClaudeCliOptions> options)
{
    private readonly ClaudeCliOptions _o = options.Value;

    public async Task<ProbeResult> ProbeAsync(CancellationToken ct = default)
    {
        var http = httpFactory.CreateClient("probe");
        var (apiOk, apiError) = await CheckApiAsync(http, ct);

        try
        {
            var init = await RpcAsync(http, 1, "initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "policyadmin-testui", ["version"] = "1.0" },
            }, ct);
            var list = await RpcAsync(http, 2, "tools/list", new JsonObject(), ct);

            var tools = list?["tools"]?.AsArray().Select(ParseTool).ToList() ?? [];
            return new ProbeResult(true, null,
                init?["serverInfo"]?["name"]?.GetValue<string>(), init?["serverInfo"]?["version"]?.GetValue<string>(),
                init?["instructions"]?.GetValue<string>(), tools, apiOk, apiError);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            var msg = ex is TaskCanceledException ? "timed out" : ex.Message;
            return new ProbeResult(false, msg, null, null, null, [], apiOk, apiError);
        }
    }

    private async Task<(bool, string?)> CheckApiAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var r = await http.GetAsync(new Uri(new Uri(_o.PolicyApiUrl), "/openapi/v1.json"), ct);
            return r.IsSuccessStatusCode ? (true, null) : (false, $"HTTP {(int)r.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, ex is TaskCanceledException ? "timed out" : ex.Message);
        }
    }

    private async Task<JsonNode?> RpcAsync(HttpClient http, int id, string method, JsonObject @params, CancellationToken ct)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params };
        using var req = new HttpRequestMessage(HttpMethod.Post, _o.McpUrl)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync(ct);

        // The reply is either plain JSON or an SSE stream of "data: {...}" lines.
        var json = text.TrimStart().StartsWith('{')
            ? text
            : text.Split('\n').Last(l => l.StartsWith("data:"))[5..];
        var msg = JsonNode.Parse(json);
        if (msg?["error"] is { } err) throw new InvalidOperationException(err["message"]?.GetValue<string>() ?? "JSON-RPC error");
        return msg?["result"];
    }

    private static McpToolInfo ParseTool(JsonNode? t)
    {
        var a = t?["annotations"];
        var schema = t?["inputSchema"];
        var required = schema?["required"]?.AsArray().Select(x => x?.GetValue<string>()).ToHashSet() ?? [];
        var props = schema?["properties"]?.AsObject()
            .Select(p => new McpToolParam(p.Key, TypeOf(p.Value?["type"]), p.Value?["description"]?.GetValue<string>(), required.Contains(p.Key)))
            .ToList() ?? [];

        return new McpToolInfo(
            t?["name"]?.GetValue<string>() ?? "?",
            t?["description"]?.GetValue<string>(),
            Bool(a?["readOnlyHint"]), Bool(a?["destructiveHint"]), Bool(a?["idempotentHint"]),
            props);
    }

    private static bool Bool(JsonNode? n) => n?.GetValueKind() == JsonValueKind.True;

    // "type" is a string, or an array such as ["string", "null"] for optional parameters.
    private static string? TypeOf(JsonNode? n) => n switch
    {
        JsonArray arr => string.Join(" | ", arr.Select(x => x?.GetValue<string>()).Where(x => x != "null")),
        JsonValue v => v.GetValue<string>(),
        _ => null,
    };
}
