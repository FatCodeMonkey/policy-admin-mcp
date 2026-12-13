using System.ComponentModel;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PolicyAdmin.Api.Data;

// Policy Admin API: a plain REST API with no MCP code in it. The MCP server (a separate
// project) calls it over HTTP, the same way APIM would in the hosted version.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PolicyDb>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("PolicyDb")));
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(); // served at /openapi/v1.json, which is what you'd import into APIM

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    PolicyDb.EnsureSeeded(scope.ServiceProvider.GetRequiredService<PolicyDb>());

app.MapOpenApi();
app.MapGet("/", () => Results.Redirect("/openapi/v1.json")).ExcludeFromDescription();

// ---------------------------------------------------------------- READ operations

var read = app.MapGroup("/policies").WithTags("Read");

read.MapGet("/", async (
        PolicyDb db,
        [Description("Part of the policyholder's name, case-insensitive, e.g. \"hart\" or \"bakery\".")] string? holderName,
        [Description("Filter by policy status.")] PolicyStatus? status,
        [Description("Filter by product line.")] Product? product) =>
    {
        var q = db.Policies.Include(p => p.Policyholder).AsQueryable();
        if (!string.IsNullOrWhiteSpace(holderName))
            q = q.Where(p => EF.Functions.Like(p.Policyholder.Name, $"%{holderName}%"));
        if (status is not null) q = q.Where(p => p.Status == status);
        if (product is not null) q = q.Where(p => p.Product == product);

        var list = await q.OrderBy(p => p.PolicyNumber).ToListAsync();
        return list.Select(p => new PolicySummary(p.PolicyNumber, p.Policyholder.Name, p.Product,
                                                  p.Status, p.InceptionDate, p.ExpiryDate));
    })
    .WithName("SearchPolicies")
    .WithSummary("Search policies by policyholder name, status or product")
    .WithDescription("Returns a short summary of each matching policy. Use this to find a policy " +
                     "number when you only know the customer's name. All filters are optional; " +
                     "with no filters every policy is returned.");

read.MapGet("/{policyNumber}", async (
        PolicyDb db,
        [Description("Policy number, e.g. HOM-100234. Format is PRODUCT-6DIGITS.")] string policyNumber) =>
    {
        var p = await db.Policies.Include(x => x.Policyholder).Include(x => x.Claims)
                                 .FirstOrDefaultAsync(x => x.PolicyNumber == policyNumber);
        return p is null
            ? Results.Problem($"No policy with number '{policyNumber}'.", statusCode: 404)
            : Results.Ok(PolicyDetail.From(p));
    })
    .WithName("GetPolicy")
    .WithSummary("Get full details of one policy, including its claims")
    .WithDescription("Returns cover details (sum insured, premium, excess, dates, status), the " +
                     "policyholder, and every claim on the policy. Money values are in the policy currency.")
    .Produces<PolicyDetail>()
    .ProducesProblem(404);

// ---------------------------------------------------------------- WRITE operations

var write = app.MapGroup("/policies/{policyNumber}").WithTags("Write");

write.MapPost("/claims", async (PolicyDb db,
        [Description("Policy number to claim against, e.g. HOM-100234.")] string policyNumber, FileClaimRequest req) =>
    {
        var p = await db.Policies.FindAsync(policyNumber);
        if (p is null) return Results.Problem($"No policy with number '{policyNumber}'.", statusCode: 404);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var errors = new Dictionary<string, string[]>();
        if (p.Status != PolicyStatus.Active)
            return Results.Problem($"Policy {policyNumber} is {p.Status}; claims can only be filed on Active policies.", statusCode: 409);
        if (req.LossDate > today)
            errors["lossDate"] = ["Loss date cannot be in the future."];
        if (req.LossDate < p.InceptionDate || req.LossDate > p.ExpiryDate)
            errors["lossDate"] = [$"Loss date must fall within the policy period {p.InceptionDate:yyyy-MM-dd} to {p.ExpiryDate:yyyy-MM-dd}."];
        if (req.EstimatedAmount <= 0)
            errors["estimatedAmount"] = ["Estimated amount must be greater than zero."];
        if (string.IsNullOrWhiteSpace(req.Description) || req.Description.Length < 10)
            errors["description"] = ["Describe what happened in at least 10 characters."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var next = await db.Claims.CountAsync() + 900_200;
        var claim = new Claim
        {
            ClaimNumber = $"CLM-{next}", PolicyNumber = policyNumber, LossDate = req.LossDate,
            ReportedDate = today, Description = req.Description.Trim(),
            EstimatedAmount = req.EstimatedAmount, Status = ClaimStatus.Open,
        };
        db.Claims.Add(claim);
        await db.SaveChangesAsync();
        return Results.Created($"/policies/{policyNumber}", ClaimDto.From(claim));
    })
    .WithName("FileClaim")
    .WithSummary("File a new claim (first notification of loss) against a policy")
    .WithDescription("Creates an Open claim. The policy must be Active and the loss date must fall " +
                     "within the policy period and not be in the future. Returns the new claim number.")
    .Produces<ClaimDto>(201)
    .ProducesValidationProblem()
    .ProducesProblem(404)
    .ProducesProblem(409);

write.MapPost("/cancel", async (PolicyDb db,
        [Description("Policy number to cancel, e.g. MOT-200871.")] string policyNumber, CancelPolicyRequest req) =>
    {
        var p = await db.Policies.FindAsync(policyNumber);
        if (p is null) return Results.Problem($"No policy with number '{policyNumber}'.", statusCode: 404);
        if (p.Status != PolicyStatus.Active)
            return Results.Problem($"Policy {policyNumber} is already {p.Status}.", statusCode: 409);
        if (req.EffectiveDate < DateOnly.FromDateTime(DateTime.UtcNow) || req.EffectiveDate > p.ExpiryDate)
            return Results.ValidationProblem(new Dictionary<string, string[]>
                { ["effectiveDate"] = [$"Effective date must be between today and the expiry date {p.ExpiryDate:yyyy-MM-dd}."] });
        if (string.IsNullOrWhiteSpace(req.Reason))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["A reason is required."] });

        p.Status = PolicyStatus.Cancelled;
        p.CancellationDate = req.EffectiveDate;
        p.CancellationReason = req.Reason.Trim();
        await db.SaveChangesAsync();

        // Simple pro-rata refund of unused premium, for demo purposes only.
        var totalDays = p.ExpiryDate.DayNumber - p.InceptionDate.DayNumber + 1;
        var unusedDays = p.ExpiryDate.DayNumber - req.EffectiveDate.DayNumber;
        var refund = Math.Round(p.AnnualPremium * unusedDays / totalDays, 2);
        return Results.Ok(new CancelPolicyResult(p.PolicyNumber, p.Status, req.EffectiveDate, refund, p.Currency));
    })
    .WithName("CancelPolicy")
    .WithSummary("Cancel an active policy from a given date")
    .WithDescription("Irreversible. Sets the policy to Cancelled from the effective date and returns the " +
                     "pro-rata premium refund. Effective date must be today or later and on or before expiry.")
    .Produces<CancelPolicyResult>()
    .ProducesValidationProblem()
    .ProducesProblem(404)
    .ProducesProblem(409);

app.Run();

// ---------------------------------------------------------------- contracts

public record PolicySummary(string PolicyNumber, string PolicyholderName, Product Product,
                            PolicyStatus Status, DateOnly InceptionDate, DateOnly ExpiryDate);

public record ClaimDto(string ClaimNumber, DateOnly LossDate, DateOnly ReportedDate,
                       string Description, decimal EstimatedAmount, ClaimStatus Status)
{
    public static ClaimDto From(Claim c) =>
        new(c.ClaimNumber, c.LossDate, c.ReportedDate, c.Description, c.EstimatedAmount, c.Status);
}

public record PolicyDetail(string PolicyNumber, string PolicyholderName, string Postcode, Product Product,
                           PolicyStatus Status, DateOnly InceptionDate, DateOnly ExpiryDate,
                           decimal SumInsured, decimal AnnualPremium, decimal Excess, string Currency,
                           DateOnly? CancellationDate, string? CancellationReason, List<ClaimDto> Claims)
{
    public static PolicyDetail From(Policy p) =>
        new(p.PolicyNumber, p.Policyholder.Name, p.Policyholder.Postcode, p.Product, p.Status,
            p.InceptionDate, p.ExpiryDate, p.SumInsured, p.AnnualPremium, p.Excess, p.Currency,
            p.CancellationDate, p.CancellationReason,
            p.Claims.OrderBy(c => c.LossDate).Select(ClaimDto.From).ToList());
}

public record FileClaimRequest(
    [property: Description("Date the loss happened, YYYY-MM-DD.")] DateOnly LossDate,
    [property: Description("What happened, in plain English.")] string Description,
    [property: Description("Policyholder's estimate of the loss, in the policy currency.")] decimal EstimatedAmount);

public record CancelPolicyRequest(
    [property: Description("Date cancellation takes effect, YYYY-MM-DD. Today or later.")] DateOnly EffectiveDate,
    [property: Description("Why the policy is being cancelled.")] string Reason);

public record CancelPolicyResult(string PolicyNumber, PolicyStatus Status, DateOnly EffectiveDate,
                                 decimal RefundAmount, string Currency);
