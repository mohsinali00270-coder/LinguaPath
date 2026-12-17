using LinguaPath.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LinguaPath.Infrastructure.Persistence.Configurations;

internal sealed class ContentNarrationConfiguration : IEntityTypeConfiguration<ContentNarration>
{
    public void Configure(EntityTypeBuilder<ContentNarration> b)
    {
        b.ToTable("ContentNarrations");
        b.HasIndex(n => new { n.Target, n.EntityId }).IsUnique();
        b.Property(n => n.Target).HasConversion<string>().HasMaxLength(20);
        b.Property(n => n.Hash).HasMaxLength(40);
        b.Property(n => n.PresenterJson).HasMaxLength(2000);
        b.Property(n => n.VideoUrl).HasMaxLength(500);
        b.Property(n => n.VideoPosterUrl).HasMaxLength(500);
    }
}
