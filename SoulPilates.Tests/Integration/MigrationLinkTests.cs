using MongoDB.Driver;
using SoulPilates.Tests.Fixtures;
using Cli = SoulPilates.Migration.Program;

namespace SoulPilates.Tests.Integration;

public sealed class MigrationLinkTests(MongoFixture fixture) : IClassFixture<MongoFixture>
{
    private IMongoDatabase Db => fixture.Context.Database;

    private async Task ImportAsync(string command, string csv, int expectedRows)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, csv);
            var report = await Cli.BuildCommandTable(Db)[command].RunAsync(path, true, CancellationToken.None);
            Assert.False(report.HasFatalIssues, string.Join(", ", report.Issues));
            Assert.Equal(expectedRows, report.Created);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Unmatched_sales_keep_amounts_and_allow_later_merchandise_linking()
    {
        await Db.GetCollection<User>("Users").InsertOneAsync(new User
        {
            Email = "admin@soulpilates.com.vn", Role = "Admin"
        });
        await ImportAsync("incomes", """
            Receipt ID,Client ID,Client Name,Date,Product,Type,Qty,Unit Price,Discount,Subtotal,Tax Rate,Tax,Total,Payment Method,Referee,Notes
            101,999,Guest,2025-12-10,Unknown pack,Package,1,500000,0,500000,0,0,500000,CASH,,
            """, 1);
        await ImportAsync("merch", """
            Date,Receipt ID,Client ID,Client Name,Product,Unit Price,Variant 1,Variant 1 Qty,Variant 2,Variant 2 Qty,Variant 3,Variant 3 Qty,Total Quantity,Discount,Total Amount,Payment Method
            2025-12-11,102,999,Guest,Socks,80000,Blue,1,Red,1,,,2,0,160000,CASH
            2025-12-12,103,999,Guest,Socks,80000,,,,,,,1,0,80000,CASH
            """, 2);

        var invoices = Db.GetCollection<Invoice>("Invoices");
        var sales = await invoices.Find(_ => true).SortBy(i => i.TotalNet).ToListAsync();
        Assert.Equal(new[] { 80_000m, 160_000m, 500_000m }, sales.Select(i => i.TotalNet));
        Assert.Equal(2, sales[1].Lines.Count);
        Assert.All(sales, sale =>
        {
            Assert.Null(sale.ClientId);
            Assert.NotEmpty(sale.Lines);
            Assert.All(sale.Lines, line => Assert.Null(line.ProductId));
        });

        var repair = Cli.BuildCommandTable(Db)["merch-link-fix"];
        Assert.Equal(0, (await repair.RunAsync(null, true, CancellationToken.None)).Updated);
        var socks = new Product { Name = "Socks", Type = "MERCHANDISE", BasePrice = 80_000m };
        await Db.GetCollection<Product>("Products").InsertOneAsync(socks);
        Assert.NotNull(socks.Id);
        Assert.Equal(2, (await repair.RunAsync(null, true, CancellationToken.None)).Updated);
        var repaired = await invoices.Find(i => i.InvoiceNumber.Contains("MERCH")).ToListAsync();
        Assert.Equal(2, repaired.Count);
        Assert.All(repaired.SelectMany(i => i.Lines), line => Assert.Equal(socks.Id, line.ProductId));
        Assert.Equal(0, (await repair.RunAsync(null, true, CancellationToken.None)).Updated);
    }

    [Fact]
    public async Task SimplyBook_keeps_guest_details_when_client_is_unmatched()
    {
        await ImportAsync("sb-bookings", """
            Date,Time,Service,Service provider,Code,Client name,Client email,Client phone,Client address,Comment,Record date,Created by admin,Created by,Is cancelled,Cancellation time,Cancellation type
            2025-12-10,09:00,Group,Studio,123,Guest,guest@example.org,,,,,No,,No,,
            """, 1);
        var booking = await Db.GetCollection<Attendance>("Attendances").Find(a => a.BookingReference == "SB-123").SingleAsync();
        Assert.Null(booking.ClientId);
        Assert.Equal("Guest", booking.ClientName);
        Assert.Equal("guest@example.org", booking.ClientEmail);
    }
}
