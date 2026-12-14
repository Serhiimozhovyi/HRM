using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Hrm.Platform.Security;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.CandidatePortal.Application;

/// <summary>
/// Ретенція (SDR-0001, п. 8): анкети заявок, закритих без найму (відмова або зняття), через Settings portal.retention-days
/// від дати закриття знеособлюються, документи видаляються фізично, листи з посиланням і кодом прибираються з черги
/// Notifications. Анкети активних і найнятих заявок не чіпаються ніколи. Запис в аудит (audit.change_log) без ПД:
/// значення полів [Sensitive] туди не потрапляють.
/// </summary>
internal sealed class PortalJobs(
    PortalDbContext db, ISettings settings, IFileStore files, IExternalEmailQueue emails, IApplicationDirectory applications,
    QuestionnaireCloser closer, IFieldProtector protector, TimeProvider time, ILogger<PortalJobs> logger) : IPortalJobs
{
    private const int Batch = 100;

    /// <summary>
    /// Шифрує значення полів Protected, що лежать відкритим текстом: поле стало Protected після запису (відомості про судимість,
    /// рішення Сергія, 2026-12-14, Q-285). Ідемпотентно: зашифроване не чіпається.
    /// </summary>
    public async Task<int> ProtectPlaintextFields(CancellationToken ct = default)
    {
        var total = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.Questionnaires.Where(q => q.PurgedAt == null);
            if (after is { } last) query = query.Where(q => q.Id.CompareTo(last) > 0);
            var batch = await query.OrderBy(q => q.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            after = batch[^1].Id;
            foreach (var questionnaire in batch)
                if (QuestionnaireData.ProtectPlaintext(QuestionnaireTemplate.For(questionnaire.TemplateVersion), QuestionnaireData.Parse(questionnaire.DataJson), protector, questionnaire.Id) is { } data)
                {
                    questionnaire.ReplaceStoredData(data.ToJsonString());
                    total++;
                }
            await db.SaveChangesAsync(ct);
        }
        if (total > 0) logger.LogInformation("Зашифровано відкриті поля анкет: {Count}", total);
        return total;
    }

    public async Task<int> PurgeExpired(CancellationToken ct = default)
    {
        var days = await settings.Get(PortalSettings.RetentionDays, PortalSettings.DefaultRetentionDays, ct);
        var now = time.GetUtcNow();
        var threshold = now.AddDays(-Math.Max(1, days));
        await Reconcile(threshold, now, ct);

        var total = 0;
        var skipped = new List<Guid>();
        while (true)
        {
            var batch = await db.Questionnaires
                .Where(q => q.PurgedAt == null && q.HiredAt == null && q.ClosedAt != null && q.ClosedAt < threshold && !skipped.Contains(q.Id))
                .OrderBy(q => q.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var questionnaire in batch)
            {
                // Остання перевірка в джерелі: заявку, яка активна чи найнята, не видаляємо за жодних умов.
                var application = await applications.Get(questionnaire.ApplicationId, ct);
                if (application is not null && application.Status is ApplicationStatuses.Active or ApplicationStatuses.Hired)
                {
                    if (application.Status == ApplicationStatuses.Hired) questionnaire.RegisterHired(now);
                    logger.LogWarning("Анкету {Id} не знеособлено: заявка має статус {Status}", questionnaire.Id, application.Status);
                    await db.SaveChangesAsync(ct);
                    skipped.Add(questionnaire.Id);
                    continue;
                }
                await Purge(questionnaire, now, ct);
                total++;
            }
        }
        await ClearStaleSecrets(now, ct);
        if (total > 0) logger.LogInformation("Знеособлено анкет кандидатів: {Count}", total);
        return total;
    }

    /// <summary>
    /// Страховка від пропущеної події (анкету створено після відмови, збій доставки): анкети без дати закриття, старші за
    /// строк, звіряються з Recruiting. Закрита заявка отримує дату закриття «зараз» — відлік строку починається з неї.
    /// </summary>
    private async Task Reconcile(DateTimeOffset threshold, DateTimeOffset now, CancellationToken ct)
    {
        var seen = new List<Guid>();
        while (true)
        {
            var batch = await db.Questionnaires
                .Where(q => q.PurgedAt == null && q.HiredAt == null && q.ClosedAt == null && q.CreatedAt < threshold && !seen.Contains(q.Id))
                .OrderBy(q => q.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) return;
            seen.AddRange(batch.Select(q => q.Id));
            foreach (var questionnaire in batch)
            {
                var application = await applications.Get(questionnaire.ApplicationId, ct);
                if (application?.Status == ApplicationStatuses.Hired) questionnaire.RegisterHired(now);
                else if (application is null || application.Status is ApplicationStatuses.Rejected or ApplicationStatuses.Withdrawn)
                    await closer.Close(questionnaire, now, ct);
            }
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task Purge(Questionnaire questionnaire, DateTimeOffset now, CancellationToken ct)
    {
        var documents = await db.Documents.Where(d => d.QuestionnaireId == questionnaire.Id).ToListAsync(ct);
        // Файл (об'єкт сховища, потім метадані) видаляється першим: збій лишає анкету не знеособленою, і наступна доба повторить.
        foreach (var document in documents) await files.Delete(document.FileId, ct);
        db.Documents.RemoveRange(documents);

        var links = await db.FormLinks.Where(l => l.QuestionnaireId == questionnaire.Id).ToListAsync(ct);
        var linkIds = links.Select(l => l.Id).ToList();
        foreach (var link in links) link.Revoke(now);
        db.Sessions.RemoveRange(await db.Sessions.Where(s => linkIds.Contains(s.FormLinkId)).ToListAsync(ct));
        db.Otps.RemoveRange(await db.Otps.Where(o => linkIds.Contains(o.FormLinkId)).ToListAsync(ct));
        var outgoing = await db.OutgoingEmails.Where(e => linkIds.Contains(e.FormLinkId)).ToListAsync(ct);
        foreach (var email in outgoing) email.DiscardSecret();
        // Листи кандидату (адреса, ПІБ, тема) — з черги Notifications; повторний виклик після збою нічого не ламає.
        await emails.Forget(outgoing.Select(e => e.DedupeKey).ToList(), ct);

        questionnaire.Purge(now);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Листи, які не дійшли до черги за добу, не тримають секрет (код чи токен) зашифрованим безстроково.</summary>
    private async Task ClearStaleSecrets(DateTimeOffset now, CancellationToken ct)
    {
        var limit = now.AddDays(-1);
        var stale = await db.OutgoingEmails.Where(e => e.SecretProtected != null && e.CreatedAt < limit).ToListAsync(ct);
        if (stale.Count == 0) return;
        foreach (var email in stale) email.DiscardSecret();
        await db.SaveChangesAsync(ct);
    }
}
