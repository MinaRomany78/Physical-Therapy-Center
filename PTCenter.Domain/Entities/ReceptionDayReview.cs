namespace PTCenter.Domain.Entities;

public class ReceptionDayReview : BaseEntity
{
    public int Id { get; set; }
    public DateOnly ClinicDate { get; set; }
    public DateTime ReviewedAt { get; set; }
    public string ReviewedBy { get; set; } = null!;
}
