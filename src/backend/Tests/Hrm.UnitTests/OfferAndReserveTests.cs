using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Правила резерву (Q-120), окладу в офері (Q-340), звіту «Офери» (Q-342) і колишнього працівника (Q-72).</summary>
public class OfferAndReserveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reserve_days_are_kyiv_calendar_days()
    {
        ReserveRules.Days(null, Now).ShouldBeNull();
        ReserveRules.Days(Now.AddMinutes(-5), Now).ShouldBe(0);
        // 21 грудня 22:30 UTC — у Києві вже 22 грудня.
        ReserveRules.Days(new DateTimeOffset(2026, 12, 21, 22, 30, 0, TimeSpan.Zero), Now).ShouldBe(0);
        ReserveRules.Days(new DateTimeOffset(2026, 12, 21, 21, 30, 0, TimeSpan.Zero), Now).ShouldBe(1);
    }

    [Fact]
    public void Leaving_the_reserve_twice_changes_nothing()
    {
        var c = Candidate.Create("Вигаданенко Олег", null, [], null, Guid.NewGuid(), new DateOnly(2026, 12, 1));
        c.LeaveReserve().ShouldBeFalse();
        c.EnterReserve(Now);
        c.LeaveReserve().ShouldBeTrue();
        c.InReserve.ShouldBeFalse();
        ReserveEntry.Leave(c.Id, "  ", null).Reason.ShouldBeNull();
        ReserveEntry.Leave(c.Id, " Знайшов роботу ", null).Reason.ShouldBe("Знайшов роботу");
    }

    [Fact]
    public void Saving_the_same_salary_does_not_change_its_author()
    {
        Guid cnb = Guid.NewGuid(), hr = Guid.NewGuid();
        var offer = new Offer(Guid.NewGuid(), 1, Guid.NewGuid());
        offer.SetSalary(40000, "UAH", cnb, Now);
        offer.SetSalary(40000, "UAH", hr, Now.AddHours(1));
        (offer.SalarySetBy, offer.SalarySetAt).ShouldBe((cnb, Now));
        offer.SetSalary(41000, "UAH", hr, Now.AddHours(2));
        offer.SalarySetBy.ShouldBe(hr);
        offer.SetSalary(null, "UAH", hr, Now.AddHours(3));
        offer.SalarySetBy.ShouldBeNull();
    }

    [Fact]
    public void Submit_without_salary_names_cnb()
    {
        var offer = new Offer(Guid.NewGuid(), 1, Guid.NewGuid());
        offer.SetTerms("Агроном", new DateOnly(2027, 1, 11), 3, null, new DateOnly(2027, 1, 5));
        var error = Should.Throw<AppException>(() => offer.Submit(["salary"], Guid.NewGuid(), Now, new DateOnly(2026, 12, 22)));
        (error.Code, error.Message.Contains("оклад (його вносить C&B)")).ShouldBe(("offer_incomplete", true));
    }

    private static OfferFact Fact(string status, int days = 4, string? kind = null) =>
        new(status, Now, status is OfferStatuses.Accepted or OfferStatuses.Declined ? Now.AddDays(days) : null, kind);

    [Fact]
    public void Offers_row_counts_share_of_answers_and_average_time()
    {
        var row = OffersReportMath.Row(
            [Fact(OfferStatuses.Accepted, 2), Fact(OfferStatuses.Accepted, 4), Fact(OfferStatuses.Accepted, 6), Fact(OfferStatuses.Declined, 8), Fact(OfferStatuses.Declined, 10),
             Fact(OfferStatuses.Expired), Fact(OfferStatuses.Sent), Fact(OfferStatuses.OnApproval), Fact(OfferStatuses.Approved), Fact(OfferStatuses.Returned)], 5);
        row.ShouldBe(new OffersReportRowDto(10, 2, 1, 3, 2, 1, 1, 50, 6, false));
    }

    [Fact]
    public void Small_groups_have_no_share_time_or_reasons()
    {
        List<OfferFact> few = [Fact(OfferStatuses.Accepted), Fact(OfferStatuses.Declined, kind: OfferDeclineKinds.Salary)];
        var row = OffersReportMath.Row(few, 5);
        (row.Accepted, row.AcceptedShare, row.AvgDaysToAnswer, row.TooFew).ShouldBe((1, null, null, true));
        OffersReportMath.Reasons(few, 5).ShouldSatisfyAllConditions(r => r.Rows.ShouldBeEmpty(), r => r.Hidden.ShouldBeTrue());
        OffersReportMath.Row([], 5).TooFew.ShouldBeFalse();
        OffersReportMath.Reasons([Fact(OfferStatuses.Accepted)], 5).Hidden.ShouldBeFalse();

        var declined = Enumerable.Repeat(Fact(OfferStatuses.Declined, kind: OfferDeclineKinds.Salary), 3).Concat(Enumerable.Repeat(Fact(OfferStatuses.Declined), 2)).ToList();
        OffersReportMath.Reasons(declined, 5).Rows.ShouldBe([new("salary", 3, 60), new("unspecified", 2, 40)]);
    }

    [Fact]
    public void Former_employee_has_ended_employment_and_works_nowhere_now()
    {
        var today = new DateOnly(2026, 12, 22);
        PersonPlacement Person(bool active, DateOnly? end) => new(Guid.NewGuid(), active, null, null, null, null, end, null);
        FormerEmployeeRules.IsFormer([Person(false, today.AddDays(-1))], today).ShouldBeTrue();
        FormerEmployeeRules.IsFormer([Person(true, null)], today).ShouldBeFalse();
        // Два записи однієї людини: одне підприємство залишила, на іншому працює.
        FormerEmployeeRules.IsFormer([Person(false, today.AddDays(-100)), Person(true, null)], today).ShouldBeFalse();
        // Прийнятий, але ще не вийшов.
        FormerEmployeeRules.IsFormer([Person(false, null)], today).ShouldBeFalse();
        FormerEmployeeRules.IsFormer([], today).ShouldBeFalse();
    }
}
