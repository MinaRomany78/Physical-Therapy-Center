using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using PTCenter.Infrastructure.Services;

namespace PTCenter.Demo;

public sealed record DemoOptions(string Command, string Repository, DateOnly Anchor, int Seed, int Patients, int Port) : IDisposable
{
    private FileStream? operationLease;
    public void Dispose() => operationLease?.Dispose();
    public const string DatasetVersion = "egyptian-clinic-v3";
    public string DatasetKey => $"{DatasetVersion}-{Seed}-{Anchor:yyyyMMdd}";
    public string DataRoot => Path.Combine(Repository, ".demo", DatasetKey);
    public string DatabasePath => Path.Combine(DataRoot, "clinic-demo.db");
    public string ManifestPath => Path.Combine(DataRoot, "manifest.json");
    public DateTimeOffset Now => Local(Anchor, 13);
    public static DateTimeOffset Local(DateOnly day, int hour, int minute = 0)
    {
        var wall = day.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        if (ClinicCalendar.Zone.IsInvalidTime(wall)) throw new InvalidOperationException("Choose a valid Cairo wall time.");
        return new(wall, ClinicCalendar.Zone.GetUtcOffset(wall));
    }
    public static DemoOptions Parse(string[] args)
    {
        var command = args.FirstOrDefault() ?? "help";
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !args[i].StartsWith("--")) throw new ArgumentException("Options require --name value.");
            if (!new[] {"--anchor", "--seed", "--patients", "--port"}.Contains(args[i])) throw new ArgumentException("Unknown option: " + args[i]);
            values.Add(args[i], args[i + 1]);
        }
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "PTCenter.Api"))) dir = dir.Parent;
        if (dir == null) throw new ArgumentException("Run from the Physical-Therapy-Center repository.");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ClinicCalendar.Zone).DateTime);
        var options = new DemoOptions(command, dir.FullName,
            values.TryGetValue("--anchor", out var a) ? DateOnly.ParseExact(a, "yyyy-MM-dd", CultureInfo.InvariantCulture) : today,
            values.TryGetValue("--seed", out var s) ? int.Parse(s, CultureInfo.InvariantCulture) : 20261222,
            values.TryGetValue("--patients", out var n) ? int.Parse(n, CultureInfo.InvariantCulture) : 120,
            values.TryGetValue("--port", out var p) ? int.Parse(p, CultureInfo.InvariantCulture) : 7334);
        if (options.Patients is < 100 or > 150 || options.Port is < 1024 or > 65535 || options.Seed < 0)
            throw new ArgumentException("Use 100–150 patients, a nonnegative seed and a local port between 1024 and 65535.");
        return options;
    }
    public DemoSecrets GuardAndPrepare()
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Development";
        if (environment is not ("Development" or "Testing")) throw new InvalidOperationException("The demo refuses non-development/test environments.");
        var root = Path.GetFullPath(DataRoot);
        var allowed = Path.GetFullPath(Path.Combine(Repository, ".demo")) + Path.DirectorySeparatorChar;
        if (!root.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Local demo path required.");
        var marker = Path.Combine(root, "target.json");
        if (File.Exists(DatabasePath) && !File.Exists(marker)) throw new InvalidOperationException("Refusing an existing database without this demo's marker.");
        if (Command != "seed" && !File.Exists(marker)) throw new InvalidOperationException("Run seed before verify or serve.");
        Directory.CreateDirectory(root);
        // One seed/verify/server owns the mutable clinic clock and manifest at a time.
        operationLease = new FileStream(Path.Combine(root, "operation.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        if (File.Exists(marker))
        {
            var expected = JsonSerializer.Deserialize<TargetMarker>(File.ReadAllText(marker), JsonOptions)!;
            if (expected != new TargetMarker(DatasetKey, Patients, Path.GetFullPath(DatabasePath), "SQLite", "Development"))
                throw new InvalidOperationException("Demo target/options differ from the existing marker. No records were changed.");
        }
        else WriteJson(marker, new TargetMarker(DatasetKey, Patients, Path.GetFullPath(DatabasePath), "SQLite", "Development"));
        var secretsPath = Path.Combine(root, "local-access.json");
        if (!File.Exists(secretsPath))
        {
            var password = Environment.GetEnvironmentVariable("PTCENTER_DEMO_PASSWORD") ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)) + "Aa1!";
            WriteJson(secretsPath, new DemoSecrets(password, Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))));
        }
        return JsonSerializer.Deserialize<DemoSecrets>(File.ReadAllText(secretsPath), JsonOptions)!;
    }
    public static void WriteJson<T>(string path, T data)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data, JsonOptions));
        File.Move(temporary, path, true);
    }
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private sealed record TargetMarker(string Dataset, int Patients, string Database, string Provider, string Environment);
}
public sealed record DemoSecrets(string Password, string JwtKey);
