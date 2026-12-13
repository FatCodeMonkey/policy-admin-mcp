using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace PolicyAdmin.TestUi.Components.Pages;

/// <summary>One question and everything the agent did to answer it.</summary>
public enum AgentKind { Claude, Local }

public sealed class Turn
{
    public required string Prompt { get; init; }
    public required AgentKind Agent { get; init; }
    public required string Model { get; init; }
    public required bool WritesAllowed { get; init; }
    public List<TurnStep> Steps { get; } = [];
    public bool Running { get; set; } = true;
    public int ThinkingTokens { get; set; }
    public TurnStats? Stats { get; set; }
    public string? Error { get; set; }
}

/// <summary>Claude Code reports an API-equivalent cost; the local agent reports token counts instead.</summary>
public sealed record TurnStats(int ModelTurns, int DurationMs, decimal? CostUsd, long? InputTokens, long? OutputTokens);

public abstract class TurnStep;

public sealed class TextStep(string text) : TurnStep { public string Text { get; set; } = text; }

public enum ToolCallState { Running, AwaitingApproval, Succeeded, Failed, Denied }
public enum ToolKind { Read, Write, Destructive }

public sealed class ToolStep : TurnStep
{
    public required string Id { get; init; }
    public required string Server { get; init; }
    public required string Tool { get; init; }
    public required string InputJson { get; init; }
    public required ToolKind Kind { get; init; }
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string? Output { get; set; }
    public ToolCallState State { get; set; } = ToolCallState.Running;

    /// <summary>Set while a write call waits for Approve or Decline (local agent only).</summary>
    public TaskCompletionSource<bool>? Approval { get; set; }

    /// <summary>Why the call didn't run: "write tools off" or "declined by you".</summary>
    public string? DenyReason { get; set; }

    public string DurationText
    {
        get
        {
            if (CompletedAt is not { } done) return "";
            var ms = (done - StartedAt).TotalMilliseconds;
            return ms < 1000 ? $"{ms:0} ms" : $"{ms / 1000:0.0} s";
        }
    }

    /// <summary>"mcp__policy-admin__GetPolicy" → ("policy-admin", "GetPolicy").</summary>
    public static (string Server, string Tool) SplitName(string name)
    {
        var parts = name.Split("__");
        return parts is ["mcp", var server, var tool] ? (server, tool) : ("", name);
    }

    /// <summary>Short one-line view of the arguments, e.g. policyNumber: HOM-100234.</summary>
    public string ArgsSummary()
    {
        try
        {
            using var doc = JsonDocument.Parse(InputJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return "";
            return string.Join("  ·  ", doc.RootElement.EnumerateObject().Select(p =>
                $"{p.Name}: {(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}"));
        }
        catch (JsonException) { return ""; }
    }
}

public static partial class Json
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep £, quotes and apostrophes readable
    };

    /// <summary>
    /// Pretty-prints JSON. Text with JSON at the end (e.g. "Policy API returned 404 Not Found: {...}")
    /// keeps its prefix on its own line. Anything else comes back unchanged.
    /// </summary>
    public static string Pretty(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? "";
        if (TryIndent(text) is { } whole) return whole;

        var start = text.IndexOfAny(['{', '[']);
        if (start > 0 && TryIndent(text[start..]) is { } tail) return text[..start].TrimEnd() + "\n\n" + tail;
        return text;
    }

    private static string? TryIndent(string s)
    {
        try
        {
            using var doc = JsonDocument.Parse(s);
            return JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Pretty-printed JSON as HTML with spans for syntax colouring. Everything is HTML-encoded.</summary>
    public static MarkupString Highlight(string? text)
    {
        var pretty = Pretty(text);
        var sb = new StringBuilder();
        var last = 0;
        foreach (Match m in Token().Matches(pretty))
        {
            sb.Append(WebUtility.HtmlEncode(pretty[last..m.Index]));
            var cls = m.Groups["key"].Success ? "k" : m.Groups["str"].Success ? "s" : m.Groups["num"].Success ? "n" : "b";
            sb.Append($"<span class=\"j{cls}\">").Append(WebUtility.HtmlEncode(m.Value)).Append("</span>");
            last = m.Index + m.Length;
        }
        sb.Append(WebUtility.HtmlEncode(pretty[last..]));
        return new MarkupString(sb.ToString());
    }

    [GeneratedRegex("""(?<key>"(?:\\.|[^"\\])*"(?=\s*:))|(?<str>"(?:\\.|[^"\\])*")|(?<num>-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)|(?<lit>\b(?:true|false|null)\b)""")]
    private static partial Regex Token();
}

/// <summary>Small stroke icons (24×24 viewBox), inlined so the app has no icon dependency.</summary>
public static class Icons
{
    private static MarkupString Svg(string body, string cls = "") => new(
        $"""<svg class="icon {cls}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">{body}</svg>""");

    public static readonly MarkupString Shield = Svg("""<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/><path d="M9 12l2 2 4-4"/>""");
    public static readonly MarkupString Spark = Svg("""<path d="M12 3l1.8 5.4L19 10l-5.2 1.6L12 17l-1.8-5.4L5 10l5.2-1.6z"/><path d="M19 17l.7 2 .3.3 2 .7-2 .7-.3.3-.7 2-.7-2-.3-.3-2-.7 2-.7.3-.3z"/>""");
    public static readonly MarkupString Send = Svg("""<path d="M12 19V5"/><path d="M5 12l7-7 7 7"/>""");
    public static readonly MarkupString Stop = Svg("""<rect x="7" y="7" width="10" height="10" rx="1.5" fill="currentColor" stroke="none"/>""");
    public static readonly MarkupString Check = Svg("""<path d="M20 6L9 17l-5-5"/>""");
    public static readonly MarkupString Cross = Svg("""<path d="M18 6L6 18M6 6l12 12"/>""");
    public static readonly MarkupString Ban = Svg("""<circle cx="12" cy="12" r="9"/><path d="M5.6 5.6l12.8 12.8"/>""");
    public static readonly MarkupString Alert = Svg("""<path d="M12 3l10 18H2z"/><path d="M12 10v4M12 17.5v.01"/>""");
    public static readonly MarkupString Plus = Svg("""<path d="M12 5v14M5 12h14"/>""");
    public static readonly MarkupString Copy = Svg("""<rect x="9" y="9" width="12" height="12" rx="2"/><path d="M5 15V5a2 2 0 0 1 2-2h10"/>""");
    public static readonly MarkupString Chevron = Svg("""<path d="M9 6l6 6-6 6"/>""");
    public static readonly MarkupString Spinner = Svg("""<path d="M12 3a9 9 0 1 0 9 9"/>""", "spin");
    public static readonly MarkupString Lock = Svg("""<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>""");
    public static readonly MarkupString Chip = Svg("""<rect x="6" y="6" width="12" height="12" rx="2"/><rect x="9.5" y="9.5" width="5" height="5" rx="0.5"/><path d="M9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4"/>""");
    public static readonly MarkupString Hand = Svg("""<path d="M12 8V4a1.5 1.5 0 0 1 3 0v6"/><path d="M15 6.5a1.5 1.5 0 0 1 3 0V14a7 7 0 0 1-7 7h-.5a6 6 0 0 1-4.6-2.2L3.5 15.6a1.5 1.5 0 0 1 2.3-2l1.7 1.9V7a1.5 1.5 0 0 1 3 0v4"/><path d="M12 5.5V11"/>""");
    public static readonly MarkupString Wrench =Svg("""<path d="M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.5 2.5-2.4-.6-.6-2.4z"/>""");
}
