using System.ComponentModel;
using System.Net.Http.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace PolicyAdmin.Mcp;

/// <summary>
/// Each method is one MCP tool, mapped 1:1 to an API operation (same names as the OpenAPI
/// operationIds). This is the translation APIM's "Expose an API as an MCP server" does for you.
/// The Description text is what the model reads to decide when and how to call each tool.
/// </summary>
[McpServerToolType]
public sealed class PolicyTools(IHttpClientFactory httpFactory)
{
    private HttpClient Api => httpFactory.CreateClient("PolicyApi");

    // ------------------------------------------------------------ read tools

    [McpServerTool(Name = "SearchPolicies", ReadOnly = true, Idempotent = true)]
    [Description("Search insurance policies by policyholder name, status or product. Returns a short " +
                 "summary per policy. Use this to find a policy number when you only know the customer's " +
                 "name, then call GetPolicy for full details. All filters are optional.")]
    public Task<string> SearchPolicies(
        [Description("Part of the policyholder's name, case-insensitive, e.g. \"hart\" or \"bakery\".")] string? holderName = null,
        [Description("One of: Active, Lapsed, Cancelled.")] string? status = null,
        [Description("One of: Home, Motor, CommercialProperty, Travel.")] string? product = null,
        CancellationToken ct = default)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(holderName)) qs.Add($"holderName={Uri.EscapeDataString(holderName)}");
        if (!string.IsNullOrWhiteSpace(status)) qs.Add($"status={Uri.EscapeDataString(status)}");
        if (!string.IsNullOrWhiteSpace(product)) qs.Add($"product={Uri.EscapeDataString(product)}");
        return Send(new HttpRequestMessage(HttpMethod.Get, "/policies?" + string.Join('&', qs)), ct);
    }

    [McpServerTool(Name = "GetPolicy", ReadOnly = true, Idempotent = true)]
    [Description("Get full details of one policy: cover (sum insured, premium, excess, currency), dates, " +
                 "status, policyholder, and every claim on it.")]
    public Task<string> GetPolicy(
        [Description("Policy number, e.g. HOM-100234 (format PRODUCT-6DIGITS). Not the customer's name.")] string policyNumber,
        CancellationToken ct = default)
        => Send(new HttpRequestMessage(HttpMethod.Get, $"/policies/{Uri.EscapeDataString(policyNumber)}"), ct);

    // ------------------------------------------------------------ write tools

    [McpServerTool(Name = "FileClaim", ReadOnly = false, Destructive = false, Idempotent = false)]
    [Description("File a new claim (first notification of loss) on an Active policy. The loss date must be " +
                 "within the policy period and not in the future. Each call creates a new claim, so confirm " +
                 "the details with the user first and don't retry a call that succeeded.")]
    public Task<string> FileClaim(
        [Description("Policy number, e.g. HOM-100234.")] string policyNumber,
        [Description("Date the loss happened, YYYY-MM-DD.")] string lossDate,
        [Description("What happened, in plain English (at least 10 characters).")] string description,
        [Description("Estimated cost of the loss in the policy currency, e.g. 1250.00.")] decimal estimatedAmount,
        CancellationToken ct = default)
        => Send(new HttpRequestMessage(HttpMethod.Post, $"/policies/{Uri.EscapeDataString(policyNumber)}/claims")
        {
            Content = JsonContent.Create(new { lossDate, description, estimatedAmount }),
        }, ct);

    [McpServerTool(Name = "CancelPolicy", ReadOnly = false, Destructive = true, Idempotent = false)]
    [Description("IRREVERSIBLE. Cancel an Active policy from an effective date and return the pro-rata " +
                 "premium refund. Only call this after the user has explicitly confirmed the policy number, " +
                 "effective date and reason.")]
    public Task<string> CancelPolicy(
        [Description("Policy number, e.g. MOT-200871.")] string policyNumber,
        [Description("Date cancellation takes effect, YYYY-MM-DD. Today or later, on or before expiry.")] string effectiveDate,
        [Description("Why the policy is being cancelled, e.g. \"Vehicle sold\".")] string reason,
        CancellationToken ct = default)
        => Send(new HttpRequestMessage(HttpMethod.Post, $"/policies/{Uri.EscapeDataString(policyNumber)}/cancel")
        {
            Content = JsonContent.Create(new { effectiveDate, reason }),
        }, ct);

    // ------------------------------------------------------------ plumbing

    /// <summary>
    /// Passes the API's JSON straight back to the model. On an HTTP error, raises an MCP tool error
    /// carrying the API's problem-details body, so the model can read why (e.g. "policy is Lapsed")
    /// and correct itself or tell the user.
    /// </summary>
    private async Task<string> Send(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await Api.SendAsync(request, ct); }
        catch (HttpRequestException ex)
        {
            throw new McpException($"Policy API is unreachable ({ex.Message}). Tell the user the system is unavailable.");
        }
        using var _ = response;
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new McpException($"Policy API returned {(int)response.StatusCode} {response.ReasonPhrase}: {body}");
        return body;
    }
}
