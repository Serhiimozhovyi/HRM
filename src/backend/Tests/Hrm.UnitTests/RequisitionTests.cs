using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class RequisitionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly StaffingUnitInfo Unit =
        new(Guid.NewGuid(), Guid.NewGuid(), "Відділ продажів", "Менеджер з продажу", 30000m, 1m, Guid.NewGuid(), "Іваненко Іван");

    [Fact]
    public void Create_takes_a_snapshot_of_the_staffing_unit()
    {
        var r = Requisition.Create(Unit, 2, "{}");

        r.Status.ShouldBe(RequisitionStatus.Draft);
        r.PositionName.ShouldBe("Менеджер з продажу");
        r.Salary.ShouldBe(30000m);
        r.DepartmentName.ShouldBe("Відділ продажів");
        r.ManagerName.ShouldBe("Іваненко Іван");
        r.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void Submit_raises_an_integration_event_once()
    {
        var r = Requisition.Create(Unit, 1, "{}");
        r.Submit(null, Now);

        r.Status.ShouldBe(RequisitionStatus.Submitted);
        r.IntegrationEvents.OfType<RequisitionSubmitted>().Single().DepartmentId.ShouldBe(Unit.DepartmentId);
    }

    [Fact]
    public void Approve_opens_a_vacancy_and_raises_an_event()
    {
        var r = Requisition.Create(Unit, 3, "{}");
        r.Submit(null, Now);
        var vacancy = r.Approve(null, Now, null);

        r.Status.ShouldBe(RequisitionStatus.Approved);
        vacancy.RequisitionId.ShouldBe(r.Id);
        vacancy.Openings.ShouldBe(3);
        r.IntegrationEvents.OfType<RequisitionApproved>().Single().VacancyId.ShouldBe(vacancy.Id);
    }

    [Fact]
    public void Decision_is_possible_only_for_submitted_requisitions()
    {
        var r = Requisition.Create(Unit, 1, "{}");

        Should.Throw<AppException>(() => r.Approve(null, Now, null)).Code.ShouldBe("requisition_invalid_status");
        Should.Throw<AppException>(() => r.Reject(null, Now, "ні"));
    }

    [Fact]
    public void Rejected_requisition_cannot_be_approved()
    {
        var r = Requisition.Create(Unit, 1, "{}");
        r.Submit(null, Now);
        r.Reject(null, Now, "Немає бюджету");

        r.Status.ShouldBe(RequisitionStatus.Rejected);
        Should.Throw<AppException>(() => r.Approve(null, Now, null));
    }

    [Fact]
    public void Author_cannot_approve_or_reject_own_requisition()
    {
        var me = Guid.NewGuid();
        var r = Requisition.Create(Unit, 1, "{}");
        r.CreatedBy = me;
        r.Submit(me, Now);

        Should.Throw<AppException>(() => r.Approve(me, Now, null)).Code.ShouldBe("self_approval");
        var rejected = Should.Throw<AppException>(() => r.Reject(me, Now, "ні"));
        rejected.Code.ShouldBe("self_approval");
        rejected.Status.ShouldBe(409);
        r.Approve(Guid.NewGuid(), Now, null);
        r.Status.ShouldBe(RequisitionStatus.Approved);
    }
}
