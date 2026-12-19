using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PTCenter.Domain.Entities;

namespace PTCenter.Infrastructure.Persistence.Configurations;

public class ReceptionDayReviewConfiguration : IEntityTypeConfiguration<ReceptionDayReview>
{
    public void Configure(EntityTypeBuilder<ReceptionDayReview> builder)
    {
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => r.ClinicDate).IsUnique();
        builder.Property(r => r.ReviewedBy).HasMaxLength(450);
        builder.HasQueryFilter(r => !r.IsDeleted);
    }
}
