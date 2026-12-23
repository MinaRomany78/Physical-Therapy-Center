namespace PTCenter.Demo;

public sealed class DemoManifest
{
    public string Version { get; set; } = DemoOptions.DatasetVersion;
    public int Seed { get; set; }
    public string Anchor { get; set; } = "";
    public string Database { get; set; } = "";
    public string Environment { get; set; } = "Development";
    public string Provider { get; set; } = "Microsoft.EntityFrameworkCore.Sqlite";
    public string Timezone { get; set; } = "Africa/Cairo";
    public bool Complete { get; set; }
    public List<string> CompletedPhases { get; set; } = [];
    public List<DemoAccount> Accounts { get; set; } = [];
    public List<PatientStory> Stories { get; set; } = [];
    public Dictionary<string, List<string>> Scenarios { get; set; } = [];
    public Dictionary<string, List<string>> Records { get; set; } = [];
    public Dictionary<string, int> BaselineCounts { get; set; } = [];
    public Dictionary<string, int> CreatedCounts { get; set; } = [];
    public List<DemoCheck> Verification { get; set; } = [];
    public string? BusinessFingerprint { get; set; }
    public void Link(string scenario, string table, object id)
    {
        if (!Scenarios.TryGetValue(scenario, out var ids)) Scenarios[scenario] = ids = [];
        var reference = table + ":" + id;
        if (!ids.Contains(reference)) ids.Add(reference);
    }
}
public sealed record DemoAccount(string UserName, string Id, string Role, string Name);
public sealed class PatientStory
{
    public int Ordinal { get; set; }
    public int PatientId { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Story { get; set; } = "";
    public string DoctorId { get; set; } = "";
    public string SeniorId { get; set; } = "";
    public int? AssessmentAppointmentId { get; set; }
    public int? AssessmentId { get; set; }
    public int? PlanId { get; set; }
    public List<int> PlanIds { get; set; } = [];
    public List<int> AppointmentIds { get; set; } = [];
    public List<int> InvoiceIds { get; set; } = [];
    public List<int> ReassessmentIds { get; set; } = [];
}
public sealed record DemoCheck(string Id, string Status, string Detail);
