using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;

namespace Hrm.Modules.Notifications.Application;

public static class OfferTemplateCodes
{
    public const string ApprovalRequested = "recruiting.offer.approval-requested";
    public const string Approved = "recruiting.offer.approved";
    public const string Returned = "recruiting.offer.returned";
    public const string Response = "recruiting.offer.response";
    public const string SalaryNeeded = "recruiting.offer.salary-needed";
}

/// <summary>
/// Сповіщення про офер (БВ-ОФ-5): посада, підрозділ і посилання — без ПІБ кандидата, окладу, умов і коментарів. Адресатів визначає Recruiting
/// (<see cref="IOfferNoticeDirectory"/>) за тими самими правилами, що й право на рішення.
/// </summary>
internal sealed class OfferNotifier(OnboardingNotifier notifier, IOfferNoticeDirectory directory, IFeatureToggles toggles)
{
    public async Task<OfferNotice?> Notice(Guid offerId, CancellationToken ct) =>
        await toggles.IsEnabled(RecruitingFeatureKeys.Offer, ct) ? await directory.Get(offerId, ct) : null;

    public async Task Send(IEnumerable<Guid> userIds, string code, OfferNotice n, CancellationToken ct, string? result = null) =>
        await notifier.Send(await notifier.Users(userIds.Select(id => (Guid?)id), ct), code, new Dictionary<string, string>
        {
            ["position"] = n.PositionName, ["department"] = n.DepartmentName, ["link"] = $"/recruiting/offers/{n.ApplicationId}",
            ["result"] = result ?? ""
        }, $"{code}:{n.OfferId}{(result is null ? "" : ":" + result)}", ct);
}

internal sealed class OfferSubmittedNotice(NotificationsDbContext db, OfferNotifier offers, IRealtimePublisher realtime) : IIntegrationEventHandler<OfferSubmitted>
{
    public async Task Handle(OfferSubmitted evt, CancellationToken ct)
    {
        if (await offers.Notice(evt.OfferId, ct) is { } n) await offers.Send(n.Approvers, OfferTemplateCodes.ApprovalRequested, n, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OfferDecidedNotice(NotificationsDbContext db, OfferNotifier offers, IRealtimePublisher realtime) : IIntegrationEventHandler<OfferDecided>
{
    private const string OfferApproved = "approved";

    public async Task Handle(OfferDecided evt, CancellationToken ct)
    {
        // ТЗ-Р 6.2: про погоджений і про повернутий офер дізнаються рекрутер і керівник; доопрацьовує рекрутер.
        // Запізніла доставка: погоджений офер могли вже скасувати, «можна надсилати» було б неправдою.
        if (await offers.Notice(evt.OfferId, ct) is { } n && (!evt.Approved || n.Status == OfferApproved))
            await offers.Send(n.Recruiters.Concat(n.Managers), evt.Approved ? OfferTemplateCodes.Approved : OfferTemplateCodes.Returned, n, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Лист кандидату з умовами (Q-302): суму підставляє сервер, тіло в черзі зашифроване й стирається після відправлення. Умови беруться в момент обробки:
/// скасований тим часом офер кандидату не йде. Скасування й відповідь прибирають і лист, що ще чекає в черзі (вимкнена пошта, повтори SMTP).
/// </summary>
internal sealed class OfferSentLetter(NotificationsDbContext db, IOfferLetterDirectory letters, ExternalEmailQueue queue, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OfferSent>, IIntegrationEventHandler<OfferCancelled>, IIntegrationEventHandler<OfferResponded>
{
    public async Task Handle(OfferSent evt, CancellationToken ct)
    {
        if (evt.LetterNumber > 0 && await toggles.IsEnabled(RecruitingFeatureKeys.Offer, ct) && await toggles.IsEnabled(RecruitingTemplateCodes.LettersToggle, ct)
            && await letters.Get(evt.OfferId, ct) is { } letter)
        {
            // Повторне надсилання заміняє лист, який ще не пішов (наприклад, на стару адресу).
            await queue.Withdraw(Prefix(evt.OfferId), ct);
            await queue.Stage(OfferLetter.Template, letter.Email, letter.Model, OfferLetter.Key(evt.OfferId, evt.LetterNumber), containsSecret: true, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }

    public Task Handle(OfferCancelled evt, CancellationToken ct) => Withdraw(evt.OfferId, ct);
    public Task Handle(OfferResponded evt, CancellationToken ct) => Withdraw(evt.OfferId, ct);

    private async Task Withdraw(Guid offerId, CancellationToken ct)
    {
        await queue.Withdraw(Prefix(offerId), ct);
        await InboxSaver.Save(db, realtime, ct);
    }

    private static string Prefix(Guid offerId) => $"{OfferLetter.Template}:{offerId}:";
}

/// <summary>Відповідь кандидата чи сплив строку — рекрутеру й керівнику вакансії; причини відмови в тексті немає.</summary>
internal sealed class OfferRespondedNotice(NotificationsDbContext db, OfferNotifier offers, IRealtimePublisher realtime) : IIntegrationEventHandler<OfferResponded>
{
    public async Task Handle(OfferResponded evt, CancellationToken ct)
    {
        // Застарілу подію (строк минув, але відповідь уже внесли) не показуємо.
        if (await offers.Notice(evt.OfferId, ct) is { } n && n.Status == evt.Response)
            await offers.Send(n.Recruiters.Concat(n.Managers), OfferTemplateCodes.Response, n, ct, evt.Response switch
            {
                "accepted" => "кандидат прийняв",
                "declined" => "кандидат відмовився",
                _ => "немає відповіді у строк"
            });
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Чернетка оферу без окладу: тим, хто вносить оклад у підрозділі вакансії. Без них офер не рухається, тому ще й лист.</summary>
internal sealed class OfferSalaryNeededNotice(NotificationsDbContext db, OfferNotifier offers, IAccessDirectory access, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OfferSalaryNeeded>
{
    private const string SalaryPermission = "recruiting.offer.salary";

    public async Task Handle(OfferSalaryNeeded evt, CancellationToken ct)
    {
        if (await offers.Notice(evt.OfferId, ct) is { } n)
            await offers.Send((await access.FindUsersByPermission(SalaryPermission, evt.DepartmentId, ct)).Select(u => u.UserId), OfferTemplateCodes.SalaryNeeded, n, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}
