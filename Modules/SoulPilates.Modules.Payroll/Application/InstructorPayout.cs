using MongoDB.Driver;
using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll.Application;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

internal sealed class InstructorPayout : IInstructorPayout
{
    public decimal ResolveHeadcountPayout(Staff instructor, int students, bool isPrivate) =>
        PayrollService.ResolveHeadcountPayout(instructor, students, isPrivate);
    public decimal ResolvePrivateCommissionRate(Staff instructor, int classCount) =>
        PayrollService.ResolvePrivateCommissionRate(instructor, classCount);
}
