using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Commands;
using SoulPilates.Migration.Maintenance;
using SoulPilates.Migration.Reporting;
using SoulPilates.Migration.Tracking;
using SoulPilates.Modules.Accounting;
using SoulPilates.Modules.Administration;
using SoulPilates.Modules.Billing;
using SoulPilates.Modules.Catalog;
using SoulPilates.Modules.Clients;
using SoulPilates.Modules.Identity;
using SoulPilates.Modules.Memberships;
using SoulPilates.Modules.Payments;
using SoulPilates.Modules.Payroll;
using SoulPilates.Modules.Scheduling;
using SoulPilates.Modules.Staff;

namespace SoulPilates.Migration;

/// <summary>
/// Entry point of the migration harness. Hand-rolled (no <c>System.CommandLine</c>) so
/// we don't take a dependency on a preview package for a tool whose CLI is intentionally
/// minimal: <c>&lt;command&gt; [--csv &lt;path&gt;] [--dry-run|--commit]</c>.
/// </summary>
internal static class Program
{
    private const string AppHeader = "Soul Pilates Migration Harness";

    public static async Task<int> Main(string[] args)
    {
        // Help / no-args: print usage and exit cleanly.
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintUsage();
            return 0;
        }

        var commandName = args[0].ToLowerInvariant();
        var (csvPath, commit, parseError) = ParseFlags(args.AsSpan(1));
        if (parseError != null)
        {
            Console.Error.WriteLine($"Error: {parseError}");
            Console.Error.WriteLine();
            PrintUsage();
            return 2;
        }

        // Load configuration the same way the API does, so we hit the same Mongo.
        var config = LoadConfiguration(ResolveApiDirectory());
        var mongoSettings = config.GetSection("MongoDbSettings").Get<MongoDbSettings>()
            ?? throw new InvalidOperationException("MongoDbSettings missing from configuration.");

        var mongoOptions = Options.Create(mongoSettings);
        var dbContext = new MongoDbContext(mongoOptions);
        var commands = BuildCommandTable(dbContext.Database);
        if (!commands.TryGetValue(commandName, out var command))
        {
            Console.Error.WriteLine($"Unknown command: '{commandName}'.");
            Console.Error.WriteLine();
            PrintUsage();
            return 2;
        }

        // Header — orient the operator before any work runs.
        Console.WriteLine();
        Console.WriteLine($"== {AppHeader} ==");
        Console.WriteLine($"   command : {command.Name}");
        Console.WriteLine($"   csv     : {csvPath ?? "<none>"}");
        Console.WriteLine($"   mode    : {(commit ? "COMMIT (writes to MongoDB)" : "dry-run (no writes)")}");
        Console.WriteLine($"   db      : {mongoSettings.DatabaseName} @ {ConnectionDescriptor(mongoSettings.ConnectionString)}");
        Console.WriteLine();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        MigrationReport report;
        try
        {
            report = await command.RunAsync(csvPath, commit, cts.Token);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled.");
            return 130; // SIGINT-style exit code.
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Fatal: {ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }

        SummaryPrinter.Print(report);
        return report.HasFatalIssues ? 1 : 0;
    }

    /// <summary>
    /// Connect only import contracts. Do not register API services or start workers.
    /// </summary>
    internal static IReadOnlyDictionary<string, IMigrationCommand> BuildCommandTable(IMongoDatabase db)
    {
        var tracker = new MongoMigrationImportTracker(db);
        var databaseName = db.DatabaseNamespace.DatabaseName;
        var maintenance = new MongoMigrationMaintenance(db);
        var accounting = AccountingModule.CreateImport(db);
        var administration = AdministrationModule.CreateImport(db);
        var billing = BillingModule.CreateImport(db);
        var catalog = CatalogModule.CreateImport(db);
        var clients = ClientsModule.CreateImport(db);
        var identity = IdentityModule.CreateImport(db);
        var memberships = MembershipsModule.CreateImport(db);
        var payments = PaymentsModule.CreateImport(db);
        var payroll = PayrollModule.CreateImport(db);
        var scheduling = SchedulingModule.CreateImport(db);
        var staffImport = StaffModule.CreateImport(db);

        var list = new IMigrationCommand[]
        {
            new PingCommand(clients, catalog, tracker, databaseName),
            new WipeCommand(maintenance),
            new StaffSeedCommand(staffImport, identity, administration, accounting),
            new BlueprintSeedCommand(staffImport, scheduling),
            new ScheduleSeedCommand(administration),
            new ClientImportCommand(clients, tracker),
            new ProductImportCommand(catalog, tracker),
            new ExpenseImportCommand(identity, accounting, tracker),
            new PackageImportCommand(catalog, memberships, tracker),
            new AttendanceImportCommand(clients, scheduling, tracker),
            new IncomeImportCommand(catalog, identity, billing, payments, tracker),
            new MerchSaleImportCommand(catalog, identity, billing, payments, tracker),
            new SbClientMergeCommand(clients, tracker),
            new SbBookingMergeCommand(clients, scheduling, tracker),
            new SessionSynthCommand(staffImport, scheduling, accounting),
            new MerchProductSeedCommand(catalog),
            new MerchLinkFixCommand(catalog, billing, tracker),
            new WashoutAllCommand(staffImport, administration, memberships, scheduling, billing, accounting, payroll),
            new ConsolidateStaffContractsCommand(staffImport),
            new SplitPhoneCommand(clients),
            new NhiMergeCommand(staffImport, identity, scheduling, accounting, payroll),
            new DiagSessionsCommand(scheduling),
        };

        return list.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Loads configuration from the sibling <c>SoulPilates.API/</c> directory so the migration
    /// uses the API defaults. Environment variables take precedence over both JSON files.
    /// </summary>
    internal static IConfigurationRoot LoadConfiguration(string? apiDir)
    {
        var builder = new ConfigurationBuilder();
        if (apiDir != null)
        {
            builder
                .SetBasePath(apiDir)
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
                .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: false);
        }

        return builder.AddEnvironmentVariables().Build();
    }

    /// <summary>
    /// Walks up from the running binary toward the repo root looking for a sibling
    /// <c>SoulPilates.API/appsettings.json</c>. Tolerant of bin/Debug/net10.0 nesting.
    /// </summary>
    private static string? ResolveApiDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "SoulPilates.API");
            if (File.Exists(Path.Combine(candidate, "appsettings.json")))
                return candidate;
        }
        return null;
    }

    /// <summary>Argument parser: produces (csvPath, commit, error). <c>--commit</c> overrides default dry-run.</summary>
    internal static (string? CsvPath, bool Commit, string? Error) ParseFlags(ReadOnlySpan<string> args)
    {
        string? csvPath = null;
        bool? commit = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "--csv":
                    if (i + 1 >= args.Length) return (null, false, "--csv requires a path");
                    csvPath = args[++i];
                    break;
                case "--dry-run":
                    if (commit == true) return (null, false, "--dry-run conflicts with --commit");
                    commit = false;
                    break;
                case "--commit":
                    if (commit == false) return (null, false, "--commit conflicts with --dry-run");
                    commit = true;
                    break;
                case "--help":
                case "-h":
                    return (null, false, null); // caller prints usage in main flow if needed
                default:
                    return (null, false, $"Unknown argument: '{a}'");
            }
        }

        return (csvPath, commit ?? false, null);
    }

    private static bool IsHelp(string a) => a is "--help" or "-h" or "help";

    /// <summary>Hide credentials in the displayed connection string so logs are paste-safe.</summary>
    private static string ConnectionDescriptor(string connectionString)
    {
        // Mongo URLs may include user:pass@host. Strip credentials for log safety.
        try
        {
            var uri = new Uri(connectionString.Replace("mongodb://", "http://", StringComparison.Ordinal));
            return $"{uri.Host}:{(uri.Port > 0 ? uri.Port : 27017)}";
        }
        catch
        {
            return "<connection string>";
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine();
        Console.WriteLine($"  {AppHeader}");
        Console.WriteLine();
        Console.WriteLine("  Usage:");
        Console.WriteLine("    dotnet run --project SoulPilates.Migration -- <command> [--csv <path>] [--dry-run|--commit]");
        Console.WriteLine();
        Console.WriteLine("  Commands:");
        Console.WriteLine("    ping                Verify wiring and print database name + sample counts.");
        Console.WriteLine("    wipe                Drop ALL collections for full re-import (requires --commit).");
        Console.WriteLine("    staff-seed          Seed Staff, OwnerProfiles, GlobalSettings, allocation overrides.");
        Console.WriteLine("    blueprints          Seed ClassBlueprints from Instagram schedule data.");
        Console.WriteLine("    clients             Import the Clients tab.");
        Console.WriteLine("    products            Import the Products tab.");
        Console.WriteLine("    expenses            Import the Expense Log tab.");
        Console.WriteLine("    packages            Import the Packages tab.");
        Console.WriteLine("    attendances         Import the Classes tab.");
        Console.WriteLine("    incomes             Import the Income Log tab → Invoices + Payments.");
        Console.WriteLine("    merch               Import the Merchandise tab → Invoices + Payments.");
        Console.WriteLine("    sb-clients          Merge SimplyBook client data (enrich + import).");
        Console.WriteLine("    sb-bookings         Merge SimplyBook booking data into Attendances.");
        Console.WriteLine("    schedule-seed       Seed the weekly schedule in Settings.");
        Console.WriteLine("    merch-products      Seed merchandise products and their SKUs.");
        Console.WriteLine("    merch-link-fix      Repair product links on historical merchandise invoices.");
        Console.WriteLine("    session-synth       Create historical sessions and link attendances.");
        Console.WriteLine("    washout-all         Recompute and lock historical payroll and washouts.");
        Console.WriteLine("    nhi-merge           Merge the two historical Nhi staff records.");
        Console.WriteLine("    diag-sessions       Inspect a day of sessions (--csv yyyy-MM-dd).");
        Console.WriteLine("    consolidate-staff-contracts  P2-S09 one-off: copy InstructorContracts into Staff & drop source.");
        Console.WriteLine("    split-phones                 P2-S13 one-off: split Client.PhoneNumber into (CountryCode, National).");
        Console.WriteLine();
        Console.WriteLine("  Options:");
        Console.WriteLine("    --csv <path>        Path to the input CSV (relative to CWD).");
        Console.WriteLine("    --dry-run           No writes (default).");
        Console.WriteLine("    --commit            Persist changes to MongoDB.");
        Console.WriteLine();
        Console.WriteLine("  Examples:");
        Console.WriteLine("    dotnet run --project SoulPilates.Migration -- ping");
        Console.WriteLine("    dotnet run --project SoulPilates.Migration -- clients --csv .\\data\\clients.csv --dry-run");
        Console.WriteLine();
    }
}
