namespace PTCenter.Application.Contracts.Rooms;
 public enum StatusRoom
{
    Available,
    Occupied,
    Maintenance
}
public class RoomResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    public int Capacity { get; set; }
    public bool IsActive { get; set; }
    // Current physical occupancy, independent of availability for a requested date/time.
    public StatusRoom Status { get; set; }
    public bool? AvailableForRequestedTimes { get; set; }
    public string? DoctorId { get; set; }
    public string? DoctorName { get; set; }
    public int CurrentLoad { get; set; }
    public List<RoomOccupant> Occupants { get; set; } = [];
    public List<RoomVisitIssue> VisitIssues { get; set; } = [];
}
public record RoomOccupant(int AppointmentId, string PatientName, string? ClinicianName, string State);
public record RoomVisitIssue(int AppointmentId, string PatientName, string Status, DateTime? ActualCheckIn, DateTime? ActualCheckOut);
