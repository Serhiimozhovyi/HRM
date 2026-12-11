using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Configuration;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Psychology.Application;

public sealed record AddStaffRequest(Guid UserId, string Kind, string? DisplayName);

public sealed record UpdateStaffRequest(string DisplayName, IReadOnlyList<string> Formats, string? OfficeLocation, string? About);

public sealed record StaffDto(
    Guid Id, Guid UserId, string Kind, string DisplayName, IReadOnlyList<string> Formats, string? OfficeLocation, string? About, bool Active);

public sealed record TeamMemberDto(Guid Id, string Name, string Kind);

/// <summary>Користувач HRM для додавання до складу служби: лише id та ім'я.</summary>
public sealed record StaffCandidateDto(Guid UserId, string Name);

/// <summary>Склад служби: головний психолог додає й деактивує психологів; роль у Access видає лише Psychology (<see cref="IModuleRoleAssignments"/>).</summary>
public sealed class StaffService(
    PsychDbContext db, PsychGate gate, PsychAccessLogger log, IAccessDirectory access, IModuleRoleAssignments roles, TimeProvider time)
{
    public const string Module = "Psychology";
    public const string PsychologistRole = "psychologist";
    public const string LeadRole = "psych_lead";

    internal static string RoleOf(string kind) => kind == StaffKinds.Lead ? LeadRole : PsychologistRole;

    public async Task<IReadOnlyList<StaffDto>> List(CancellationToken ct)
    {
        var me = await gate.RequireLead(ct);
        var rows = await db.Staff.AsNoTracking().OrderByDescending(s => s.Active).ThenBy(s => s.DisplayName).ToListAsync(ct);
        await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Staff, rows.Select(s => s.Id), ct);
        return rows.Select(ToDto).ToList();
    }

    /// <summary>Власний профіль психолога (для форми редагування).</summary>
    public async Task<StaffDto> Me(CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        return ToDto(me);
    }

    /// <summary>Імена колег для вибору розкладу: доступно кожному активному психологу.</summary>
    public async Task<IReadOnlyList<TeamMemberDto>> Team(CancellationToken ct)
    {
        await gate.RequireStaff(ct);
        return await db.Staff.AsNoTracking().Where(s => s.Active).OrderBy(s => s.DisplayName)
            .Select(s => new TeamMemberDto(s.Id, s.DisplayName, s.Kind)).ToListAsync(ct);
    }

    /// <summary>Пошук користувача HRM для додавання до служби (лише головний): ≥ 2 символи, до 20 результатів, лише id та ім'я.</summary>
    public async Task<IReadOnlyList<StaffCandidateDto>> SearchUsers(string? query, CancellationToken ct)
    {
        await gate.RequireLead(ct);
        if (query is null || query.Trim().Length < 2) throw new AppException("query_too_short", "Запит — щонайменше 2 символи.");
        return (await access.SearchUsers(query.Trim(), 20, ct)).Select(u => new StaffCandidateDto(u.UserId, u.Name)).ToList();
    }

    public async Task<StaffDto> Add(AddStaffRequest request, CancellationToken ct)
    {
        var me = await gate.RequireLead(ct);
        if (request.Kind is not (StaffKinds.Psychologist or StaffKinds.Lead)) throw PsychErrors.Invalid("Вид: psychologist або lead.");
        var user = (await access.GetUsers([request.UserId], ct)).FirstOrDefault()
            ?? throw new NotFoundException("user_not_found", "Користувача не знайдено: він має хоча б раз увійти в систему.");
        var name = string.IsNullOrWhiteSpace(request.DisplayName) ? user.Name : request.DisplayName.Trim();

        var staff = await db.Staff.FirstOrDefaultAsync(s => s.UserId == request.UserId, ct);
        if (staff is { Active: true }) throw new AppException("staff_exists", "Користувач уже входить до складу служби.", StatusCodes.Status409Conflict);
        if (staff is null)
        {
            staff = new Staff(request.UserId, request.Kind, name, me.UserId);
            db.Staff.Add(staff);
        }
        else
        {
            staff.Activate(request.Kind);
            staff.UpdateProfile(name, staff.Formats, staff.OfficeLocation, staff.About);
        }
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.Staff, [staff.Id]);
        await db.SaveChangesAsync(ct);
        await SetRoles(request.UserId, request.Kind, ct);
        return ToDto(staff);
    }

    public async Task Deactivate(Guid staffId, CancellationToken ct)
    {
        var me = await gate.RequireLead(ct);
        Guid userId;
        // Перевірка «останній головний» і деактивація — під одним advisory-замком: два головні, що одночасно деактивують одне
        // одного, інакше обидва пройшли б перевірку й лишили б службу без головного.
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockLeads(db, ct);
            var staff = await db.Staff.FirstOrDefaultAsync(s => s.Id == staffId, ct) ?? throw PsychErrors.NotFound();
            if (!staff.Active) return;
            if (staff.IsLead && await db.Staff.CountAsync(s => s.Active && s.Kind == StaffKinds.Lead, ct) <= 1)
                throw new AppException("last_lead", "Не можна деактивувати останнього головного психолога.", StatusCodes.Status409Conflict);
            staff.Deactivate(me.UserId, time.GetUtcNow());
            log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Staff, [staff.Id]);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            userId = staff.UserId;
        }
        await roles.Set(Module, userId, PsychologistRole, false, ct);
        await roles.Set(Module, userId, LeadRole, false, ct);
    }

    /// <summary>Серіалізує зміни складу головних психологів (деактивація, bootstrap) у межах транзакції.</summary>
    internal static Task<int> LockLeads(PsychDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('psych.staff.lead', 0))", ct);

    /// <summary>Профіль: свій — будь-який психолог, чужий — головний.</summary>
    public async Task<StaffDto> UpdateProfile(Guid? staffId, UpdateStaffRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var id = staffId ?? me.Id;
        if (id != me.Id && !me.IsLead) throw PsychErrors.NotFound();
        var staff = await db.Staff.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw PsychErrors.NotFound();
        var name = request.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) throw PsychErrors.Invalid("Вкажіть ім'я (до 200 символів).");
        if (request.Formats.Count == 0 || request.Formats.Any(f => !Formats.IsValid(f))) throw PsychErrors.Invalid("Формати: in_person, online, phone.");
        if (request.About is { Length: > 2000 } || request.OfficeLocation is { Length: > 300 }) throw PsychErrors.Invalid("Занадто довгий текст.");
        staff.UpdateProfile(name, request.Formats, request.OfficeLocation?.Trim(), request.About?.Trim());
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Staff, [staff.Id]);
        await db.SaveChangesAsync(ct);
        return ToDto(staff);
    }

    private async Task SetRoles(Guid userId, string kind, CancellationToken ct)
    {
        var other = kind == StaffKinds.Lead ? PsychologistRole : LeadRole;
        await roles.Set(Module, userId, RoleOf(kind), true, ct);
        await roles.Set(Module, userId, other, false, ct);
    }

    private static StaffDto ToDto(Staff s) => new(s.Id, s.UserId, s.Kind, s.DisplayName, s.Formats, s.OfficeLocation, s.About, s.Active);
}

/// <summary>
/// Перший головний психолог із конфігурації (<c>Psychology:BootstrapLeads</c> — sub із Keycloak). Список читається <b>лише з
/// JSON-файлів</b> <c>Hrm.Configuration</c> (<see cref="ReviewedConfiguration"/>, зміна — PR з рев'ю): Key Vault, змінні
/// середовища й аргументи його не задають. Діє лише коли в службі немає жодного активного головного (службу «загублено»):
/// наявний головний не може бути підмінений чи доповнений конфігурацією. Створення пишеться в <c>psych.change_log</c> і
/// <c>psych.access_log</c> (HMAC sub, без UserId) і попередженням у журнал застосунку. Ідемпотентно; кілька реплік Web
/// серіалізуються advisory-замком.
/// </summary>
public sealed class PsychBootstrap(
    IServiceProvider services, IConfiguration configuration, PsychAvailability availability, ILogger<PsychBootstrap> log)
{
    public const string Section = "Psychology:BootstrapLeads";
    public const string DefaultName = "Головний психолог";
    private static readonly SemaphoreSlim Serial = new(1, 1);

    public async Task<int> Run(CancellationToken ct)
    {
        await Serial.WaitAsync(ct);
        try { return await RunCore(ct); }
        finally { Serial.Release(); }
    }

    private async Task<int> RunCore(CancellationToken ct)
    {
        var subjects = ReviewedConfiguration.GetArray(configuration, Section);
        var anySource = configuration.GetSection(Section).Get<string[]>()?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToArray() ?? [];
        if (anySource.Except(subjects).Any())
            log.LogWarning("Psychology:BootstrapLeads: значення не з JSON-файлів конфігурації (Key Vault, змінні середовища) проігноровано — лише PR у Hrm.Configuration");
        if (subjects.Count == 0) return 0;
        if (await availability.Problem(ct) is { } problem)
        {
            log.LogWarning("Bootstrap головних психологів відкладено: модуль недоступний ({Problem})", problem);
            return 0;
        }

        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<PsychDbContext>();
        var crypto = sp.GetRequiredService<PsychCrypto>();
        var roles = sp.GetRequiredService<IModuleRoleAssignments>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var assigned = new List<Guid>();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await StaffService.LockLeads(db, ct);
            if (await db.Staff.AnyAsync(s => s.Active && s.Kind == StaffKinds.Lead, ct)) return 0;
            foreach (var subject in subjects)
            {
                var userId = await roles.EnsureUser(subject, DefaultName, ct);
                var staff = await db.Staff.FirstOrDefaultAsync(s => s.UserId == userId, ct);
                if (staff is null)
                {
                    staff = new Staff(userId, StaffKinds.Lead, DefaultName, null);
                    db.Staff.Add(staff);
                }
                else staff.Activate(StaffKinds.Lead);
                db.AccessLog.Add(new PsychAccessLogEntry
                {
                    UserId = null, SubjectHash = crypto.SubjectHash(subject), StaffKind = PsychAccessLogger.SystemKind,
                    Action = AccessActions.Create, EntityType = AccessEntityTypes.Staff, EntityIds = [staff.Id], Reason = "bootstrap", OccurredAt = now
                });
                assigned.Add(userId);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        foreach (var userId in assigned)
        {
            await roles.Set(StaffService.Module, userId, StaffService.LeadRole, true, ct);
            await roles.Set(StaffService.Module, userId, StaffService.PsychologistRole, false, ct);
        }
        log.LogWarning("Bootstrap: у службі не було активного головного психолога — призначено з конфігурації: {Count}", assigned.Count);
        return assigned.Count;
    }
}
/// <summary>Web: після старту застосунку (міграції вже мають бути застосовані) повторює bootstrap, поки не вдасться.</summary>
public sealed class PsychBootstrapService(PsychBootstrap bootstrap, ILogger<PsychBootstrapService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") return;
        for (var attempt = 0; attempt < 30 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await bootstrap.Run(stoppingToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Bootstrap головних психологів не вдався ({Type}), повтор", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
            }
        }
    }
}
