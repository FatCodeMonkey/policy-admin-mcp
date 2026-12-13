using Microsoft.EntityFrameworkCore;

namespace PolicyAdmin.Api.Data;

public class PolicyDb(DbContextOptions<PolicyDb> options) : DbContext(options)
{
    public DbSet<Policyholder> Policyholders => Set<Policyholder>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<Claim> Claims => Set<Claim>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Policy>().HasKey(p => p.PolicyNumber);
        b.Entity<Policy>().Property(p => p.Product).HasConversion<string>();
        b.Entity<Policy>().Property(p => p.Status).HasConversion<string>();
        b.Entity<Claim>().HasKey(c => c.ClaimNumber);
        b.Entity<Claim>().Property(c => c.Status).HasConversion<string>();
        b.Entity<Claim>().HasOne(c => c.Policy).WithMany(p => p.Claims).HasForeignKey(c => c.PolicyNumber);
    }

    /// <summary>Creates the SQLite file and fills it with fictional sample data on first run.</summary>
    public static void EnsureSeeded(PolicyDb db)
    {
        db.Database.EnsureCreated();
        if (db.Policyholders.Any()) return;

        var holders = new[]
        {
            new Policyholder { Id = 1, Name = "Amelia Hart", Postcode = "BS1 4DJ" },
            new Policyholder { Id = 2, Name = "Rahul Mehta", Postcode = "M1 2AB" },
            new Policyholder { Id = 3, Name = "Northgate Bakery Ltd", Postcode = "LS2 7EY" },
            new Policyholder { Id = 4, Name = "Siobhan O'Neill", Postcode = "BT1 5GS" },
        };
        db.Policyholders.AddRange(holders);

        Policy P(string no, int holder, Product product, PolicyStatus status, string inception,
                 decimal sum, decimal premium, decimal excess)
        {
            var start = DateOnly.Parse(inception);
            return new Policy
            {
                PolicyNumber = no, PolicyholderId = holder, Product = product, Status = status,
                InceptionDate = start, ExpiryDate = start.AddYears(1).AddDays(-1),
                SumInsured = sum, AnnualPremium = premium, Excess = excess,
            };
        }

        db.Policies.AddRange(
            P("HOM-100234", 1, Product.Home, PolicyStatus.Active, "2026-03-01", 350_000m, 412.50m, 250m),
            P("MOT-200871", 1, Product.Motor, PolicyStatus.Active, "2026-06-15", 18_000m, 689.00m, 400m),
            P("HOM-100512", 2, Product.Home, PolicyStatus.Lapsed, "2025-01-10", 275_000m, 365.00m, 250m),
            P("TRV-400019", 2, Product.Travel, PolicyStatus.Active, "2026-09-01", 10_000m, 89.99m, 100m),
            P("COM-300045", 3, Product.CommercialProperty, PolicyStatus.Active, "2026-04-01", 1_200_000m, 4_850.00m, 2_500m),
            P("MOT-200990", 4, Product.Motor, PolicyStatus.Active, "2026-02-20", 24_500m, 742.00m, 500m));

        db.Claims.AddRange(
            new Claim { ClaimNumber = "CLM-900101", PolicyNumber = "HOM-100234", LossDate = new(2026, 7, 2),
                        ReportedDate = new(2026, 7, 3), Description = "Escape of water from failed bathroom pipe",
                        EstimatedAmount = 6_200m, Status = ClaimStatus.Settled },
            new Claim { ClaimNumber = "CLM-900145", PolicyNumber = "COM-300045", LossDate = new(2026, 10, 18),
                        ReportedDate = new(2026, 10, 19), Description = "Oven fire damaged kitchen extraction system",
                        EstimatedAmount = 38_000m, Status = ClaimStatus.Open });

        db.SaveChanges();
    }
}
