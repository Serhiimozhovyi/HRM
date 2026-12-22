using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Psychology.Application;

/// <summary>
/// Реалізація порту висновку для карти найму (ADR-0024, TDD «Психологія, зріз 2», PR 2): єдиний вихід даних карток кандидатів зі схеми <c>psych</c>.
/// Назовні — лише передана картка заявки (за <c>application_hash</c>): код найсуворішого висновку переданих процедур, вид, дати, редакція, прийняття відповідальності й, за тоглом
/// <c>psych.assessments.adaptation-notes</c>, рекомендації. Кожна відповідь, що залежить від висновку, пише рядок <c>psych.access_log</c>
/// (<c>staff_kind = recruiting</c>, id користувача й IP) до віддачі даних; збій журналу — <c>unavailable</c>. Тогли <c>psych</c> і
/// <c>psych.assessments</c> порт не вимикають. Без <c>ConnectionStrings:HrmPsych</c> (модуль не розгорнуто) — <c>null</c>.
/// </summary>
internal sealed class PsychConclusionSource(
    IConfiguration configuration, PsychAvailability availability, PsychDbContext db, PsychCrypto crypto, PsychAccessLogger log,
    IFeatureToggles toggles, ICurrentUser user, TimeProvider time, ILogger<PsychConclusionSource> logger)
    : IPsychAssessmentStatusSource
{
    public const string ConnectionStringName = "HrmPsych";
    private const string Table = AssessmentService.Table;
    private const int Attempts = 2;

    /// <summary>Модуль розгорнуто в цьому середовищі: задано рядок підключення ролі hrm_psych.</summary>
    private bool Deployed => !string.IsNullOrWhiteSpace(configuration.GetConnectionString(ConnectionStringName));

    public async Task<PsychHiringConclusion?> Get(Guid applicationId, CancellationToken ct = default)
    {
        if (!Deployed) return null;
        if (await availability.Problem(ct) is not null) return PsychHiringConclusion.Unavailable;
        db.ExternalActor = true;
        try
        {
            var cards = await Finals(applicationId, ct);
            if (cards.Count == 0) return PsychHiringConclusion.None;
            // Fail-closed: рядок view_status зберігається до розшифрування рекомендацій і до відповіді.
            await log.Write(PsychAccessLogger.RecruitingKind, AccessActions.ViewStatus, AccessEntityTypes.Assessment, cards.Select(c => c.Id), ct);
            return await Build(cards, ct);
        }
        catch (Exception ex) when (Infrastructure(ex))
        {
            db.ChangeTracker.Clear();
            Warn(ex, nameof(Get));
            return PsychHiringConclusion.Unavailable;
        }
    }

    public async Task<PsychFinalPresence?> HasFinal(Guid applicationId, CancellationToken ct = default)
    {
        if (!Deployed) return null;
        if (await availability.Problem(ct) is not null) return PsychFinalPresence.Unavailable;
        try
        {
            // Без журналу: лише факт переданої картки, без висновку (факт психолога й так видно з історії етапу psych_check).
            var hash = crypto.ApplicationHash(applicationId);
            return await db.Assessments.AsNoTracking().AnyAsync(a => a.ApplicationHash == hash && a.Status == AssessmentStatuses.Final, ct)
                ? PsychFinalPresence.Present
                : PsychFinalPresence.None;
        }
        catch (Exception ex) when (Infrastructure(ex))
        {
            Warn(ex, nameof(HasFinal));
            return PsychFinalPresence.Unavailable;
        }
    }

    public async Task<PsychTransitionVerdict?> CheckTransition(Guid applicationId, CancellationToken ct = default)
    {
        if (!Deployed) return null;
        if (await availability.Problem(ct) is not null) return PsychTransitionVerdict.Unavailable;
        db.ExternalActor = true;
        try
        {
            var cards = await Finals(applicationId, ct);
            if (cards.Count == 0) return PsychTransitionVerdict.Allowed;
            // Fail-closed: transition_check однаково для дозволеного й заблокованого переходу, до відповіді.
            await log.Write(PsychAccessLogger.RecruitingKind, AccessActions.TransitionCheck, AccessEntityTypes.Assessment, cards.Select(c => c.Id), ct);
            return cards.Any(Blocks) ? PsychTransitionVerdict.ResponsibilityRequired : PsychTransitionVerdict.Allowed;
        }
        catch (Exception ex) when (Infrastructure(ex))
        {
            db.ChangeTracker.Clear();
            Warn(ex, nameof(CheckTransition));
            return PsychTransitionVerdict.Unavailable;
        }
    }

    public async Task<PsychHiringConclusion> AcceptResponsibility(Guid applicationId, Guid assessmentId, int revision, CancellationToken ct = default)
    {
        if (!Deployed) throw PsychErrors.NotFound();
        if (await availability.Problem(ct) is not null) throw StatusUnavailable();
        var userId = user.UserId ?? throw PsychErrors.NotFound();
        db.ExternalActor = true;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await Accept(applicationId, assessmentId, revision, userId, ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Паралельна зміна рядка між читанням і записом (amend психолога чи інше прийняття): читаємо заново. Нова редакція дасть 409
                // psych_conclusion_changed, а прийняття тієї самої редакції кимось іншим — повтор без змін.
                db.ChangeTracker.Clear();
                if (attempt >= Attempts)
                {
                    var current = await db.Assessments.AsNoTracking().Where(a => a.Id == assessmentId).Select(a => (int?)a.Revision).FirstOrDefaultAsync(ct);
                    // Конфлікт виникає лише після перевірок Accept (картка цієї заявки, передана), а відповідь розкриває поточну редакцію.
                    if (current is not null) await ShownInError(assessmentId, ct);
                    throw Changed(current ?? revision);
                }
            }
            catch (Exception ex) when (Infrastructure(ex))
            {
                db.ChangeTracker.Clear();
                Warn(ex, nameof(AcceptResponsibility));
                throw StatusUnavailable();
            }
        }
    }

    private async Task<PsychHiringConclusion> Accept(Guid applicationId, Guid assessmentId, int revision, Guid userId, CancellationToken ct)
    {
        var hash = crypto.ApplicationHash(applicationId);
        var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == assessmentId, ct);
        // Чернетка, ручна картка, картка іншої заявки й відсутня — той самий 404.
        if (card is null || !card.IsFinal || card.ApplicationHash != hash) throw PsychErrors.NotFound();
        if (card.Conclusion != AssessmentConclusions.Conditional)
        {
            await ShownInError(card.Id, ct);
            throw new AppException(PsychConclusionErrors.NotConditional, "Висновок не «умовно рекомендовано»: прийняття відповідальності не потрібне.");
        }
        if (card.Revision != revision)
        {
            await ShownInError(card.Id, ct);
            throw Changed(card.Revision);
        }

        var cards = new List<Assessment> { card };
        // Повтор з тією самою парою (картка, редакція) нічого не змінює: лише показ (view_status), без нового рядка прийняття.
        if (card.ResponsibilityRevision != revision)
        {
            card.AcceptResponsibility(userId, revision, time.GetUtcNow());
            log.Add(PsychAccessLogger.RecruitingKind, AccessActions.AcceptResponsibility, AccessEntityTypes.Assessment, [card.Id]);
        }
        // Відповідь містить висновок картки: показ пишеться в журнал тією самою транзакцією, до відповіді.
        log.Add(PsychAccessLogger.RecruitingKind, AccessActions.ViewStatus, AccessEntityTypes.Assessment, cards.Select(c => c.Id));
        await db.SaveChangesAsync(ct);
        try
        {
            return await Build(cards, ct);
        }
        catch (Exception ex) when (Infrastructure(ex))
        {
            // Прийняття вже збережено: збій після коміту (тогл, розшифрування) не робить його 500 чи 503 — карта покаже стан «недоступний»,
            // а повторне прийняття тієї самої редакції нічого не змінить.
            Warn(ex, nameof(AcceptResponsibility));
            return PsychHiringConclusion.Unavailable;
        }
    }

    /// <summary>
    /// Відмова 422 <c>psych_conclusion_not_conditional</c> чи 409 <c>psych_conclusion_changed</c> розкриває висновок або редакцію картки:
    /// рядок <c>view_status</c> зберігається окремим комітом до відмови (fail-closed: збій журналу — 503 замість відмови з даними).
    /// Картка в контексті не змінена, тож <c>SaveChanges</c> пише лише рядок журналу.
    /// </summary>
    private Task ShownInError(Guid assessmentId, CancellationToken ct) =>
        log.Write(PsychAccessLogger.RecruitingKind, AccessActions.ViewStatus, AccessEntityTypes.Assessment, [assessmentId], ct);

    /// <summary>Передані картки заявки (зв'язок — лише HMAC <c>psych-application</c>); чернетки й ручні картки назовні не видні.</summary>
    private async Task<List<Assessment>> Finals(Guid applicationId, CancellationToken ct)
    {
        var hash = crypto.ApplicationHash(applicationId);
        return await db.Assessments.AsNoTracking().Where(a => a.ApplicationHash == hash && a.Status == AssessmentStatuses.Final).ToListAsync(ct);
    }

    /// <summary>Блокує перехід: «умовно» без прийнятої відповідальності за поточну редакцію.</summary>
    private static bool Blocks(Assessment card) => card.Conclusion == AssessmentConclusions.Conditional && !card.ResponsibilityCurrent;

    /// <summary>Відповідь для карти найму; викликає лише той, хто вже записав журнал у цьому запиті.</summary>
    private async Task<PsychHiringConclusion> Build(IReadOnlyList<Assessment> cards, CancellationToken ct)
    {
        var notes = await toggles.IsEnabled(PsychologyModule.AdaptationNotes.Key, ct);
        var items = cards.Select(c =>
        {
            // Вид і дата — процедури, що визначила висновок картки (Q-313): інакше суворіший висновок підписувався б чужою процедурою.
            var deciding = c.Deciding();
            return new PsychConclusionInfo(
                c.Id, c.Conclusion!, deciding.ActivityType, deciding.HeldOn, c.FinalizedAt!.Value, c.Revision, c.AmendedAt,
                c.ResponsibilityBy, c.ResponsibilityAt, c.ResponsibilityRevision, c.ResponsibilityCurrent, notes ? AdaptationNotes(c) : null);
        }).ToList();
        return new PsychHiringConclusion(PsychConclusionStates.Final, items);
    }

    /// <summary>Рекомендації переданих процедур картки, від ранішої; чернетки не виходять.</summary>
    private string? AdaptationNotes(Assessment card)
    {
        var texts = card.Procedures.Where(p => p.IsFinal).OrderBy(p => p.HeldOn).ThenBy(p => p.ActivityType, StringComparer.Ordinal)
            .Select(p => crypto.UnprotectOrNull(Table, p.Id, "adaptation_notes", p.AdaptationNotesProtected)).Where(t => !string.IsNullOrEmpty(t)).ToList();
        return texts.Count == 0 ? null : string.Join("\n\n", texts);
    }

    /// <summary>Збій інфраструктури (БД, журнал доступу, ключі): порт відповідає <c>unavailable</c>, а не 500.</summary>
    private static bool Infrastructure(Exception ex) =>
        ex is not OperationCanceledException && (ex is not AppException app || app.Code == PsychAccessLogger.Unavailable);

    private void Warn(Exception ex, string operation) =>
        // Лише тип і SqlState: тексти помилок БД можуть містити значення.
        logger.LogError("Psychology: порт висновку ({Operation}) недоступний: {Error} {SqlState}", operation, ex.GetType().Name,
            (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState);

    private static AppException StatusUnavailable() =>
        new(PsychConclusionErrors.StatusUnavailable, "Висновок психолога тимчасово недоступний. Спробуйте пізніше.", StatusCodes.Status503ServiceUnavailable);

    private static AppException Changed(int currentRevision) =>
        new(PsychConclusionErrors.Changed, "Висновок психолога змінено: перегляньте нову редакцію й прийміть відповідальність за неї.", StatusCodes.Status409Conflict,
            new Dictionary<string, object?> { ["currentRevision"] = currentRevision });
}
