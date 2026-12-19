namespace PTCenter.Domain.Entities;

public enum InboxKind
{
    AssessmentArrived, TreatmentArrived, PlanReady, ReviewRequested, ReviewCompleted,
    ReviewCancelled, AppointmentBooked, AppointmentChanged, AppointmentCancelled, AppointmentNoShow,
    AbsenceAttention, CoverageConfirmed, ClaimsSubmitted, ClaimSubmitted, ChequeRecorded, InsurerSettlement,
    AssessmentClosureRequired
}

public sealed class InboxNotification
{
    public long Id { get; set; }
    public string RecipientId { get; set; } = "";
    public string Audience { get; set; } = "";
    public string SourceKey { get; set; } = "";
    public InboxKind Kind { get; set; }
    public int ResourceId { get; set; }
    public int ItemCount { get; set; }
    public decimal? Amount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }

    // The inbox row doubles as a durable delivery record for create and read changes.
    public DateTime? DeliverAfter { get; set; }
    public int DeliveryAttempts { get; set; }
    public int DeliveryVersion { get; set; }
}
