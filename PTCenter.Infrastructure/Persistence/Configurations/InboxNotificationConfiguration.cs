using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PTCenter.Domain.Entities;

namespace PTCenter.Infrastructure.Persistence.Configurations;

public sealed class InboxNotificationConfiguration : IEntityTypeConfiguration<InboxNotification>
{
    public void Configure(EntityTypeBuilder<InboxNotification> builder)
    {
        builder.Property(n => n.RecipientId).HasMaxLength(450).IsRequired();
        builder.Property(n => n.Audience).HasMaxLength(24).IsRequired();
        builder.Property(n => n.SourceKey).HasMaxLength(96).IsRequired();
        builder.Property(n => n.Kind).HasConversion<string>().HasMaxLength(32);
        builder.Property(n => n.Amount).HasPrecision(18, 2);
        builder.HasIndex(n => new { n.SourceKey, n.RecipientId }).IsUnique();
        builder.HasIndex(n => new { n.RecipientId, n.Id }).IsDescending(false, true);
        builder.HasIndex(n => new { n.RecipientId, n.ReadAt, n.Id });
        builder.HasIndex(n => new { n.DeliverAfter, n.Id }).HasFilter("[DeliverAfter] IS NOT NULL");
    }
}
