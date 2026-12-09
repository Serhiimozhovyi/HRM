using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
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
        await log.Write(me.Kind, AccessActions.List, "staff", rows.Select(s => s.Id), ct);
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
        log.Add(me.Kind, AccessActions.Create, "staff", [staff.Id]);
        await db.SaveChangesAsync(ct);
        await SetRoles(request.UserId, request.Kind, ct);
        return ToDto(staff);
    }

    public async Task Deactivate(Guid staffId, CancellationToken ct)
    {
        var me = await gate.RequireLead(ct);
        var staff = await db.Staff.FirstOrDefaultAsync(s => s.Id == staffId, ct) ?? throw PsychErrors.NotFound();
        if (!staff.Active) return;
        if (staff.IsLead && await db.Staff.CountAsync(s => s.Active && s.Kind == StaffKinds.Lead, ct) <= 1)
            throw new AppException("last_lead", "Не можна деактивувати останнього головного психолога.", StatusCodes.Status409Conflict);
        staff.Deactivate(me.UserId, time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Update, "staff", [staff.Id]);
        await db.SaveChangesAsync(ct);
        await roles.Set(Module, staff.UserId, PsychologistRole, false, ct);
        await roles.Set(Module, staff.UserId, LeadRole, false, ct);
    }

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
        log.Add(me.Kind, AccessActions.Update, "staff", [staff.Id]);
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
/// Перший головний психолог із конфігурації (<c>Psychology:BootstrapLeads</c> — sub із Keycloak; зміна лише PR з рев'ю): створює
/// відсутні рядки staff і видає роль, з записом у <c>psych.change_log</c> і <c>psych.access_log</c>. Ідемпотентно.
/// </summary>
public sealed class PsychBootstrap(
    IServiceProvider services, IConfiguration configuration, PsychAvailability availability, ILogger<PsychBootstrap> log)
{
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
        var subjects = configuration.GetSection("Psychology:BootstrapLeads").Get<string[]>()?.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray() ?? [];
        if (subjects.Length == 0) return 0;
        if (await availability.Problem(ct) is { } problem)
        {
            log.LogWarning("Bootstrap головних психологів відкладено: модуль недоступний ({Problem})", problem);
            return 0;
        }

        var created = 0;
        foreach (var subject in subjects)
        {
            await using var scope = services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<PsychDbContext>();
            var roles = sp.GetRequiredService<IModuleRoleAssignments>();
            var userId = await roles.EnsureUser(subject, DefaultName, ct);
            var staff = await db.Staff.FirstOrDefaultAsync(s => s.UserId == userId, ct);
            if (staff is null)
            {
                staff = new Staff(userId, StaffKinds.Lead, DefaultName, null);
                db.Staff.Add(staff);
                db.AccessLog.Add(new PsychAccessLogEntry
                {
                    UserId = Guid.Empty, StaffKind = PsychAccessLogger.SystemKind, Action = AccessActions.Create, EntityType = "staff",
                    EntityIds = [staff.Id], Reason = "bootstrap", OccurredAt = sp.GetRequiredService<TimeProvider>().GetUtcNow()
                });
                await db.SaveChangesAsync(ct);
                created++;
            }
            if (staff.Active) await roles.Set(StaffService.Module, userId, StaffService.RoleOf(staff.Kind), true, ct);
        }
        if (created > 0) log.LogInformation("Bootstrap: створено головних психологів — {Count}", created);
        return created;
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
