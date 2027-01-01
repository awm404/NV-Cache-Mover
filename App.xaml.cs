using System.Runtime.InteropServices;
using System.Windows;
using NvidiaCacheMover.Models;
using NvidiaCacheMover.Services;

namespace NvidiaCacheMover;

public partial class App : Application
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length > 0)
        {
            bool attached = !Console.IsOutputRedirected && AttachConsole(-1);
            int exitCode = await RunCliAsync(e.Args);
            if (attached) FreeConsole();
            Shutdown(exitCode);
            return;
        }

        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }

    private static async Task<int> RunCliAsync(string[] args)
    {
        try
        {
            var svc = new CacheMigrationService();
            var items = svc.CreateDefaultItems();
            string targetRoot = GetOptionValue(args, "--target") ?? svc.DetectInitialTargetRoot(items);

            if (string.Equals(args[0], "--status", StringComparison.OrdinalIgnoreCase))
            {
                await svc.RefreshAllAsync(items, targetRoot);
                Console.WriteLine();
                Console.WriteLine($"Target Root: {targetRoot}");
                string? glEnv = JunctionHelper.GetUserEnvironmentVariable(CacheMigrationService.OpenGlCacheEnvVar);
                Console.WriteLine($"{CacheMigrationService.OpenGlCacheEnvVar}: {glEnv ?? "<unset>"}");
                Console.WriteLine();

                foreach (var item in items)
                {
                    Console.WriteLine($"  [{item.BadgeLabel,-11}] {item.DisplayName} ({item.SizeText})");
                    Console.WriteLine($"                {item.StatusText}");
                    if (!string.IsNullOrWhiteSpace(item.VerificationSummary))
                        Console.WriteLine($"                Note: {item.VerificationSummary}");
                }
                return 0;
            }

            if (string.Equals(args[0], "--verify", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine();
                Console.WriteLine($"Verifying cache modules against target root: {targetRoot}");
                Console.WriteLine();

                var results = await svc.VerifyAllAsync(items, targetRoot);
                int healthyCount = 0;
                int errorCount = 0;

                foreach (var r in results)
                {
                    if (r.IsHealthy) healthyCount++;
                    if (r.Errors.Count > 0) errorCount++;

                    string tag = r.IsHealthy ? "OK  " : (r.Errors.Count > 0 ? "FAIL" : "WARN");
                    Console.WriteLine($"  [{tag}] {r.DisplayName} (State: {r.State})");
                    Console.WriteLine($"         Junction: {(r.JunctionExists ? "Yes" : "No")} | TargetMatch: {(r.TargetMatchesDesired ? "Yes" : "No")} | I/O Probe: {(r.IoRedirectVerified ? "Pass" : "N/A")} | Env: {(r.EnvVarVerified ? "OK" : "Mismatch")} | Low-IL: {(r.IntegrityLevelVerified ? "OK" : "Missing")}");
                    foreach (string err in r.Errors)
                        Console.WriteLine($"         ERROR: {err}");
                    foreach (string warn in r.Warnings)
                        Console.WriteLine($"         WARN : {warn}");
                }

                Console.WriteLine();
                Console.WriteLine($"Verified: {healthyCount}/{results.Count} healthy at target, {errorCount} error(s).");
                return errorCount == 0 ? 0 : 1;
            }

            if (string.Equals(args[0], "--move", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
            {
                string dest = args[1];
                bool dryRun = HasFlag(args, "--dry-run");
                var selected = FilterByOnly(items, GetOptionValue(args, "--only"));

                Console.WriteLine();
                if (dryRun)
                {
                    Console.WriteLine($"[DRY RUN] Planning migration to: {dest}");
                    var plan = svc.PlanMigration(selected, dest);
                    foreach (var p in plan)
                    {
                        Console.WriteLine($"  [{p.PlannedAction,-18}] {p.DisplayName}");
                        Console.WriteLine($"                       {p.Summary}");
                        if (p.HasTargetOverlap)
                            Console.WriteLine("                       Note: Existing files at target will be safely merged.");
                    }
                    return 0;
                }

                var result = await svc.MoveAndLinkSelectedAsync(selected, dest, Console.WriteLine, new Progress<double>());
                Console.WriteLine();
                foreach (var o in result.Outcomes)
                {
                    Console.WriteLine($"  [{o.Action,-18}] {o.DisplayName}" + (o.ErrorMessage != null ? $" -> {o.ErrorMessage}" : ""));
                }
                return result.AllSucceeded ? 0 : 2;
            }

            if (string.Equals(args[0], "--restore", StringComparison.OrdinalIgnoreCase))
            {
                var selected = FilterByOnly(items, GetOptionValue(args, "--only"));
                Console.WriteLine();
                var result = await svc.RestoreSelectedToDefaultAsync(selected, targetRoot, Console.WriteLine, new Progress<double>());
                return result.AllSucceeded ? 0 : 2;
            }

            if (string.Equals(args[0], "--clean-ota", StringComparison.OrdinalIgnoreCase))
            {
                await svc.RefreshAllAsync(items, targetRoot);
                var ota = items.First(i => i.Id == "ota_artifacts");
                await svc.CleanOtaArtifactsAsync(ota, targetRoot, Console.WriteLine);
                return 0;
            }

            PrintUsage();
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 2;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage:");
        Console.WriteLine("  NvidiaCacheMover.exe --status [--target <FolderPath>]");
        Console.WriteLine("  NvidiaCacheMover.exe --verify [--target <FolderPath>]");
        Console.WriteLine("  NvidiaCacheMover.exe --move <FolderPath> [--dry-run] [--only <id1,id2>]");
        Console.WriteLine("  NvidiaCacheMover.exe --restore [--only <id1,id2>]");
        Console.WriteLine("  NvidiaCacheMover.exe --clean-ota");
        Console.WriteLine("Module IDs: local_nvidia, d3dscache, locallow_nvidia, computecache, ota_artifacts");
    }

    private static bool HasFlag(string[] args, string flag)
        => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetOptionValue(string[] args, string optionName)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static List<CacheItemModel> FilterByOnly(List<CacheItemModel> items, string? onlyCsv)
    {
        if (string.IsNullOrWhiteSpace(onlyCsv))
            return items;

        var wanted = new HashSet<string>(
            onlyCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

        var filtered = items.Where(i => wanted.Contains(i.Id)).ToList();
        if (filtered.Count == 0)
            throw new InvalidOperationException($"No matching module IDs found in '--only {onlyCsv}'.");

        return filtered;
    }
}
