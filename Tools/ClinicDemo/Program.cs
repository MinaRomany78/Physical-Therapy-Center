using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using PTCenter.Infrastructure.Persistence;

namespace PTCenter.Demo;

public static class DemoEntryPoint
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            using var options = DemoOptions.Parse(args);
            if (options.Command is not ("seed" or "verify" or "serve"))
            {
                Console.WriteLine("Run: dotnet run --project Tools/ClinicDemo -- seed|verify|serve --anchor yyyy-MM-dd --seed 20261222 --patients 120 [--port 7334]"); return 0;
            }
            var secrets = options.GuardAndPrepare();
            using var host = new DemoHost(options, secrets);
            using var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
            if (options.Command == "seed")
            {
                var seed = new DemoSeeder(host, options, secrets); await seed.Run();
                DemoVerifier.WriteEndpointInventory(host, Path.Combine(options.Repository, "DemoData", options.DatasetKey, "api-permissions.csv"));
                Console.WriteLine("Seed and verification completed. Manifest: " + options.ManifestPath);
                Console.WriteLine("Local demo credentials are in " + Path.Combine(options.DataRoot, "local-access.json") + " (ignored; never printed).");
                foreach (var (table, count) in seed.Manifest.CreatedCounts.Where(p => p.Value > 0)) Console.WriteLine($"{table}: +{count}");
                return 0;
            }
            if (options.Command == "verify")
            {
                var manifest = System.Text.Json.JsonSerializer.Deserialize<DemoManifest>(File.ReadAllText(options.ManifestPath), DemoOptions.JsonOptions)!;
                var checks = await DemoVerifier.Verify(host, options, manifest, secrets);
                DemoOptions.WriteJson(Path.Combine(options.DataRoot, "verification.json"), checks);
                foreach (var check in checks) Console.WriteLine($"{check.Id}: {check.Status}");
                return checks.Any(c => c.Status == "FAIL") ? 1 : 0;
            }
            var saved = System.Text.Json.JsonSerializer.Deserialize<DemoManifest>(File.ReadAllText(options.ManifestPath), DemoOptions.JsonOptions)!;
            if (!saved.Complete || saved.Verification.Count == 0 || saved.Verification.Any(c => c.Status == "FAIL"))
                throw new InvalidOperationException("Serve requires a completed, verified dataset. Re-run the original seed and inspect its manifest.");
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            builder.Services.AddCors(c => c.AddDefaultPolicy(p => p.WithOrigins("http://127.0.0.1:4312", "http://localhost:4312").AllowAnyHeader().AllowAnyMethod()));
            var app = builder.Build(); app.UseCors();
            app.MapGet("/demo/health", () => Results.Json(new { environment = "Development", provider = "SQLite", dataset = options.DatasetKey, anchor = options.Anchor, timezone = "Africa/Cairo", externalDelivery = false }));
            app.Map("/api/{**path}", async context =>
            {
                using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
                if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                {
                    request.Content = new StreamContent(context.Request.Body);
                    if (context.Request.ContentType is {} contentType) request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                }
                if (context.Request.Headers.Authorization.Count > 0) request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToArray());
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
                context.Response.StatusCode = (int)response.StatusCode;
                foreach (var header in response.Content.Headers) context.Response.Headers[header.Key] = header.Value.ToArray();
                if (response.Headers.TryGetValues("WWW-Authenticate", out var challenge)) context.Response.Headers.WWWAuthenticate = challenge.ToArray();
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            });
            Console.WriteLine($"Isolated demo API: http://127.0.0.1:{options.Port}/api; clinic date {options.Anchor:yyyy-MM-dd} at 13:00 Africa/Cairo.");
            await app.RunAsync($"http://127.0.0.1:{options.Port}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.ToString());
            return 1;
        }
    }
}
