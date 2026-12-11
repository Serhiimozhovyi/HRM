using Hrm.Modules.Development.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Розвиток персоналу, зріз 2, PR 2: матриця видимості резерву, готовність і покриття, правила номінації, автозакриття, переходи номінації. Дані вигадані.</summary>
public class DevelopmentReserveTests
{
    private static readonly Guid Me = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Nominee = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid DeptA = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    private static readonly Guid DeptB = Guid.Parse("00000000-0000-0000-0000-0000000000d2");
    private static readonly Guid DeptC = Guid.Parse("00000000-0000-0000-0000-0000000000d3");
    private static readonly Guid Key = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Position = Guid.Parse("00000000-0000-0000-0000-0000000000f1");
    private static readonly DateOnly Today = new(2026, 12, 15);

    private static DepartmentScope Scope(params Guid[] ids) => new(false, ids.ToHashSet(), false);
    private static readonly DepartmentScope All = new(true, new HashSet<Guid>(), false);

    private static ReserveViewer Viewer(Guid? employee, DepartmentScope? manage, DepartmentScope? read, bool holdsKey = false, bool nominatedToKey = false) =>
        new(employee, manage, read, holdsKey ? new HashSet<Guid> { Key } : new HashSet<Guid>(), nominatedToKey ? new HashSet<Guid> { Key } : null);

    public static TheoryData<string, ReserveViewer, Guid, Guid, Guid, ReserveAccessLevel> Matrix() => new()
    {
        // HRBP / адміністратор навчання: область за підрозділом ключової посади.
        { "manage, посада в області", Viewer(Me, Scope(DeptA), null), DeptA, Nominee, DeptC, ReserveAccessLevel.Manage },
        { "manage, лише резервіст в області", Viewer(Me, Scope(DeptC), null), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        { "manage «все»", Viewer(Me, All, null), DeptA, Nominee, DeptC, ReserveAccessLevel.Manage },
        { "manage обіймає посаду", Viewer(Me, All, null, holdsKey: true), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        { "manage — власна номінація", Viewer(Me, All, null), DeptA, Me, DeptC, ReserveAccessLevel.None },
        { "manage — сам номінований на цю посаду: чужі номінації теж приховано", Viewer(Me, All, null, nominatedToKey: true), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        { "manage без зв'язку з особою зберігає доступ", Viewer(null, Scope(DeptA), null), DeptA, Nominee, DeptC, ReserveAccessLevel.Manage },
        // Керівник: резервіст або ключова посада в області, лише зі зв'язком з особою.
        { "read, резервіст у команді", Viewer(Me, null, Scope(DeptC)), DeptA, Nominee, DeptC, ReserveAccessLevel.Read },
        { "read, посада в області", Viewer(Me, null, Scope(DeptA)), DeptA, Nominee, DeptC, ReserveAccessLevel.Read },
        { "read, чужа область", Viewer(Me, null, Scope(DeptB)), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        { "read без зв'язку з особою — fail-closed", Viewer(null, null, Scope(DeptA)), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        { "read обіймає посаду", Viewer(Me, null, Scope(DeptA, DeptC), holdsKey: true), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        { "read — власна номінація", Viewer(Me, null, Scope(DeptA, DeptC)), DeptA, Me, DeptC, ReserveAccessLevel.None },
        { "read — сам номінований на цю посаду", Viewer(Me, null, Scope(DeptA, DeptC), nominatedToKey: true), DeptA, Nominee, DeptC, ReserveAccessLevel.None },
        // Обидві ролі: ведення перемагає; без ведення в області — читання.
        { "обидві, ведення в області", Viewer(Me, Scope(DeptA), Scope(DeptC)), DeptA, Nominee, DeptC, ReserveAccessLevel.Manage },
        { "обидві, ведення поза областю", Viewer(Me, Scope(DeptB), Scope(DeptC)), DeptA, Nominee, DeptC, ReserveAccessLevel.Read },
        { "без дозволів", Viewer(Me, null, null), DeptA, Nominee, DeptC, ReserveAccessLevel.None }
    };

    [Theory]
    [MemberData(nameof(Matrix), DisableDiscoveryEnumeration = true)]
    public void Nomination_visibility_matrix(string name, ReserveViewer viewer, Guid keyDept, Guid nominee, Guid nomineeDept, ReserveAccessLevel expected) =>
        ReserveVisibility.Nomination(viewer, Key, keyDept, nominee, nomineeDept).ShouldBe(expected, name);

    [Fact]
    public void Key_position_visibility_excludes_own_positions_for_every_role_and_needs_a_person_link_for_read()
    {
        ReserveVisibility.KeyPosition(Viewer(Me, Scope(DeptA), null), Key, DeptA).ShouldBe(ReserveAccessLevel.Manage);
        ReserveVisibility.KeyPosition(Viewer(Me, Scope(DeptA), null, holdsKey: true), Key, DeptA).ShouldBe(ReserveAccessLevel.None);
        ReserveVisibility.KeyPosition(Viewer(Me, null, Scope(DeptA)), Key, DeptA).ShouldBe(ReserveAccessLevel.Read);
        ReserveVisibility.KeyPosition(Viewer(Me, null, Scope(DeptA), holdsKey: true), Key, DeptA).ShouldBe(ReserveAccessLevel.None);
        ReserveVisibility.KeyPosition(Viewer(null, null, Scope(DeptA)), Key, DeptA).ShouldBe(ReserveAccessLevel.None);
        ReserveVisibility.KeyPosition(Viewer(null, All, null), Key, DeptA).ShouldBe(ReserveAccessLevel.Manage);
        // Керівник бачить картку посади лише своєї області (резервіст у команді — через список номінацій).
        ReserveVisibility.KeyPosition(Viewer(Me, null, Scope(DeptC)), Key, DeptA).ShouldBe(ReserveAccessLevel.None);
        // HRBP, який сам резервіст на посаду: посада прихована цілком (ліміт, архів, версія не розкривають інших наступників).
        ReserveVisibility.KeyPosition(Viewer(Me, All, null, nominatedToKey: true), Key, DeptA).ShouldBe(ReserveAccessLevel.None);
        Viewer(Me, All, null, holdsKey: true, nominatedToKey: true).HiddenKeyPositionIds.ShouldBe([Key]);
        Viewer(Me, All, null).HiddenKeyPositionIds.ShouldBeEmpty();
    }

    [Fact]
    public void Best_readiness_and_coverage()
    {
        ReserveReadiness.Best([]).ShouldBeNull();
        ReserveReadiness.Best([ReserveReadiness.OverOneYear, ReserveReadiness.OneYear]).ShouldBe(ReserveReadiness.OneYear);
        ReserveReadiness.Best([ReserveReadiness.OneYear, ReserveReadiness.ReadyNow, ReserveReadiness.OverOneYear]).ShouldBe(ReserveReadiness.ReadyNow);
        ReserveCoverage.Of([]).ShouldBe(ReserveCoverage.None);
        ReserveCoverage.Of([ReserveReadiness.OneYear, ReserveReadiness.OverOneYear]).ShouldBe(ReserveCoverage.NotReady);
        ReserveCoverage.Of([ReserveReadiness.OverOneYear, ReserveReadiness.ReadyNow]).ShouldBe(ReserveCoverage.Ready);
        ReserveReadiness.IsValid("ready_now").ShouldBeTrue();
        ReserveReadiness.IsValid("soon").ShouldBeFalse();
        ReserveReadiness.IsValid(null).ShouldBeFalse();
    }

    [Fact]
    public void Nominee_mentor_and_limit_rules()
    {
        NominationRules.CheckNominee(Nominee, Me, active: true, holdsKeyPosition: false, sameEnterprise: true).ShouldBeNull();
        NominationRules.CheckNominee(Me, Me, true, false, true).ShouldBe("reserve_person_invalid");
        NominationRules.CheckNominee(Nominee, Me, false, false, true).ShouldBe("reserve_person_invalid");
        NominationRules.CheckNominee(Nominee, Me, true, true, true).ShouldBe("reserve_person_invalid");
        NominationRules.CheckNominee(Nominee, Me, true, false, false).ShouldBe("reserve_person_invalid");
        NominationRules.CheckNominee(Nominee, null, true, false, true).ShouldBeNull();
        NominationRules.CheckMentor(Me, Nominee, true).ShouldBeNull();
        NominationRules.CheckMentor(Nominee, Nominee, true).ShouldBe("reserve_mentor_invalid");
        NominationRules.CheckMentor(Me, Nominee, false).ShouldBe("reserve_mentor_invalid");
        NominationRules.LimitReached(4, 5).ShouldBeFalse();
        NominationRules.LimitReached(5, 5).ShouldBeTrue();
    }

    [Fact]
    public void Next_review_defaults_to_review_months_and_accepts_tomorrow_to_36_months()
    {
        NominationRules.NextReview(Today, 12, null).ShouldBe(new DateOnly(2027, 12, 15));
        NominationRules.NextReview(Today, 12, Today).ShouldBeNull();
        NominationRules.NextReview(Today, 12, Today.AddDays(1)).ShouldBe(Today.AddDays(1));
        NominationRules.NextReview(Today, 12, Today.AddMonths(36)).ShouldBe(Today.AddMonths(36));
        NominationRules.NextReview(Today, 12, Today.AddMonths(36).AddDays(1)).ShouldBeNull();
    }

    [Fact]
    public void Auto_close_reasons()
    {
        NominationRules.AutoCloseReason(true, false, false).ShouldBeNull();
        NominationRules.AutoCloseReason(false, false, false).ShouldBe(NominationCloseReasons.EmploymentEnded);
        NominationRules.AutoCloseReason(true, true, false).ShouldBe(NominationCloseReasons.Appointed);
        NominationRules.AutoCloseReason(true, true, true).ShouldBe(NominationCloseReasons.KeyPositionArchived);
        NominationRules.AutoCloseReason(false, true, false).ShouldBe(NominationCloseReasons.EmploymentEnded);
    }

    [Fact]
    public void Nomination_transitions_close_once_and_closed_nomination_is_read_only()
    {
        var n = new Nomination(Guid.NewGuid(), Key, Nominee, DeptC, ReserveReadiness.OneYear, null, "v1:x", Me, DateTimeOffset.UtcNow, Today, Today.AddMonths(12));
        n.Review(ReserveReadiness.ReadyNow, Today.AddDays(1), Today.AddMonths(6));
        n.Readiness.ShouldBe(ReserveReadiness.ReadyNow);
        n.LastReviewOn.ShouldBe(Today.AddDays(1));
        n.SetMentor(Me, Me, DateTimeOffset.UtcNow);
        n.MentorSetByUserId.ShouldBe(Me);
        n.Close(NominationCloseReasons.Appointed, DateTimeOffset.UtcNow);
        n.Status.ShouldBe(NominationStatuses.Appointed);
        n.ClosedByUserId.ShouldBeNull("автоматичне закриття");
        Should.Throw<AppException>(() => n.SetMentor(Me, Me, DateTimeOffset.UtcNow)).Code.ShouldBe("nomination_closed");
        Should.Throw<AppException>(() => n.Review(ReserveReadiness.OneYear, Today, Today.AddMonths(1))).Code.ShouldBe("nomination_closed");
        Should.Throw<AppException>(() => n.Close(NominationCloseReasons.ByHr, DateTimeOffset.UtcNow)).Code.ShouldBe("nomination_closed");

        var removed = new Nomination(Guid.NewGuid(), Key, Nominee, DeptC, ReserveReadiness.OneYear, null, "v1:x", Me, DateTimeOffset.UtcNow, Today, Today.AddMonths(12));
        removed.Close(NominationCloseReasons.EmploymentEnded, DateTimeOffset.UtcNow);
        removed.Status.ShouldBe(NominationStatuses.Removed);
        removed.ClosedReason.ShouldBe(NominationCloseReasons.EmploymentEnded);
        removed.IntegrationEvents.ShouldBeEmpty();

        var byHr = new Nomination(Guid.NewGuid(), Key, Nominee, DeptC, ReserveReadiness.OneYear, null, "v1:x", Me, DateTimeOffset.UtcNow, Today, Today.AddMonths(12));
        byHr.Close(NominationCloseReasons.ByHr, DateTimeOffset.UtcNow, Me);
        byHr.ClosedByUserId.ShouldBe(Me);

        var k = new KeyPosition(Position, DeptA, null, Me);
        k.Archive(Me, DateTimeOffset.UtcNow);
        k.ArchivedByUserId.ShouldBe(Me);
        k.ArchivedAt.ShouldNotBeNull();
        Should.Throw<AppException>(() => k.Archive(Me, DateTimeOffset.UtcNow)).Code.ShouldBe("key_position_invalid");
    }
}
