using Hrm.Platform.Domain;

namespace Hrm.Modules.Engagement.Domain;

public static class EnpsStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Closed = "closed";
}

/// <summary>Опитування eNPS. <see cref="RootDepartmentId"/> null — уся компанія. Поріг малих груп фіксується під час запуску.</summary>
public sealed class EnpsSurvey : Entity
{
    public const int TitleMax = 200;

    public string Title { get; private set; } = "";
    public Guid? RootDepartmentId { get; private set; }
    public DateOnly EndsOn { get; private set; }
    public string Status { get; private set; } = EnpsStatuses.Draft;
    public int MinGroup { get; private set; }
    /// <summary>Скільки людей запрошено й скільки з них мають обліковий запис, тобто можуть відповісти.</summary>
    public int Invited { get; private set; }
    public int Reachable { get; private set; }
    public DateTimeOffset? LaunchedAt { get; private set; }
    public DateTimeOffset? RemindedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    private EnpsSurvey() { }

    public EnpsSurvey(string title, Guid? rootDepartmentId, DateOnly endsOn) => (Title, RootDepartmentId, EndsOn) = (title, rootDepartmentId, endsOn);

    public void Update(string title, Guid? rootDepartmentId, DateOnly endsOn)
    {
        EnsureDraft();
        (Title, RootDepartmentId, EndsOn) = (title, rootDepartmentId, endsOn);
    }

    public void EnsureDraft()
    {
        if (Status != EnpsStatuses.Draft) throw new AppException("enps_not_draft", "Опитування вже запущено, змінити його не можна.", 409);
    }

    public void Launch(int invited, int reachable, int minGroup, DateTimeOffset now)
    {
        EnsureDraft();
        if (reachable < minGroup)
            throw new AppException("enps_too_few", $"Відповісти зможуть менше ніж {minGroup} людей, тож результат не вдасться показати. Оберіть більший підрозділ.");
        (Status, Invited, Reachable, MinGroup, LaunchedAt) = (EnpsStatuses.Active, invited, reachable, minGroup, now);
        Raise(new Contracts.EnpsOpened(Id));
    }

    public void Remind(DateTimeOffset now)
    {
        RemindedAt = now;
        Raise(new Contracts.EnpsReminder(Id));
    }

    public void Close(DateTimeOffset now)
    {
        if (Status != EnpsStatuses.Active) throw new AppException("enps_not_active", "Опитування не триває.", 409);
        (Status, ClosedAt) = (EnpsStatuses.Closed, now);
    }
}

/// <summary>
/// Запрошений і чи відповів. Живе лише до завершення опитування. Не <see cref="Entity"/>: час зміни рядка був би часом відповіді. Відповіді й зв'язку з нею
/// тут немає (ADR-0040).
/// </summary>
public sealed class EnpsInvite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SurveyId { get; set; }
    public Guid PersonId { get; set; }
    public Guid DepartmentId { get; set; }
    public bool Answered { get; set; }
}

/// <summary>Відповідь під час збору: окрема транзакція від «відповів», без людини й часу. Підрозділ, оцінка й коментар — у шифротексті.</summary>
public sealed class EnpsVote
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SurveyId { get; set; }
    [Sensitive] public string Payload { get; set; } = "";
}

/// <summary>Результат підрозділу з піддеревом. Для прихованого підрозділу чисел немає навіть у базі.</summary>
public sealed class EnpsResult
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SurveyId { get; set; }
    /// <summary>null — уся компанія.</summary>
    public Guid? DepartmentId { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "";
    public int Invited { get; set; }
    public int? Responses { get; set; }
    public int? Promoters { get; set; }
    public int? Passives { get; set; }
    public int? Detractors { get; set; }
}

/// <summary>Коментар після завершення: без підрозділу, перемішані, лише коли їх не менше за поріг.</summary>
public sealed class EnpsComment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SurveyId { get; set; }
    [Sensitive] public string Body { get; set; } = "";
}

public readonly record struct EnpsCounts(int Promoters, int Passives, int Detractors)
{
    public int Total => Promoters + Passives + Detractors;

    public static EnpsCounts Of(int score) => score >= 9 ? new(1, 0, 0) : score >= 7 ? new(0, 1, 0) : new(0, 0, 1);

    public static EnpsCounts operator +(EnpsCounts a, EnpsCounts b) => new(a.Promoters + b.Promoters, a.Passives + b.Passives, a.Detractors + b.Detractors);

    /// <summary>eNPS = % прихильників − % критиків, від −100 до 100.</summary>
    public static int Score(int promoters, int detractors, int total) => (int)Math.Round((promoters - detractors) * 100m / total, MidpointRounding.AwayFromZero);
}

/// <summary>Підрозділ дерева з власними (без дочірніх) запрошеними й відповідями.</summary>
public sealed record EnpsNode(Guid? Id, Guid? ParentId, string Name, int Invited, EnpsCounts Own);

/// <summary><see cref="Shown"/> null — приховано.</summary>
public sealed record EnpsNodeResult(EnpsNode Node, int Invited, EnpsCounts? Shown);

public static class EnpsTree
{
    /// <summary>
    /// Рахує підрозділи разом із дочірніми й вирішує, які показати. Підрозділ видно, лише коли видно його батька, у нього не менше
    /// <paramref name="minGroup"/> відповідей і різниця «батько мінус видимі дочірні» теж порожня або не менша за поріг. Тому з будь-яких показаних чисел
    /// відніманням не отримати групу, меншу за поріг: кожна така різниця складається з цілих «залишків», а кожен залишок — нуль або від порогу.
    /// </summary>
    public static IReadOnlyList<EnpsNodeResult> Compute(IReadOnlyCollection<EnpsNode> nodes, EnpsNode root, int minGroup)
    {
        var children = nodes.Where(n => n != root).ToLookup(n => n.ParentId ?? Guid.Empty);
        var totals = new Dictionary<EnpsNode, (int Invited, EnpsCounts Counts)>();
        (int, EnpsCounts) Sum(EnpsNode n)
        {
            var (invited, counts) = (n.Invited, n.Own);
            foreach (var c in children[n.Id ?? Guid.Empty])
            {
                var (i, k) = Sum(c);
                invited += i;
                counts += k;
            }
            totals[n] = (invited, counts);
            return (invited, counts);
        }
        Sum(root);

        var result = new List<EnpsNodeResult>();
        void Visit(EnpsNode n, bool shown)
        {
            result.Add(new EnpsNodeResult(n, totals[n].Invited, shown ? totals[n].Counts : null));
            var kids = children[n.Id ?? Guid.Empty].ToList();
            var visible = shown ? kids.Where(k => totals[k].Counts.Total >= minGroup).OrderBy(k => totals[k].Counts.Total).ThenBy(k => k.Id).ToList() : [];
            var rest = totals[n].Counts.Total - visible.Sum(k => totals[k].Counts.Total);
            while (rest > 0 && rest < minGroup && visible.Count > 0)
            {
                rest += totals[visible[0]].Counts.Total;
                visible.RemoveAt(0);
            }
            foreach (var k in kids) Visit(k, visible.Contains(k));
        }
        Visit(root, totals[root].Counts.Total >= minGroup);
        return result;
    }
}
