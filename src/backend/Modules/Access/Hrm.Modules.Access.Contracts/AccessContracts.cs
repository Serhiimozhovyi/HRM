namespace Hrm.Modules.Access.Contracts;

public sealed record UserRef(Guid UserId, string Name, string? Email);

public interface IAccessDirectory
{
    /// <summary>Активні користувачі з роллю, чия область видимості охоплює підрозділ (вимкнені облікові записи не повертаються).</summary>
    Task<IReadOnlyList<UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default);

    /// <summary>
    /// Активні користувачі, чия роль дає дозвіл <paramref name="permission"/> і чия область видимості охоплює підрозділ
    /// (кандидати на погодження запиту: збіг із <c>IDataScope</c> тих самих призначень).
    /// </summary>
    Task<IReadOnlyList<UserRef>> FindUsersByPermission(string permission, Guid departmentId, CancellationToken ct = default);

    /// <summary>
    /// Активні користувачі з дозволом <paramref name="permission"/> в області «все» (адресати об'єктів без підрозділу: їх бачить лише ця область).
    /// </summary>
    Task<IReadOnlyList<UserRef>> FindUsersByPermissionInAllScope(string permission, CancellationToken ct = default);

    /// <summary>
    /// Активні користувачі з дозволом <paramref name="permission"/> в області «все» або з областю Enterprise, корінь якої належить підприємству
    /// <paramref name="enterpriseId"/> (адресати показників рівня підприємства, напр. алертів HR-метрик). Область Subtree не враховується, навіть з кореня
    /// підприємства. Типова реалізація (для підмін) — лише область «все».
    /// </summary>
    Task<IReadOnlyList<UserRef>> FindUsersByPermissionForEnterprise(string permission, Guid enterpriseId, CancellationToken ct = default) =>
        FindUsersByPermissionInAllScope(permission, ct);

    /// <summary>
    /// Активні користувачі з дозволом <paramref name="permission"/> у будь-якій області видимості: адресати об'єктів без підрозділу й без персональних даних
    /// (чернетки дописів ветеранського напряму). Типова реалізація — лише область «все».
    /// </summary>
    Task<IReadOnlyList<UserRef>> FindUsersWithPermission(string permission, CancellationToken ct = default) => FindUsersByPermissionInAllScope(permission, ct);

    /// <summary>Імена й email користувачів за ідентифікаторами, зокрема вимкнених (для підписів в історії); відсутні в результаті пропускаються.</summary>
    Task<IReadOnlyList<UserRef>> GetUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);

    /// <summary>Як <see cref="GetUsers"/>, але лише активні користувачі: адресати сповіщень і лічильників «кому надіслано».</summary>
    Task<IReadOnlyList<UserRef>> GetActiveUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);

    /// <summary>Активні користувачі за фрагментом імені чи email (для вибору наставника, керівника, облікового запису новачка).</summary>
    Task<IReadOnlyList<UserRef>> SearchUsers(string query, int take, CancellationToken ct = default);

    /// <summary>
    /// Коли обліковий запис з'явився в HRM (перший вхід або створення адміністратором); null — користувача немає. Onboarding
    /// автоматично прив'язує новачка лише до облікового запису, що з'явився після видачі робочої пошти.
    /// </summary>
    Task<DateTimeOffset?> GetCreatedAt(Guid userId, CancellationToken ct = default);

    /// <summary>Користувач, прив'язаний до особи Org (<c>access.user.employee_id</c>); null, якщо облікового запису немає. Звільнення знаходить так обліковий запис працівника.</summary>
    Task<Guid?> FindUserByEmployee(Guid employeeId, CancellationToken ct = default);

    /// <summary>Користувач → особа Org (<c>access.user.employee_id</c>); користувачів без прив'язки в результаті немає. Типова реалізація (для підмін) — порожньо.</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> GetEmployeeIds(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, Guid>>(new Dictionary<Guid, Guid>());

    /// <summary>Пакетний <see cref="FindUserByEmployee"/>: особа → користувач (найстаріший обліковий запис); осіб без облікового запису в результаті немає.</summary>
    async Task<IReadOnlyDictionary<Guid, Guid>> FindUsersByEmployees(IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, Guid>();
        foreach (var id in employeeIds.Distinct())
            if (await FindUserByEmployee(id, ct) is { } user) result[id] = user;
        return result;
    }

    /// <summary>Особа → активний обліковий запис (якщо їх кілька — найстаріший з активних): кому повідомлення справді дійде. Осіб лише з вимкненими записами в результаті немає.</summary>
    async Task<IReadOnlyDictionary<Guid, Guid>> FindActiveUsersByEmployees(IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
    {
        var found = await FindUsersByEmployees(employeeIds, ct);
        var active = (await GetActiveUsers(found.Values.Distinct().ToList(), ct)).Select(u => u.UserId).ToHashSet();
        return found.Where(x => active.Contains(x.Value)).ToDictionary(x => x.Key, x => x.Value);
    }

    /// <summary>Пакетний <see cref="FindUsersByPermission(string, Guid, CancellationToken)"/>: підрозділ → користувачі (один запит призначень ролей на всі підрозділи).</summary>
    async Task<IReadOnlyDictionary<Guid, IReadOnlyList<UserRef>>> FindUsersByPermission(string permission, IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, IReadOnlyList<UserRef>>();
        foreach (var d in departmentIds.Distinct()) result[d] = await FindUsersByPermission(permission, d, ct);
        return result;
    }
}

/// <summary>
/// Призначення ролей, якими керує інший модуль (<c>role.managed_by</c>; напр. <c>psychologist</c> — Psychology). Адміністратор
/// через <c>POST /access/assignments</c> такі ролі видати не може (422 <c>role_managed_by_module</c>); модуль-власник призначає
/// їх цією командою. Область — «власні».
/// </summary>
public interface IModuleRoleAssignments
{
    /// <summary>Видає (<paramref name="on"/>) або забирає роль. Роль має бути закріплена за <paramref name="module"/>. Ідемпотентно.</summary>
    Task Set(string module, Guid userId, string roleCode, bool on, CancellationToken ct = default);

    /// <summary>Користувач за sub із Keycloak; створюється (без ролей), якщо ще не входив. Для bootstrap першого головного психолога.</summary>
    Task<Guid> EnsureUser(string subject, string displayName, CancellationToken ct = default);
}

/// <summary>Результат <see cref="IUserAccountLifecycle"/>: лише наслідок для викликача, без імен і email.</summary>
public enum AccountLifecycleResult
{
    /// <summary>Запис було активним, тепер вимкнено цим модулем.</summary>
    Deactivated,
    /// <summary>Повторний виклик: запис уже вимкнено цим самим модулем із тим самим reference.</summary>
    AlreadyDeactivatedBySame,
    /// <summary>Запис уже вимкнено адміністратором чи іншим модулем: його власником модуль не стає.</summary>
    AlreadyInactiveByOther,
    /// <summary>Запис було вимкнено цим модулем, тепер знову активний.</summary>
    Reactivated,
    AlreadyActive,
    /// <summary>Запис вимкнено не цим модулем із цим reference (напр. адміністратором): модуль його не вмикає.</summary>
    NotOwner,
    NotFound
}

/// <summary>
/// Вимкнення облікового запису HRM модулем-власником процесу (звільнення): сесія скидається перевіркою активності, вхід заборонено, ролі й
/// дані лишаються; Keycloak, AD і пошту HRM не чіпає. Зміни пишуться в <c>audit.change_log</c> разом із <c>module</c> і <c>reference</c>.
/// </summary>
public interface IUserAccountLifecycle
{
    /// <summary>Ідемпотентно. <paramref name="reference"/> — id справи (не ПД); ним же потім вмикають.</summary>
    Task<AccountLifecycleResult> Deactivate(Guid userId, string module, string reference, CancellationToken ct = default);

    /// <summary>Вмикає запис лише тоді, коли його вимкнув той самий module із тим самим reference.</summary>
    Task<AccountLifecycleResult> Reactivate(Guid userId, string module, string reference, CancellationToken ct = default);
}

/// <summary>
/// Порт, який реалізує Onboarding (Access на нього не посилається): чи є чинна справа новачка з цим робочим email. Потрібен, щоб під час першого
/// входу видати роль «працівник» людині, якої ще немає в 1С.
/// </summary>
public interface INewcomerSource
{
    /// <param name="email">Email, підтверджений Keycloak.</param>
    Task<bool> HasActiveCase(string email, CancellationToken ct = default);
}
