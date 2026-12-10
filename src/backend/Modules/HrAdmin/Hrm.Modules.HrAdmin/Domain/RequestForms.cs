using System.Text.Json;
using Hrm.Modules.HrAdmin.Contracts;

namespace Hrm.Modules.HrAdmin.Domain;

public sealed record FormIssue(string Field, string Message);

// Поля форм кожного виду описано в коді (TDD, «Дані»): суми, відсотки й дати потребують кодової валідації. Форма серіалізується в JSON і
// шифрується цілком; версію форми записано в запиті (form_version).
public sealed record TransferForm(
    Guid? TargetDepartmentId, Guid? TargetPositionId, string? TargetPositionText, DateOnly? EffectiveDate, decimal? NewSalary, DateOnly? TemporaryUntil,
    string? Justification);

public sealed record SalaryChangeForm(decimal? NewSalary, DateOnly? EffectiveDate, string? Justification);

public sealed record AllowanceForm(string? Kind, decimal? Amount, decimal? Percent, DateOnly? PeriodFrom, DateOnly? PeriodTo, string? Justification);

public sealed record TrainingForm(string? Program, string? Provider, string? Format, DateOnly? DateFrom, DateOnly? DateTo, decimal? EstimatedCost, string? Goal);

public sealed record ReserveForm(Guid? TargetPositionId, string? TargetPositionText, string? Readiness, string? Justification);

public sealed record MentorForm(Guid? MentorPersonId, DateOnly? PeriodFrom, DateOnly? PeriodTo, string? Goal);

public sealed record DismissalForm(DateOnly? LastDay, string? Initiative, string? Comment);

public sealed record HrQuestionForm(string? Topic, string? Text);

/// <summary>Параметри валідації: «сьогодні» за Києвом і глибина заднього числа (Settings <c>hr-requests.backdate-days</c>).</summary>
public sealed record FormContext(DateOnly Today, int BackdateDays);

/// <summary>Форми видів: розбір, канонічний JSON, валідація й колонка «дата набрання чинності». Чисті функції (юніт-тести без БД).</summary>
public static class RequestForms
{
    public const decimal MaxAmount = 10_000_000m;
    public const int MaxText = 2000;
    public const int MaxPayloadBytes = 20_000;

    public static readonly IReadOnlyList<string> AllowanceKinds = ["combination", "extended_duties", "acting", "one_time_bonus", "other"];
    public static readonly IReadOnlyList<string> TrainingFormats = ["external", "internal", "online"];
    public static readonly IReadOnlyList<string> Readiness = ["ready_now", "one_year", "over_one_year"];
    public static readonly IReadOnlyList<string> Initiatives = ["employee", "employer", "mutual"];
    public static readonly IReadOnlyList<string> Topics = ["documents", "schedule", "org_structure", "consultation", "other"];

    /// <summary>Поля форм з id особи Org (канонічний JSON, camelCase): картка показує ім'я, а не id.</summary>
    public static readonly IReadOnlyList<string> PersonFields = ["mentorPersonId"];

    public static Type FormType(string typeCode) => typeCode switch
    {
        HrRequestTypes.Transfer => typeof(TransferForm),
        HrRequestTypes.SalaryChange => typeof(SalaryChangeForm),
        HrRequestTypes.Allowance => typeof(AllowanceForm),
        HrRequestTypes.Training => typeof(TrainingForm),
        HrRequestTypes.Reserve => typeof(ReserveForm),
        HrRequestTypes.Mentor => typeof(MentorForm),
        HrRequestTypes.Dismissal => typeof(DismissalForm),
        HrRequestTypes.HrQuestion => typeof(HrQuestionForm),
        _ => throw new ArgumentOutOfRangeException(nameof(typeCode), typeCode, "Невідомий вид запиту.")
    };

    /// <summary>Розбирає форму в тип виду (невідомі поля відкидаються). Null — форма не є об'єктом чи не відповідає типу полів.</summary>
    public static object? Parse(string typeCode, JsonElement form)
    {
        if (form.ValueKind != JsonValueKind.Object) return null;
        try
        {
            return form.Deserialize(FormType(typeCode), JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Canonical(object form) => JsonSerializer.Serialize(form, JsonSerializerOptions.Web);

    public static object? Parse(string typeCode, string json) => Parse(typeCode, JsonDocument.Parse(json).RootElement);

    /// <summary>Дата для колонки <c>effective_date</c> (маршрут і фільтри); null, якщо вид її не має.</summary>
    public static DateOnly? EffectiveDate(object form) => form switch
    {
        TransferForm f => f.EffectiveDate,
        SalaryChangeForm f => f.EffectiveDate,
        AllowanceForm f => f.PeriodFrom,
        TrainingForm f => f.DateFrom,
        MentorForm f => f.PeriodFrom,
        DismissalForm f => f.LastDay,
        _ => null
    };

    public static IReadOnlyList<FormIssue> Validate(object form, FormContext ctx)
    {
        var issues = new List<FormIssue>();
        switch (form)
        {
            case TransferForm f:
                if (f.TargetDepartmentId is null) issues.Add(new("targetDepartmentId", "Вкажіть цільовий підрозділ."));
                if (f.TargetPositionId is null && Blank(f.TargetPositionText)) issues.Add(new("targetPositionText", "Вкажіть цільову посаду."));
                Text(issues, "targetPositionText", f.TargetPositionText, false);
                BackdatedDate(issues, "effectiveDate", f.EffectiveDate, ctx);
                if (f.NewSalary is { } transferSalary) Money(issues, "newSalary", transferSalary);
                if (f.TemporaryUntil is { } until && f.EffectiveDate is { } start && until < start) issues.Add(new("temporaryUntil", "Дата «тимчасово до» не може бути раніше дати переведення."));
                Text(issues, "justification", f.Justification, true);
                break;
            case SalaryChangeForm f:
                if (f.NewSalary is null) issues.Add(new("newSalary", "Вкажіть новий оклад."));
                else Money(issues, "newSalary", f.NewSalary.Value);
                BackdatedDate(issues, "effectiveDate", f.EffectiveDate, ctx);
                Text(issues, "justification", f.Justification, true);
                break;
            case AllowanceForm f:
                if (f.Kind is null || !AllowanceKinds.Contains(f.Kind)) issues.Add(new("kind", "Оберіть вид доплати."));
                if ((f.Amount is null) == (f.Percent is null)) issues.Add(new("amount", "Вкажіть або суму, або відсоток окладу (одне з двох)."));
                if (f.Amount is { } amount) Money(issues, "amount", amount);
                if (f.Percent is { } percent && (percent <= 0 || percent > 100 || decimal.Round(percent, 2) != percent))
                    issues.Add(new("percent", "Відсоток має бути більшим за 0 і не більшим за 100 (до двох знаків)."));
                BackdatedDate(issues, "periodFrom", f.PeriodFrom, ctx);
                if (f.PeriodTo is { } to && f.PeriodFrom is { } from && to < from) issues.Add(new("periodTo", "Кінець періоду не може бути раніше початку."));
                Text(issues, "justification", f.Justification, true);
                break;
            case TrainingForm f:
                Text(issues, "program", f.Program, true, 300);
                Text(issues, "provider", f.Provider, false, 200);
                if (f.Format is null || !TrainingFormats.Contains(f.Format)) issues.Add(new("format", "Оберіть формат навчання."));
                if (f.DateFrom is null) issues.Add(new("dateFrom", "Вкажіть дату початку."));
                if (f.DateTo is { } trainingTo && f.DateFrom is { } trainingFrom && trainingTo < trainingFrom) issues.Add(new("dateTo", "Кінець не може бути раніше початку."));
                if (f.EstimatedCost is { } cost) Money(issues, "estimatedCost", cost);
                Text(issues, "goal", f.Goal, true);
                break;
            case ReserveForm f:
                if (f.TargetPositionId is null && Blank(f.TargetPositionText)) issues.Add(new("targetPositionText", "Вкажіть цільову посаду."));
                Text(issues, "targetPositionText", f.TargetPositionText, false);
                if (f.Readiness is null || !Readiness.Contains(f.Readiness)) issues.Add(new("readiness", "Оберіть готовність."));
                Text(issues, "justification", f.Justification, true);
                break;
            case MentorForm f:
                if (f.MentorPersonId is null) issues.Add(new("mentorPersonId", "Оберіть наставника."));
                if (f.PeriodFrom is null) issues.Add(new("periodFrom", "Вкажіть початок періоду."));
                if (f.PeriodTo is { } mentorTo && f.PeriodFrom is { } mentorFrom && mentorTo < mentorFrom) issues.Add(new("periodTo", "Кінець періоду не може бути раніше початку."));
                Text(issues, "goal", f.Goal, true);
                break;
            case DismissalForm f:
                if (f.LastDay is null) issues.Add(new("lastDay", "Вкажіть запланований останній день."));
                else if (f.LastDay.Value < ctx.Today) issues.Add(new("lastDay", "Останній день не може бути в минулому."));
                if (f.Initiative is null || !Initiatives.Contains(f.Initiative)) issues.Add(new("initiative", "Вкажіть ініціативу звільнення."));
                Text(issues, "comment", f.Comment, false);
                break;
            case HrQuestionForm f:
                if (f.Topic is null || !Topics.Contains(f.Topic)) issues.Add(new("topic", "Оберіть тему."));
                Text(issues, "text", f.Text, true);
                break;
            default:
                issues.Add(new("form", "Невідомий вид форми."));
                break;
        }
        return issues;
    }

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

    private static void Text(List<FormIssue> issues, string field, string? value, bool required, int max = MaxText)
    {
        if (Blank(value)) { if (required) issues.Add(new(field, "Поле обов'язкове.")); return; }
        if (value!.Trim().Length > max) issues.Add(new(field, $"Не більше {max} символів."));
    }

    /// <summary>Сума: більша за 0, не більша за 10 000 000, не більше двох знаків після коми.</summary>
    public static void Money(List<FormIssue> issues, string field, decimal value)
    {
        if (value <= 0 || value > MaxAmount) issues.Add(new(field, "Сума має бути більшою за 0 і не більшою за 10 000 000."));
        else if (decimal.Round(value, 2) != value) issues.Add(new(field, "Сума — не більше двох знаків після коми."));
    }

    private static void BackdatedDate(List<FormIssue> issues, string field, DateOnly? date, FormContext ctx)
    {
        if (date is null) { issues.Add(new(field, "Вкажіть дату.")); return; }
        if (date.Value < ctx.Today.AddDays(-Math.Max(0, ctx.BackdateDays)))
            issues.Add(new(field, $"Дата не може бути раніше ніж за {ctx.BackdateDays} днів у минулому."));
    }
}
