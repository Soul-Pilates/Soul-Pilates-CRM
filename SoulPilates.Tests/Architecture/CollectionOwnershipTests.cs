using Mono.Cecil;
using Mono.Cecil.Cil;
using SoulPilates.Modules.Accounting;
using SoulPilates.Modules.Payments;
using SoulPilates.Modules.Payroll;

namespace SoulPilates.Tests.Architecture;

public class CollectionOwnershipTests
{
    [Theory]
    [InlineData(typeof(AccountingModule), "CapitalInvestments", "Expenses", "MonthlyWashouts",
        "OwnerDistributions", "OwnerLoanPayments", "OwnerLoans", "OwnerProfiles", "PartnerPayables",
        "ReimbursementSettleBatches", "StaffKpiConfigs", "StaffPayables")]
    [InlineData(typeof(PaymentsModule), "InvoiceCounters", "PaymentLocks", "PaymentRecords",
        "PaymentReferences", "PaymentReviews", "Payments", "PayOsAttempts", "PayOsSettings",
        "SePayCardEvents", "SePayCardSettings", "SePayEvents", "SePaySettings", "StripeProcessedEvents")]
    [InlineData(typeof(PayrollModule), "Bonuses", "PayrollRuns", "ReceptionistDailyCustomTasks",
        "ReceptionistDailyTaskLogs", "ReceptionistKpiMonthOverrides", "RefereePayouts")]
    public void Mongo_collection_access_stays_within_module(Type registration, params string[] owned)
    {
        using var module = ModuleDefinition.ReadModule(registration.Assembly.Location);
        var calls = 0;
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.Operand is not MethodReference { Name: "GetCollection" } call ||
                call.DeclaringType.FullName != "MongoDB.Driver.IMongoDatabase") continue;

            // GetCollection<T>(name, settings: null). Require a fixed name, including in async methods.
            calls++;
            var settings = instruction.Previous;
            var name = settings?.Previous;
            Assert.True(settings?.OpCode == OpCodes.Ldnull && name?.OpCode == OpCodes.Ldstr,
                $"{method.FullName} must use a constant collection name and default settings.");
            var collection = (string)name!.Operand;
            Assert.True(owned.Contains(collection), $"{method.FullName} accesses {collection}.");
        }
        Assert.True(calls > 0, $"No MongoDB calls found in {registration.Name}.");
    }
}
