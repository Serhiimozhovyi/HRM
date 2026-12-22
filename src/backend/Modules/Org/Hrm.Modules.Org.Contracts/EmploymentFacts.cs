namespace Hrm.Modules.Org.Contracts;

// ---- Факти для кадрових строків і нічної перевірки даних (HR Admin, TDD «кадрові строки, військовий облік і нічна перевірка даних») ----
// Org віддає факти, правила й задачі живуть у HR Admin. Окладів, сум доплат і персональних даних тут немає: оклад лише як HasSalary.

/// <summary>Коди видів строку, які віддає Org (<see cref="TermEnd.Kind"/>).</summary>
public static class TermEndKinds
{
    public const string ContractEnd = "contract_end";
    public const string ProbationEnd = "probation_end";
    public const string TemporaryAllowanceEnd = "temporary_allowance_end";
    public const string CombinationEnd = "combination_end";
    public const string ActingEnd = "acting_end";
    public const string TemporaryTransferEnd = "temporary_transfer_end";
    public const string MaternityLeaveEnd = "maternity_leave_end";

    public static readonly IReadOnlyList<string> All =
        [ContractEnd, ProbationEnd, TemporaryAllowanceEnd, CombinationEnd, ActingEnd, TemporaryTransferEnd, MaternityLeaveEnd];
}

/// <summary>
/// Кінець строкової умови трудових відносин. <see cref="SourceRef"/> — стабільний ключ джерела (<c>org.employment:{id}:contract_end</c>,
/// <c>org.employment_term:{id}</c>, <c>org.absence:{id першої відпустки ланцюжка}</c>). Керівник — особа з <c>Employment.ManagerPersonId</c>,
/// запасний — керівник підрозділу.
/// </summary>
public sealed record TermEnd(
    string SourceRef, string Kind, DateOnly DueOn, Guid PersonId, Guid EmploymentId, Guid DepartmentId, Guid? ManagerPersonId, Guid? DepartmentHeadPersonId);

/// <summary>Трудові відносини з прапорцями для перевірок даних. Без окладу: <see cref="HasSalary"/> = оклад є у відносинах або в штатній одиниці.</summary>
public sealed record EmploymentFact(
    Guid EmploymentId, Guid PersonId, Guid DepartmentId, decimal Fte, DateOnly StartDate, DateOnly? EndDate, Guid? ManagerPersonId, bool ManagerActive,
    bool IsDepartmentHead, bool HasSalary, string Source)
{
    public bool ActiveOn(DateOnly date) => StartDate <= date && (EndDate == null || EndDate >= date);
}

/// <summary>Сторінка фактів за особами (keyset за id особи): усі трудові відносини однієї особи — на одній сторінці.</summary>
public sealed record EmploymentFactPage(IReadOnlyList<EmploymentFact> Items, Guid? NextAfterPersonId);

/// <summary>
/// Де особа працює на дату: чи є активні трудові відносини, основне місце і керівники. Основне — за правилом методу: <see cref="IEmploymentFacts.GetPlacements"/> —
/// найпізніший початок, <see cref="IEmploymentFacts.GetMainPlacements"/> — спершу <c>EmploymentType = main</c> (як <see cref="MainPlacement"/>).
/// </summary>
public sealed record PersonPlacement(
    Guid PersonId, bool Active, Guid? EmploymentId, Guid? DepartmentId, Guid? ManagerPersonId, Guid? DepartmentHeadPersonId, DateOnly? LastEnd, DateOnly? ActiveSince)
{
    /// <summary>Усі активні на дату трудові відносини особи (основне серед них); додано з <c>init</c>, щоб не ламати позиційних викликачів.</summary>
    public IReadOnlyList<Guid> ActiveEmploymentIds { get; init; } = [];

    /// <summary>Посада основного місця, а для звільненого — останнього.</summary>
    public Guid? PositionId { get; init; }
}

/// <summary>
/// Посада й підрозділ трудових відносин особи (будь-якого типу, зокрема сумісництво): <see cref="IEmploymentFacts.GetHeldPositions"/>. Без ПІБ і окладу.
/// </summary>
public sealed record HeldPosition(Guid PersonId, Guid EmploymentId, Guid PositionId, Guid DepartmentId, DateOnly StartDate, DateOnly? EndDate);

/// <summary>Активні трудові відносини для масових призначень: без ПІБ і окладу.</summary>
public sealed record ActiveEmployment(Guid EmploymentId, Guid PersonId, Guid DepartmentId, Guid PositionId);

/// <summary>
/// Основне активне місце роботи особи для тригерів розвитку (ADR-0023): без ПІБ і окладу. Основне — спершу <c>EmploymentType = main</c>, далі
/// найпізніший початок, далі менший id (тип невідомий — правило <see cref="IEmploymentFacts.GetPlacements"/>). <see cref="PositionCategory"/> — категорія
/// посади з 1С як є; <see cref="IsDepartmentHead"/> — особа є керівником підрозділу свого основного місця.
/// </summary>
public sealed record MainPlacement(
    Guid PersonId, Guid EmploymentId, Guid DepartmentId, Guid PositionId, string? PositionCategory, bool IsDepartmentHead, DateOnly StartDate);

/// <summary>
/// Сторінка <see cref="IEmploymentFacts.ListMainPlacements"/>: <see cref="LastPersonId"/> — курсор (остання вибрана особа сторінки, null — осіб більше
/// немає), <see cref="SkippedPersonIds"/> — особи сторінки, для яких місце роботи не зібралося (відносини закінчились між запитами тощо): вони не зникли
/// з активних, споживач не повинен вважати їх звільненими.
/// </summary>
public sealed record MainPlacementPage(IReadOnlyList<MainPlacement> Items, IReadOnlyList<Guid> SkippedPersonIds, Guid? LastPersonId);

/// <summary>Новоприйнятий: трудові відносини, що почались у вікні, коли в особи не було інших активних.</summary>
public sealed record NewHire(Guid EmploymentId, Guid PersonId, Guid DepartmentId, DateOnly StartDate);

/// <summary>Підтверджена відсутність, що почалась після завершення трудових відносин.</summary>
public sealed record AbsenceAfterEnd(Guid AbsenceId, Guid EmploymentId, Guid PersonId, Guid DepartmentId);

/// <summary>Закінчилась підтверджена декретна відсутність, а нової з наступного дня немає.</summary>
public sealed record MaternityReturn(Guid AbsenceId, Guid PersonId, Guid EmploymentId, Guid DepartmentId, DateOnly EndDate);

/// <summary>
/// Відхилений рядок останнього імпорту джерела: <see cref="Key"/> — ext_ref рядка (або «аркуш#рядок», якщо ext_ref порожній), без значень полів.
/// <see cref="DepartmentId"/> — підрозділ штатної одиниці рядка, якщо його можна визначити.
/// </summary>
public sealed record ImportRejectionFact(string Source, string Key, string Sheet, int Row, string Code, Guid? DepartmentId);

/// <summary>
/// Факти Org для HR Admin. Прав не перевіряє: викликач (джоба) сам вирішує, кому показувати результат. Військових даних тут немає.
/// </summary>
public interface IEmploymentFacts
{
    /// <summary>
    /// Кінці строків у [<paramref name="from"/>, <paramref name="to"/>] для трудових відносин, активних на <paramref name="activeOn"/>:
    /// договір, випробувальний термін, строкові умови, декрет (ланцюжок відпусток без перерви — один строк, остання дата).
    /// </summary>
    Task<IReadOnlyList<TermEnd>> ListTermEnds(DateOnly from, DateOnly to, DateOnly activeOn, CancellationToken ct = default);

    /// <summary>Трудові відносини всіх осіб сторінками за id особи (keyset): до <paramref name="take"/> осіб на сторінку.</summary>
    Task<EmploymentFactPage> ListEmploymentFacts(Guid? afterPersonId, int take, CancellationToken ct = default);

    /// <summary>
    /// Активні сьогодні (за Києвом) трудові відносини у <paramref name="departmentIds"/> (вже з піддеревом), за потреби з фільтром посад;
    /// keyset за id трудових відносин. Одна особа з кількома активними відносинами потрапляє лише з основним (найпізніший початок).
    /// </summary>
    Task<IReadOnlyList<ActiveEmployment>> ListActiveEmployments(IReadOnlyCollection<Guid> departmentIds, IReadOnlyCollection<Guid>? positionIds, Guid? afterEmploymentId, int take, CancellationToken ct = default);

    Task<IReadOnlyList<PersonPlacement>> GetPlacements(IReadOnlyCollection<Guid> personIds, DateOnly today, CancellationToken ct = default);

    /// <summary>
    /// Як <see cref="GetPlacements"/>, але основне активне місце — за правилом <see cref="MainPlacement"/> (спершу <c>EmploymentType = main</c>, далі
    /// найпізніший початок, далі менший id): той самий вибір, що бачать тригери розвитку.
    /// </summary>
    Task<IReadOnlyList<PersonPlacement>> GetMainPlacements(IReadOnlyCollection<Guid> personIds, DateOnly today, CancellationToken ct = default);

    /// <summary>
    /// Основні місця роботи осіб з активними на <paramref name="today"/> трудовими відносинами, keyset за id особи (порядок PostgreSQL <c>uuid</c>):
    /// до <paramref name="take"/> осіб після <paramref name="afterPersonId"/>. Одна особа — один рядок (<see cref="MainPlacement"/>); курсор наступної
    /// сторінки — <see cref="MainPlacementPage.LastPersonId"/>, а не остання особа серед <see cref="MainPlacementPage.Items"/>.
    /// </summary>
    Task<MainPlacementPage> ListMainPlacements(Guid? afterPersonId, int take, DateOnly today, CancellationToken ct = default);

    Task<IReadOnlyList<NewHire>> ListNewHires(DateOnly from, DateOnly to, CancellationToken ct = default);

    Task<IReadOnlyList<AbsenceAfterEnd>> ListAbsencesAfterEnd(CancellationToken ct = default);

    Task<IReadOnlyList<MaternityReturn>> ListMaternityReturns(DateOnly from, DateOnly to, CancellationToken ct = default);

    /// <summary>Особи з підтвердженою відсутністю, що охоплює дату (серед <paramref name="personIds"/>).</summary>
    Task<IReadOnlySet<Guid>> ListAbsentPersons(IReadOnlyCollection<Guid> personIds, DateOnly date, CancellationToken ct = default);

    Task<IReadOnlyList<ImportRejectionFact>> ListImportRejections(CancellationToken ct = default);

    /// <summary>Назви підрозділів за id (відсутні пропускаються).</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetDepartmentNames(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default);

    /// <summary>
    /// Посади осіб за всіма трудовими відносинами (основні й сумісництво), чинними на <paramref name="today"/>; з <paramref name="includeFuture"/> — і тими,
    /// що почнуться пізніше (дата початку в майбутньому, ще не закінчились). Одним запитом на всі особи.
    /// </summary>
    Task<IReadOnlyList<HeldPosition>> GetHeldPositions(IReadOnlyCollection<Guid> personIds, DateOnly today, bool includeFuture, CancellationToken ct = default);

    /// <summary>Назви посад за id (відсутні пропускаються).</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetPositionNames(IReadOnlyCollection<Guid> positionIds, CancellationToken ct = default);
}
