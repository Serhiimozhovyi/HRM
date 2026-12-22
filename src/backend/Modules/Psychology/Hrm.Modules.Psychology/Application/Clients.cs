using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public sealed record ManualClientRequest(string FullName, string? Enterprise, string? Department, string? Position, string? Category, Guid? EnterpriseId);

/// <summary>
/// Клієнт у відповідях служби. <c>Code</c> — код клієнта (показ <c>П-0042</c>). Із тоглом <c>psych.names-on-demand</c> <c>FullName</c>,
/// <c>Department</c> і <c>Position</c> дорівнюють <c>null</c>: ім'я віддає окремий запит <c>readPsychClientName</c> після запису в журнал.
/// </summary>
public sealed record ClientView(
    Guid Id, string? FullName, string Category, string? Enterprise, string? Department, string? Position, string Source, Guid? EnterpriseId,
    long Code = 0);

/// <summary>Ім'я клієнта й знімок Org (окремий запит після запису в журнал доступу).</summary>
public sealed record PsychClientNameDto(string FullName, string? Enterprise, string? Department, string? Position);

/// <summary>Клієнти служби: прив'язка до користувача/особи Org лише через HMAC; ім'я, ідентичність і знімок Org — шифротекст.</summary>
public sealed class ClientService(
    PsychDbContext db, PsychCrypto crypto, IAccessDirectory access, IEmployeeDirectory org, TimeProvider time, IFeatureToggles toggles)
{
    public const string SourceOneC = "1c";
    public const string SourceManual = "manual";

    public Task<Client?> FindByUser(Guid userId, CancellationToken ct) =>
        db.Clients.FirstOrDefaultAsync(c => c.UserHash == crypto.UserHash(userId), ct);

    /// <summary>Клієнт-працівник за користувачем HRM; створюється при першому записі зі згодою (версія перевіряється викликачем).</summary>
    public async Task<Client> EnsureForUser(Guid userId, Guid? employeeId, int consentVersion, CancellationToken ct)
    {
        var existing = await FindByUser(userId, ct);
        var now = time.GetUtcNow();
        if (existing is not null)
        {
            if (existing.ConsentVersion < consentVersion)
            {
                existing.AcceptConsent(consentVersion, now, ConsentSources.SelfService);
                await db.SaveChangesAsync(ct);
            }
            return existing;
        }

        // Психолог міг раніше завести цього працівника за особою Org (звернення без запису): той самий клієнт, а не новий рядок —
        // інакше унікальний person_hash дав би 500 на кожен самозапис.
        if (employeeId is { } personId && await db.Clients.FirstOrDefaultAsync(c => c.PersonHash == crypto.PersonHash(personId), ct) is { } byPerson)
        {
            // Особа вже прив'язана до іншого облікового запису: не зливаємо чужі записи, просимо звернутись до психолога.
            if (byPerson.UserHash is not null)
                throw new AppException("client_conflict", "Не вдалося записатися: зверніться до психолога служби.", StatusCodes.Status409Conflict);
            byPerson.AttachUser(crypto.UserHash(userId), crypto.ProtectJson("client", byPerson.Id, "identity", new ClientIdentity(userId, personId)));
            if (byPerson.ConsentVersion < consentVersion || byPerson.ConsentSource != ConsentSources.SelfService)
                byPerson.AcceptConsent(consentVersion, now, ConsentSources.SelfService);
            await db.SaveChangesAsync(ct);
            return byPerson;
        }

        var name = (await access.GetUsers([userId], ct)).FirstOrDefault()?.Name ?? "Працівник";
        var card = employeeId is { } person ? await org.GetCard(person, ct) : null;
        var client = new Client(crypto.UserHash(userId), person_hash(employeeId), card?.EnterpriseId, ClientCategories.Employee, consentVersion, now, ConsentSources.SelfService);
        client.SetProtected(
            crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(userId, employeeId)),
            crypto.Protect("client", client.Id, "name", card?.FullName ?? name),
            crypto.ProtectJson("client", client.Id, "org", Snapshot(card)));
        db.Clients.Add(client);
        try
        {
            await db.SaveChangesAsync(ct);
            return client;
        }
        catch (Exception ex) when (PsychErrors.IsUnique(ex))
        {
            // Дві одночасні перші спроби одного користувача: другий бере вже створеного клієнта.
            db.Entry(client).State = EntityState.Detached;
            var winner = await FindByUser(userId, ct);
            if (winner is null) throw;
            return winner;
        }

        string? person_hash(Guid? id) => id is { } p ? crypto.PersonHash(p) : null;
    }

    /// <summary>Клієнт за особою Org (звернення без запису): згода усна, її фіксує психолог.</summary>
    /// <param name="save">false — клієнт лише додається в контекст і зберігається разом з дією викликача (одна транзакція).</param>
    public async Task<Client> EnsureForPerson(Guid personId, int consentVersion, CancellationToken ct, bool save = true)
    {
        var hash = crypto.PersonHash(personId);
        var existing = await db.Clients.FirstOrDefaultAsync(c => c.PersonHash == hash, ct);
        if (existing is not null) return existing;
        var card = await org.GetCard(personId, ct) ?? throw new NotFoundException("person_not_found", "Працівника в Org не знайдено.");
        var client = new Client(null, hash, card.EnterpriseId, ClientCategories.Employee, consentVersion, time.GetUtcNow(), ConsentSources.Psychologist);
        client.SetProtected(
            crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(null, personId)),
            crypto.Protect("client", client.Id, "name", card.FullName),
            crypto.ProtectJson("client", client.Id, "org", Snapshot(card)));
        db.Clients.Add(client);
        if (!save) return client;
        try
        {
            await db.SaveChangesAsync(ct);
            return client;
        }
        catch (Exception ex) when (PsychErrors.IsUnique(ex))
        {
            db.Entry(client).State = EntityState.Detached;
            return await db.Clients.FirstAsync(c => c.PersonHash == hash, ct);
        }
    }

    public async Task<Client> CreateManual(ManualClientRequest request, int consentVersion, CancellationToken ct, bool save = true)
    {
        var name = request.FullName?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 300) throw PsychErrors.Invalid("Вкажіть ПІБ (до 300 символів).");
        if (new[] { request.Enterprise, request.Department, request.Position }.Any(v => v?.Length > 300)) throw PsychErrors.Invalid("Підприємство, підрозділ і посада — до 300 символів.");
        var category = request.Category ?? ClientCategories.Employee;
        if (category is not (ClientCategories.Employee or ClientCategories.Veteran)) throw PsychErrors.Invalid("Категорія: employee або veteran.");
        var client = new Client(null, null, request.EnterpriseId, category, consentVersion, time.GetUtcNow(), ConsentSources.Psychologist);
        client.SetProtected(
            crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(null, null)),
            crypto.Protect("client", client.Id, "name", name),
            crypto.ProtectJson("client", client.Id, "org", new OrgSnapshot(request.Enterprise, request.Department, request.Position, SourceManual)));
        db.Clients.Add(client);
        if (save) await db.SaveChangesAsync(ct);
        return client;
    }

    /// <summary>Ім'я клієнта лише за окремою дією (тогл <c>psych.names-on-demand</c>); також звужує списки до власних записів психолога.</summary>
    public Task<bool> NamesOnDemand(CancellationToken ct) => toggles.IsEnabled(PsychologyModule.NamesOnDemand.Key, ct);

    /// <summary>
    /// Опис клієнта. <paramref name="hideName"/> — тогл <c>psych.names-on-demand</c>: ім'я, підрозділ і посада не розшифровуються взагалі
    /// (разом вони впізнають людину), лишається код. Виклик із <c>hideName = false</c> робить лише той, хто вже записав журнал доступу.
    /// </summary>
    public ClientView Describe(Client c, bool hideName = false)
    {
        var snapshot = crypto.UnprotectJson<OrgSnapshot>("client", c.Id, "org", c.OrgSnapshotProtected) ?? new OrgSnapshot(null, null, null, SourceManual);
        return hideName
            ? new ClientView(c.Id, null, c.Category, snapshot.Enterprise, null, null, snapshot.Source, c.EnterpriseId, c.Code)
            : new ClientView(c.Id, crypto.Unprotect("client", c.Id, "name", c.NameProtected), c.Category,
                snapshot.Enterprise, snapshot.Department, snapshot.Position, snapshot.Source, c.EnterpriseId, c.Code);
    }

    public PsychClientNameDto Name(Client c)
    {
        var snapshot = crypto.UnprotectJson<OrgSnapshot>("client", c.Id, "org", c.OrgSnapshotProtected) ?? new OrgSnapshot(null, null, null, SourceManual);
        return new PsychClientNameDto(crypto.Unprotect("client", c.Id, "name", c.NameProtected), snapshot.Enterprise, snapshot.Department, snapshot.Position);
    }

    public ClientIdentity Identity(Client c) =>
        crypto.UnprotectJson<ClientIdentity>("client", c.Id, "identity", c.IdentityProtected) ?? new ClientIdentity(null, null);

    private static OrgSnapshot Snapshot(EmployeeCard? card) =>
        card is null ? new OrgSnapshot(null, null, null, SourceManual) : new OrgSnapshot(card.EnterpriseName, card.DepartmentName, card.PositionName, SourceOneC);
}
