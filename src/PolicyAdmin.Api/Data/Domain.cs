namespace PolicyAdmin.Api.Data;

public enum Product { Home, Motor, CommercialProperty, Travel }
public enum PolicyStatus { Active, Lapsed, Cancelled }
public enum ClaimStatus { Open, Settled, Declined }

public class Policyholder
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Postcode { get; set; }
    public List<Policy> Policies { get; set; } = [];
}

public class Policy
{
    public required string PolicyNumber { get; set; }
    public int PolicyholderId { get; set; }
    public Policyholder Policyholder { get; set; } = null!;
    public Product Product { get; set; }
    public PolicyStatus Status { get; set; }
    public DateOnly InceptionDate { get; set; }
    public DateOnly ExpiryDate { get; set; }
    public decimal SumInsured { get; set; }
    public decimal AnnualPremium { get; set; }
    public decimal Excess { get; set; }
    public string Currency { get; set; } = "GBP";
    public DateOnly? CancellationDate { get; set; }
    public string? CancellationReason { get; set; }
    public List<Claim> Claims { get; set; } = [];
}

public class Claim
{
    public required string ClaimNumber { get; set; }
    public required string PolicyNumber { get; set; }
    public Policy Policy { get; set; } = null!;
    public DateOnly LossDate { get; set; }
    public DateOnly ReportedDate { get; set; }
    public required string Description { get; set; }
    public decimal EstimatedAmount { get; set; }
    public ClaimStatus Status { get; set; }
}
