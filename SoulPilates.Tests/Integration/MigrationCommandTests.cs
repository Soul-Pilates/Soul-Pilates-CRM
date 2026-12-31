using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;
using SoulPilates.Migration.Tracking;
using SoulPilates.Tests.Fixtures;
using Cli = SoulPilates.Migration.Program;

namespace SoulPilates.Tests.Integration;

public sealed class MigrationCommandTests(MongoFixture fixture) : IClassFixture<MongoFixture>
{
    private IMongoDatabase Db => fixture.Context.Database;
    private IMongoCollection<T> Rows<T>(string name) => Db.GetCollection<T>(name);
    private Task<MigrationReport> Run(string name, bool commit, string? path = null) =>
        Cli.BuildCommandTable(Db)[name].RunAsync(path, commit, CancellationToken.None);

    [Fact]
    public void EnvironmentOverridesBothApiSettingsFiles()
    {
        // A unique section avoids changing the actual database of other tests in this process.
        var section = $"ImportTest{Guid.NewGuid():N}";
        var key = section + "__DatabaseName";
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var file in new[] { "appsettings.json", "appsettings.Development.json" })
                File.WriteAllText(Path.Combine(directory.FullName, file),
                    $$$"""{"{{{section}}}":{"DatabaseName":"from-file"}}""");
            Environment.SetEnvironmentVariable(key, "from-environment");
            var config = Cli.LoadConfiguration(directory.FullName);
            Assert.Equal("from-environment", config[section + ":DatabaseName"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void EveryCommandIsRegisteredAndWritesRequireExplicitCommit()
    {
        var commands = Cli.BuildCommandTable(Db);
        var implementations = typeof(Cli).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IMigrationCommand).IsAssignableFrom(t));
        Assert.Equal(implementations.OrderBy(t => t.Name), commands.Values.Select(c => c.GetType()).OrderBy(t => t.Name));
        Assert.False(Cli.ParseFlags([]).Commit);
        Assert.False(Cli.ParseFlags(["--dry-run"]).Commit);
        Assert.True(Cli.ParseFlags(["--commit"]).Commit);
        Assert.NotNull(Cli.ParseFlags(["--commit", "--dry-run"]).Error);
        Assert.NotNull(Cli.ParseFlags(["--dry-run", "--commit"]).Error);
    }

    [Fact]
    public async Task CsvImportsPreserveLinksAndSkipReplays()
    {
        await Rows<User>("Users").InsertOneAsync(new User { Email = "admin@soulpilates.com.vn", Role = "Admin" });
        var files = new Dictionary<string, string>
        {
            ["clients"] = """
                Client ID,Client Name,Client Email,Client Phone Country Code,Client Phone,Contact Platform,Country of Origin,Client Notes,Instagram,Date First Entry,Total Gross
                0042,Test Client,import@example.org,84,912345678,email,Vietnam,,,2025-12-01,0
                """,
            ["products"] = """
                Product,Type,Default Unit Price,Tax Rate,Private/Group,credits,validity_days,variants,stock_quantity,sku,freelance_tiers
                Test Pack,Package,500000,0,Group,5,90,,0,,
                """,
            ["packages"] = """
                Receipt ID,Package ID,Client ID,Package Type,Class Format,Total Classes,Classes Used,Purchase Date,Expiry Date,Status
                1234,900,0042,Test Pack,Group,5,1,2025-12-10,2026-03-10,ACTIVE
                """,
            ["attendances"] = """
                Receipt ID,Class ID,Date,Client ID,Package ID,Class Format,Instructor,Free Class,Count as class
                1234,11,2025-12-11,0042,900,Group,Test,N,Y
                """,
            ["incomes"] = """
                Receipt ID,Client ID,Client Name,Date,Product,Type,Qty,Unit Price,Discount,Subtotal,Tax Rate,Tax,Total,Payment Method,Referee,Notes
                1234,0042,Test Client,2025-12-10,Test Pack,Package,1,500000,0,500000,0,0,500000,CASH,,
                """
        };
        var logs = Rows<MigrationImportLog>("MigrationImportLog");
        foreach (var (command, csv) in files)
        {
            var path = Path.GetTempFileName();
            try
            {
                await File.WriteAllTextAsync(path, csv);
                var before = await logs.CountDocumentsAsync(_ => true);
                var preview = await Run(command, false, path);
                Assert.False(preview.HasFatalIssues, string.Join(", ", preview.Issues));
                Assert.Equal(1, preview.Created);
                Assert.Equal(before, await logs.CountDocumentsAsync(_ => true));
                var result = await Run(command, true, path);
                Assert.False(result.HasFatalIssues, string.Join(", ", result.Issues));
                Assert.Equal(1, result.Created);
                var replay = await Run(command, true, path);
                Assert.Equal(0, replay.Created);
                Assert.Equal(1, replay.Skipped);
                Assert.Equal(before + 1, await logs.CountDocumentsAsync(_ => true));
            }
            finally { File.Delete(path); }
        }

        var client = await Rows<Client>("Clients").Find(_ => true).SingleAsync();
        var product = await Rows<Product>("Products").Find(_ => true).SingleAsync();
        var invoice = await Rows<Invoice>("Invoices").Find(_ => true).SingleAsync();
        var payment = await Rows<Payment>("Payments").Find(_ => true).SingleAsync();
        Assert.Equal(client.Id, (await logs.Find(l => l.ExternalKey == "client:sheet-row:0042").SingleAsync()).EntityId);
        var package = await Rows<ClientPackage>("ClientPackages").Find(_ => true).SingleAsync();
        var attendance = await Rows<Attendance>("Attendances").Find(_ => true).SingleAsync();
        Assert.Equal(4, package.CreditsRemaining);
        Assert.Equal(client.Id, package.ClientId);
        Assert.Equal(package.Id, attendance.PackageInstanceId);
        Assert.Equal(2L, await Rows<PackageLedgerLog>("PackageLedgerLogs").CountDocumentsAsync(l => l.PackageInstanceId == package.Id));
        Assert.Equal(client.Id, invoice.ClientId);
        Assert.Equal(product.Id, Assert.Single(invoice.Lines).ProductId);
        Assert.Equal(invoice.Id, payment.InvoiceId);
        Assert.Equal(500000m, payment.AmountPaid);
        var wipe = await Run("wipe", false);
        Assert.True(wipe.Skipped > 0);
        Assert.Equal(5L, await logs.CountDocumentsAsync(_ => true));
    }

    [Fact]
    public async Task LegacyContractsRemainUntilAllInstructorsAreMatched()
    {
        var id = ObjectId.GenerateNewId();
        const string source = "InstructorContracts";
        await Rows<BsonDocument>(source).InsertOneAsync(new BsonDocument
        {
            { "InstructorId", id }, { "BaseSalary", 7000000 }, { "GroupRatePerHead", 20000 }
        });
        const string command = "consolidate-staff-contracts";
        Assert.True((await Run(command, true)).HasFatalIssues);
        Assert.Equal(1L, await Rows<BsonDocument>(source).CountDocumentsAsync(_ => true));
        var staff = Rows<Staff>("Staff");
        await staff.InsertOneAsync(new Staff { Id = id.ToString(), Name = "Test", BaseSalary = 9000000m });
        Assert.Equal(1, (await Run(command, false)).Updated);
        Assert.Equal(0m, (await staff.Find(_ => true).SingleAsync()).GroupRatePerHead);
        Assert.Equal(1, (await Run(command, true)).Updated);
        var updated = await staff.Find(_ => true).SingleAsync();
        Assert.Equal(9000000m, updated.BaseSalary);
        Assert.Equal(20000m, updated.GroupRatePerHead);
        Assert.DoesNotContain(source, await Db.ListCollectionNames().ToListAsync());
        Assert.Equal(0, (await Run(command, true)).Updated);
    }
}

public sealed class MigrationSeedTests(MongoFixture fixture) : IClassFixture<MongoFixture>
{
    [Fact]
    public async Task HistoricalWashoutsAndPayrollReplaceTheSameMonthsOnReplay()
    {
        var db = fixture.Context.Database;
        var commands = Cli.BuildCommandTable(db);
        async Task Run(string name, bool commit)
        {
            var report = await commands[name].RunAsync(null, commit, CancellationToken.None);
            Assert.False(report.HasFatalIssues, string.Join(", ", report.Issues));
        }

        await Run("staff-seed", false);
        await Run("washout-all", false);
        Assert.Empty(await db.ListCollectionNames().ToListAsync());
        await Run("staff-seed", true);
        await Run("staff-seed", true);
        Assert.Equal(2L, await db.GetCollection<OwnerProfile>("OwnerProfiles").CountDocumentsAsync(o => o.IsActiveOwner));
        Assert.Equal(1L, await db.GetCollection<GlobalSettings>("GlobalSettings").CountDocumentsAsync(_ => true));
        Assert.DoesNotContain("Settings", await db.ListCollectionNames().ToListAsync());

        var washouts = db.GetCollection<MonthlyWashout>("MonthlyWashouts");
        await Run("washout-all", true);
        var ids = await washouts.Find(_ => true).SortBy(w => w.Id).Project(w => w.Id).ToListAsync();
        Assert.Equal(7, ids.Count);
        await Run("washout-all", true);
        Assert.Equal(ids, await washouts.Find(w => w.Locked).SortBy(w => w.Id).Project(w => w.Id).ToListAsync());
        Assert.Equal(7L, await db.GetCollection<PayrollRun>("PayrollRuns").CountDocumentsAsync(_ => true));
        Assert.Equal(14L, await db.GetCollection<OwnerDistribution>("OwnerDistributions").CountDocumentsAsync(_ => true));
    }
}
