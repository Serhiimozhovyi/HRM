using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.HrAdmin.Application;

internal static class DecisionRules
{
    /// <summary>Актуальний запуск запиту з рушія: тип рушія міг змінитися (fallback на ручний режим).</summary>
    public static async Task<ProcessRunInfo?> Run(IProcessEngine engine, HrRequest r, CancellationToken ct) =>
        r.ProcessRunId is { } id ? (await engine.Get([id], ct)).FirstOrDefault() : null;

    /// <summary>
    /// Зберігає; паралельна зміна (наприклад, результат уже застосувала подія) не помилка: повертає false. Так само дубль кадрової події з цього запиту
    /// (<see cref="IsHrEventDuplicate"/>): паралельне застосування результату вставило подію першим, а вставка події йде раніше за оновлення запиту.
    /// </summary>
    public static async Task<bool> TrySave(HrAdminDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || IsHrEventDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Унікальний <c>source_ref</c> кадрової події: подію з цього запиту вже відкрив паралельний шлях (рішення, подія рушія, звірка, наздоганяння).</summary>
    public static bool IsHrEventDuplicate(Exception ex) =>
        ex is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: HrEventSourceRefIndex } };

    public const string HrEventSourceRefIndex = "ix_hr_event_source_ref";
}

// ---- Взяти в роботу ----

public sealed record ClaimRequestCommand(Guid Id) : ICommand<HrRequestCardDto>;

internal sealed class ClaimRequestHandler(
    HrAdminDbContext db, RequestAccess access, RequestViews views, IProcessEngine engine, IManualApprovals manual, TimeProvider time)
    : ICommandHandler<ClaimRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(ClaimRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        var allowed = s.IsHr(r) && ((r.Status == HrRequestStatuses.InApproval && (s.CanDecide(r) || s.CanHandle(r))) || (r.Status == HrRequestStatuses.Approved && s.CanHandle(r) && r.Handover != RequestHandovers.HrEvent));
        if (!allowed)
        {
            if (!s.IsHr(r)) throw new ForbiddenException();
            throw new AppException("invalid_status", "Узяти в роботу можна запит на погодженні чи погоджений до виконання (не переданий у кадрову подію).", 409);
        }
        if (r.HandlerUserId == s.Me) return await views.Card(r, s, ct);

        if (r.Status == HrRequestStatuses.InApproval)
        {
            var run = await DecisionRules.Run(engine, r, ct);
            // Ручний рушій: «взяти» фіксується й у запуску (там перевіряється область і конфлікт із іншим кадровиком).
            if (run is { Engine: ProcessEngines.Manual, Status: ProcessRunStatuses.Running } && s.CanDecide(r)) await manual.Claim(run.RunId, ct);
        }
        var from = r.Status;
        r.Claim(s.Me);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Claimed, from, from, s.Me, time.GetUtcNow()));
        db.Touch(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));
        return await views.Card(r, s, ct);
    }
}

// ---- Рішення ----

public sealed record DecideRequestCommand(Guid Id, bool Approve, string? Comment) : ICommand<HrRequestCardDto>;

/// <summary>
/// Рішення ручного рушія: <see cref="IManualApprovals.Decide"/> у Processes, потім результат застосовується до запиту
/// (<see cref="RequestWorkflow.Apply"/>). Збій між двома збереженнями довершує подія <c>processes.completed</c> чи джоба.
/// </summary>
internal sealed class DecideRequestHandler(
    HrAdminDbContext db, RequestAccess access, RequestViews views, RequestWorkflow workflow, IProcessEngine engine, IManualApprovals manual,
    RequestAvailability availability, TimeProvider time)
    : ICommandHandler<DecideRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(DecideRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        // Принцип чотирьох очей: власний запит вирішувати не можна (так само відповідає ручний рушій Processes).
        if (s.IsInitiator(r)) throw new AppException("self_approval", "Власний запит вирішувати не можна: це має зробити інша людина.", 409);
        if (!s.IsHr(r) || !s.CanDecide(r)) throw new ForbiddenException();
        if (r.Status != HrRequestStatuses.InApproval || r.ProcessRunId is null)
            throw new AppException("invalid_status", "Рішення приймається лише по запиту на погодженні.", 409);
        var comment = command.Comment?.Trim();
        if (comment is { Length: > 2000 }) throw new AppException("comment_too_long", "Коментар не довший за 2000 символів.", 400);
        if (!command.Approve && string.IsNullOrEmpty(comment)) throw new AppException("comment_required", "Відхилення потребує коментаря.");

        var run = await DecisionRules.Run(engine, r, ct);
        if (run is null || run.Engine != ProcessEngines.Manual)
            throw new AppException("external_process", "Запит погоджується в AI BPMS: рішення приймається там.", 409);
        // Крок C&B (БВ-2): переведення з новим окладом погоджують після його перевірки; відхилити можна без неї.
        if (command.Approve && r.PayReview is not null && await availability.PayReviewOn(ct) && r.ApprovalProblem(s.Me) is { } problem) throw problem;
        // Погоджене звільнення одразу стає справою в Onboarding: без процесу звільнення погодження не приймаємо (запуск лишається відкритим).
        var type = s.Types[r.TypeCode];
        if (await workflow.ApprovalBlocked(type, command.Approve ? ProcessOutcomes.Approved : ProcessOutcomes.Rejected, ct)) throw RequestWorkflow.OffboardingUnavailable();

        // Усе асинхронне (тогли, налаштування, Org) — до рішення: після Decide запуск уже завершено, і збій тут лишив би запит без результату до звірки.
        var toDevelopment = await workflow.HandoverOn(type, ct);
        var seed = command.Approve ? await workflow.HrEventOn(r, type, ProcessOutcomes.Approved, ct) : null;
        var result = await manual.Decide(run.RunId, command.Approve, comment, ct);
        var outcome = result.Outcome ?? (command.Approve ? ProcessOutcomes.Approved : ProcessOutcomes.Rejected);
        if (workflow.Apply(r, type, outcome, s.Me, result.DecidedAt ?? time.GetUtcNow(), comment, run.RunId, toDevelopment,
                outcome == ProcessOutcomes.Approved ? seed : null))
        {
            db.Touch(r);
            if (!await DecisionRules.TrySave(db, ct)) (r, s) = await access.Load(command.Id, ct);
        }
        return await views.Card(r, s, ct);
    }
}

// ---- Перевірка окладу C&B ----

public sealed record ReviewRequestPayCommand(Guid Id, bool Confirm, string? Comment) : ICommand<HrRequestCardDto>;

/// <summary>
/// Крок C&amp;B (БВ-2): підтвердити новий оклад переведення чи не погодитися з ним (коментар обов'язковий, шифр, ініціатор його не бачить).
/// Самого рішення по запиту не змінює: його потім приймає інша людина.
/// </summary>
internal sealed class ReviewRequestPayHandler(
    HrAdminDbContext db, RequestAccess access, RequestViews views, RequestCrypto crypto, RequestAvailability availability, TimeProvider time)
    : ICommandHandler<ReviewRequestPayCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(ReviewRequestPayCommand command, CancellationToken ct)
    {
        if (!await availability.PayReviewOn(ct)) throw RequestAccess.NotFound();
        var (r, s) = await access.Load(command.Id, ct);
        if (s.IsInitiator(r)) throw new AppException("self_approval", "Власний запит перевіряти не можна: це має зробити інша людина.", 409);
        if (!s.IsHr(r) || !s.PayReview.Allows(r.DepartmentId)) throw new ForbiddenException();
        var comment = command.Comment?.Trim();
        if (comment is { Length: > 2000 }) throw new AppException("comment_too_long", "Коментар не довший за 2000 символів.", 400);
        if (!command.Confirm && string.IsNullOrEmpty(comment)) throw new AppException("comment_required", "Поясніть, чому оклад не погоджено.");
        var now = time.GetUtcNow();
        r.ReviewPay(command.Confirm, s.Me, now, crypto.Protect(r.Id, "pay_review_comment", comment));
        db.Events.Add(new HrRequestEvent(r.Id, command.Confirm ? RequestEventKinds.PayConfirmed : RequestEventKinds.PayDeclined, r.Status, r.Status, s.Me, now));
        db.Touch(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));
        return await views.Card(r, s, ct);
    }
}

// ---- Виконано ----

public sealed record DoneRequestCommand(Guid Id, string? Note, IReadOnlyList<Guid>? FileIds) : ICommand<HrRequestCardDto>;

internal sealed class DoneRequestHandler(
    HrAdminDbContext db, RequestAccess access, RequestViews views, RequestCrypto crypto, RequestAvailability availability, HrEventRequestLink hrEvents, TimeProvider time)
    : ICommandHandler<DoneRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(DoneRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        if (!s.IsHr(r) || !s.CanHandle(r)) throw new ForbiddenException();
        if (r.Status != HrRequestStatuses.Approved) throw new AppException("invalid_status", "Виконаним можна позначити лише погоджений запит.", 409);
        // Запит веде кадрова подія: «Виконано» поставить подія. Вимкнули тогли — ручне «Виконано» знову працює (TDD «Розгортання і відкат»).
        if (r.Handover == RequestHandovers.HrEvent && await availability.HrEventsOn(ct))
            throw new AppException("use_hr_event", "Запит виконує кадрова подія: він стане виконаним, коли подію буде завершено.", 409);
        var note = command.Note?.Trim();
        if (note is { Length: > 2000 }) throw new AppException("note_too_long", "Примітка не довша за 2000 символів.", 400);
        var now = time.GetUtcNow();
        if (command.FileIds is { Count: > 0 } ids)
        {
            // Файли, зазначені у «Виконано» (наказ тощо), стають файлами виконання.
            var distinct = ids.Distinct().ToList();
            var own = await db.Files.Where(f => f.RequestId == r.Id && distinct.Contains(f.FileId)).ToListAsync(ct);
            if (own.Count != distinct.Count) throw new AppException("file_not_found", "Файл не належить цьому запиту.", 422);
            foreach (var f in own.Where(f => f.Kind != RequestFileKinds.Fulfilment))
            {
                f.MarkFulfilment();
                db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.FileAdded, null, null, s.Me, now, new { kind = RequestFileKinds.Fulfilment, retagged = true }));
            }
        }
        // Тогли вимкнено, запит закрито вручну: жива подія з нього до наказу в 1С скасовується (код request_done); з наказом — лишається довести вручну.
        await hrEvents.OnRequestDone(r, s.Me, ct);
        r.MarkDone(s.Me, now, crypto.Protect(r.Id, "done_note", note));
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Done, HrRequestStatuses.Approved, HrRequestStatuses.Done, s.Me, now));
        db.Touch(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));
        return await views.Card(r, s, ct);
    }
}

// ---- Скасування ----

public sealed record CancelRequestCommand(Guid Id, string? Reason) : ICommand<HrRequestCardDto>;

/// <summary>
/// Ініціатор скасовує до рішення; кадровик області — погоджений запит (причина обов'язкова). Збереження, потім <see cref="IProcessEngine.Cancel"/>
/// (збій довершує <c>hr-requests-sync</c>).
/// </summary>
internal sealed class CancelRequestHandler(
    HrAdminDbContext db, RequestAccess access, RequestViews views, RequestCrypto crypto, RequestWorkflow workflow, HrEventRequestLink hrEvents, TimeProvider time)
    : ICommandHandler<CancelRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(CancelRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        var byInitiator = s.IsInitiator(r);
        var reason = command.Reason?.Trim();
        if (reason is { Length: > 2000 }) throw new AppException("reason_too_long", "Причина не довша за 2000 символів.", 400);
        if (byInitiator)
        {
            if (r.Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval))
                throw new AppException("invalid_status", "Скасувати можна запит до рішення.", 409);
        }
        else
        {
            if (!s.IsHr(r) || !s.CanHandle(r)) throw new ForbiddenException();
            if (r.Status != HrRequestStatuses.Approved) throw new AppException("invalid_status", "Кадровик скасовує лише погоджений запит.", 409);
            if (string.IsNullOrEmpty(reason)) throw new AppException("reason_required", "Вкажіть причину скасування.");
        }
        var from = r.Status;
        var now = time.GetUtcNow();
        // Подія з цього запиту скасовується в тій самій транзакції; наказ уже в 1С — 409 hr_event_registered (до змін запиту).
        await hrEvents.OnRequestCancelled(r, s.Me, ct);
        r.Cancel(s.Me, now, byInitiator, crypto.Protect(r.Id, "cancel_reason", reason));
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Cancelled, from, HrRequestStatuses.Cancelled, s.Me, now, new { byInitiator }));
        db.Touch(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));

        // Запуск, який створюється саме зараз (надсилання паралельно), скасує той, хто його створив (StartProcess), або hr-requests-sync.
        if (r.ProcessRunId is { } runId) await workflow.CancelRun(r.Id, runId, ct);
        return await views.Card(r, s, ct);
    }
}

// ---- Коментарі ----

public sealed record CommentRequestCommand(Guid Id, string? Kind, string? Body, bool Internal) : ICommand<HrRequestCardDto>;

internal sealed class CommentRequestHandler(HrAdminDbContext db, RequestAccess access, RequestViews views, RequestCrypto crypto, TimeProvider time)
    : ICommandHandler<CommentRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(CommentRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        var initiator = s.IsInitiator(r);
        if (!initiator && !s.IsHr(r)) throw new ForbiddenException();
        var body = command.Body?.Trim();
        if (string.IsNullOrEmpty(body) || body.Length > 2000) throw new AppException("invalid_comment", "Коментар обов'язковий, до 2000 символів.", 400);
        var kind = command.Kind ?? (initiator ? CommentKinds.Answer : CommentKinds.Question);
        if (!CommentKinds.All.Contains(kind)) throw new AppException("invalid_comment_kind", "Вид коментаря має бути question, answer або note.", 400);
        // Ініціатор лише відповідає; кадровик ставить питання (видиме ініціатору) чи веде внутрішню нотатку.
        if (initiator ? kind != CommentKinds.Answer : kind == CommentKinds.Answer)
            throw new AppException("invalid_comment_kind", initiator ? "Ініціатор може лише відповісти." : "Кадровик ставить питання або веде нотатку.", 409);
        // Внутрішня лише нотатка, і нотатка завжди внутрішня: прапорець клієнта не може розходитися з видом.
        if (command.Internal != (kind == CommentKinds.Note))
            throw new AppException("invalid_comment_internal", "Внутрішньою може бути лише нотатка (kind = note), і нотатка завжди внутрішня.", 400);
        if (!r.IsOpen) throw new AppException("invalid_status", "Закритий запит не коментується.", 409);
        if (initiator && r.Awaiting != RequestAwaiting.Initiator)
            throw new AppException("not_awaiting_answer", "Відповісти можна, коли HR поставив питання.", 409);

        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7();
        var isInternal = kind == CommentKinds.Note;
        db.Comments.Add(new HrRequestComment(id, r.Id, s.Me, kind, isInternal, crypto.ProtectComment(id, body)));
        r.Commented(kind);
        if (kind != CommentKinds.Note)
            db.Events.Add(new HrRequestEvent(r.Id, kind == CommentKinds.Question ? RequestEventKinds.Question : RequestEventKinds.Answer, r.Status, r.Status, s.Me, now));
        db.Touch(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));
        return await views.Card(r, s, ct);
    }
}
