using LinguaPath.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LinguaPath.Infrastructure.Persistence.Configurations;

internal sealed class SubscriptionPlanConfiguration : IEntityTypeConfiguration<SubscriptionPlan>
{
    public void Configure(EntityTypeBuilder<SubscriptionPlan> b)
    {
        b.ToTable("SubscriptionPlans");
        b.HasIndex(p => p.Code).IsUnique();
        b.Property(p => p.Code).HasMaxLength(40);
        b.Property(p => p.Name).HasMaxLength(100);
        b.Property(p => p.Description).HasMaxLength(1000);
        b.Property(p => p.Currency).HasMaxLength(3);
        b.Property(p => p.Features).HasMaxLength(1000);
        b.Property(p => p.MonthlyProductId).HasMaxLength(150);
        b.Property(p => p.YearlyProductId).HasMaxLength(150);
        b.Property(p => p.MonthlyPrice).HasPrecision(10, 2);
        b.Property(p => p.YearlyPrice).HasPrecision(10, 2);
        b.Ignore(p => p.FeatureList);
    }
}

internal sealed class UserSubscriptionConfiguration : IEntityTypeConfiguration<UserSubscription>
{
    public void Configure(EntityTypeBuilder<UserSubscription> b)
    {
        b.ToTable("UserSubscriptions");
        b.HasIndex(s => s.UserId);
        b.HasIndex(s => new { s.Provider, s.PurchaseToken });
        b.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(s => s.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(s => s.Period).HasConversion<string>().HasMaxLength(10);
        b.Property(s => s.ProductId).HasMaxLength(150);
        b.Property(s => s.PurchaseToken).HasMaxLength(1000);
        b.Property(s => s.OrderId).HasMaxLength(200);
        b.Property(s => s.Notes).HasMaxLength(1000);
        b.HasOne(s => s.Plan).WithMany().HasForeignKey(s => s.PlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class BillingEventConfiguration : IEntityTypeConfiguration<BillingEvent>
{
    public void Configure(EntityTypeBuilder<BillingEvent> b)
    {
        b.ToTable("BillingEvents");
        b.HasIndex(e => new { e.UserId, e.CreatedAt });
        b.Property(e => e.Kind).HasMaxLength(40);
        b.Property(e => e.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.PlanCode).HasMaxLength(40);
        b.Property(e => e.Amount).HasPrecision(10, 2);
        b.Property(e => e.Currency).HasMaxLength(3);
        b.Property(e => e.Reference).HasMaxLength(200);
        b.Property(e => e.Notes).HasMaxLength(1000);
        b.Property(e => e.ActorEmail).HasMaxLength(256);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TutorProfileConfiguration : IEntityTypeConfiguration<TutorProfile>
{
    public void Configure(EntityTypeBuilder<TutorProfile> b)
    {
        b.ToTable("TutorProfiles");
        b.HasKey(t => t.UserId);
        b.Property(t => t.Name).HasMaxLength(30);
        b.Property(t => t.Gender).HasConversion<string>().HasMaxLength(10);
        b.Property(t => t.Personality).HasConversion<string>().HasMaxLength(20);
        b.Property(t => t.Correction).HasConversion<string>().HasMaxLength(20);
        foreach (var p in new[] { "SkinTone", "FaceShape", "EyeColor", "HairStyle", "HairColor", "Outfit", "OutfitColor", "Accessory", "Background" })
            b.Property<string>(p).HasMaxLength(30);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
