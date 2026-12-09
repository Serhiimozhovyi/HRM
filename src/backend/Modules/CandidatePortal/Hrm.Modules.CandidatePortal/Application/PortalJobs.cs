using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Files.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.CandidatePortal.Application;

/// <summary>
/// Ретенція (SDR-0001, п. 8): анкети без найму, старші за Settings portal.retention-days, знеособлюються, документи
/// видаляються фізично. Запис в аудит (audit.change_log) без ПД: значення полів [Sensitive] туди не потрапляють.
/// </summary>
internal sealed class PortalJobs(
    PortalDbContext db, ISettings settings, IFileStore files, TimeProvider time, ILogger<PortalJobs> logger) : IPortalJobs
{
    private const int Batch = 100;

    public async Task<int> PurgeExpired(CancellationToken ct = default)
    {
        var days = await settings.Get(PortalSettings.RetentionDays, PortalSettings.DefaultRetentionDays, ct);
        var now = time.GetUtcNow();
        var threshold = now.AddDays(-Math.Max(1, days));
        var total = 0;
        while (true)
        {
            var batch = await db.Questionnaires
                .Where(q => q.PurgedAt == null && q.HiredAt == null && q.CreatedAt < threshold)
                .OrderBy(q => q.CreatedAt).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var questionnaire in batch)
            {
                await Purge(questionnaire, now, ct);
                total++;
            }
        }
        await ClearStaleSecrets(now, ct);
        if (total > 0) logger.LogInformation("Знеособлено анкет кандидатів: {Count}", total);
        return total;
    }

    private async Task Purge(Questionnaire questionnaire, DateTimeOffset now, CancellationToken ct)
    {
        var documents = await db.Documents.Where(d => d.QuestionnaireId == questionnaire.Id).ToListAsync(ct);
        // Файл у сховищі видаляється першим: збій лишає анкету не знеособленою, і наступна доба повторить.
        foreach (var document in documents) await files.Delete(document.FileId, ct);
        db.Documents.RemoveRange(documents);

        var links = await db.FormLinks.Where(l => l.QuestionnaireId == questionnaire.Id).ToListAsync(ct);
        var linkIds = links.Select(l => l.Id).ToList();
        foreach (var link in links) link.Revoke(now);
        db.Sessions.RemoveRange(await db.Sessions.Where(s => linkIds.Contains(s.FormLinkId)).ToListAsync(ct));
        db.Otps.RemoveRange(await db.Otps.Where(o => linkIds.Contains(o.FormLinkId)).ToListAsync(ct));
        foreach (var email in await db.OutgoingEmails.Where(e => linkIds.Contains(e.FormLinkId) && e.SecretProtected != null).ToListAsync(ct))
            email.DiscardSecret();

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
