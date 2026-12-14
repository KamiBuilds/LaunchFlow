using LaunchFlow.Services;

await UpdateCheckerTests.RunAsync();

var root = Path.Combine(Path.GetTempPath(), "launchflow-diag-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
VaultDatabase.Current.DataDirectory = root;
try
{
    File.WriteAllLines(CrashLog.LogPath,
    [
        "2026-10-27T07:00:00+00:00 [CloseSessions] Failure",
        "2026-10-27T07:00:01+00:00 [ProfileSeal] Event",
        "Private URL https://internal.example.test/?token=synthetic-secret",
        "2026-10-27T07:00:03+00:00 [Browser] synthetic-secret"
    ]);
    var output = Path.Combine(root, "report.txt");
    DiagnosticReportService.Export(output);
    var contents = File.ReadAllText(output);
    if (!contents.Contains("[CloseSessions] Failure", StringComparison.Ordinal) ||
        !contents.Contains("[ProfileSeal] Event", StringComparison.Ordinal) ||
        contents.Contains("synthetic-secret", StringComparison.Ordinal) ||
        contents.Contains("internal.example.test", StringComparison.Ordinal))
        throw new Exception("Diagnostic redaction regression.");
    Console.WriteLine("Redacted diagnostic report tests passed.");

    File.Delete(CrashLog.LogPath);
    string[] categories =
    [
        "UI", "Fatal", "CloseSessions", "SealProfiles", "ProfileSeal", "ProfileUnseal",
        "ProfileDelete", "UpdateCheck", "VaultReset", "VaultResetDelete", "General", "VaultResetPartial"
    ];
    const string publicSentinel = "PUBLIC_DIAGNOSTIC_REDACTION_TEST_SENTINEL";
    foreach (var category in categories)
    {
        CrashLog.Write(category, publicSentinel);
        CrashLog.Write(category, new IOException(publicSentinel));
    }
    CrashLog.Write("UnknownDiagnosticCategory", publicSentinel);
    var emitted = File.ReadAllLines(CrashLog.LogPath);
    DiagnosticReportService.Export(output);
    var exported = File.ReadAllLines(output);
    foreach (var category in categories)
    {
        foreach (var code in new[] { "Event", "Failure" })
        {
            var suffix = $" [{category}] {code}";
            var expected = category == "General" && code == "Event" ? 2 : 1;
            Check(emitted.Count(line => line.EndsWith(suffix, StringComparison.Ordinal)) == expected,
                $"actual logger emits fixed {category} {code}");
            Check(exported.Count(line => line.EndsWith(suffix, StringComparison.Ordinal)) == expected,
                $"export preserves fixed {category} {code}");
        }
    }
    Check(!emitted.Any(line => line.Contains(publicSentinel, StringComparison.Ordinal)) &&
          !exported.Any(line => line.Contains(publicSentinel, StringComparison.Ordinal)),
        "actual logger and export discard caller messages and exceptions");
    Check(!emitted.Any(line => line.Contains("UnknownDiagnosticCategory", StringComparison.Ordinal)) &&
          !exported.Any(line => line.Contains("UnknownDiagnosticCategory", StringComparison.Ordinal)),
        "unknown categories remain normalized to General");
    Console.WriteLine("Actual diagnostic logging-to-export tests passed.");
}
finally
{
    Directory.Delete(root, recursive: true);
}

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
}

namespace LaunchFlow.Services
{
    // Only the data-directory dependency is substituted; both diagnostic services are production code.
    public sealed class VaultDatabase
    {
        public static VaultDatabase Current { get; } = new();
        public string DataDirectory { get; set; } = "";
    }
}
