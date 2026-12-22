using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>
/// Чинники відхилення: разом дають відхилення рядка. Оклад ділиться на три частини (ставки, довгі відсутності, рівень оплати), решта — стаття «факт − бюджет».
/// </summary>
public static class PayrollDrivers
{
    /// <summary>Незайняті планові ставки (економія) або зайнятість понад план (перевитрата) за середнім плановим окладом ставки.</summary>
    public const string Headcount = "headcount";

    /// <summary>Довгі відсутності (декрет, служба, інші від порогу днів): ставка зайнята, окладу немає.</summary>
    public const string LongAbsence = "long_absence";

    /// <summary>Решта відхилення окладу: підвищення, зміни ставок, оклади не за планом.</summary>
    public const string SalaryLevel = "salary_level";

    public static readonly IReadOnlyList<string> All =
    [
        Headcount, LongAbsence, SalaryLevel, PayrollArticles.Bonus, PayrollArticles.Allowance, PayrollArticles.Overtime, PayrollArticles.Vacation, PayrollArticles.Sick,
        PayrollArticles.Other
    ];
}

/// <summary>Рядок ФОП для розрахунку (бюджет чи нарахування).</summary>
public sealed record PayrollFact(
    string Kind, Guid EnterpriseId, Guid DepartmentId, Guid? PositionId, string Article, [property: Sensitive] decimal Amount, decimal? Rate, int? People)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Kind = ").Append(Kind).Append(", Article = ").Append(Article);
        return true;
    }
}

/// <summary>Трудові відносини зі знімка окладів місяця; попередній місяць — для підвищень і змін ставок (<see cref="HasPrevious"/>).</summary>
public sealed record PayrollStaff(
    Guid EnterpriseId, Guid PersonId, Guid DepartmentId, Guid PositionId, decimal Fte, bool LongAbsent, [property: Sensitive] decimal? Salary, bool HasPrevious,
    decimal PreviousFte, [property: Sensitive] decimal? PreviousSalary)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("DepartmentId = ").Append(DepartmentId);
        return true;
    }
}

/// <summary>Чинник рядка: сума (null — прихована) — додатна збільшує ФОП.</summary>
public sealed record PayrollDriverValue(string Code, [property: Sensitive] decimal? Amount, bool Suppressed)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Code = ").Append(Code);
        return true;
    }
}

/// <summary>
/// Вузол контролю ФОП. Прихований вузол (<see cref="Suppressed"/>) має лише ключ. Кількості осіб сигналів (підвищення, зміни ставок, довгі відсутності),
/// які не можна показати, — null.
/// </summary>
public sealed record PayrollCell(
    string Key, bool Suppressed, [property: Sensitive] decimal? Budget, [property: Sensitive] decimal? Fact, [property: Sensitive] decimal? Deviation, decimal? DeviationPercent,
    decimal? PlannedRate, decimal? FactFte, decimal? VacantRate, int? People, int? Raises, [property: Sensitive] decimal? RaisesAmount, int? RateChanges, int? LongAbsent,
    IReadOnlyList<PayrollDriverValue> Drivers)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Key = ").Append(Key).Append(", Suppressed = ").Append(Suppressed);
        return true;
    }
}

/// <summary>Підрозділ дерева контролю: підприємство й батьківський підрозділ (null — верхній рівень підприємства).</summary>
public sealed record PayrollDepartment(Guid Id, Guid EnterpriseId, Guid? ParentId);

/// <summary>Ключі вузлів контролю ФОП.</summary>
public static class PayrollNodes
{
    public const string Company = "company";
    public static string Segment(string? segment) => "segment:" + (segment ?? "");
    public static string Enterprise(Guid id) => $"enterprise:{id}";
    public static string Department(Guid id) => $"department:{id}";

    /// <summary>Рядки, прив'язані до самого підрозділу з дочірніми: окремий рядок його таблиці.</summary>
    public static string Own(Guid id) => $"own:{id}";

    /// <summary>Рядки підрозділів, які після завантаження перейшли в інше підприємство чи зникли: лишаються у своєму підприємстві одним рядком.</summary>
    public static string Moved(Guid enterprise) => $"moved:{enterprise}";

    /// <summary>Перетин «власні рядки підрозділу × посада»: ніде не показується, лише зв'язує розрізи в приховуванні.</summary>
    public static string Cross(string node, string position) => $"cross:{node}:{position}";

    /// <summary>Рядки без посади.</summary>
    public static bool IsNone(string key) =>
        key.EndsWith(":none", StringComparison.Ordinal) && (key.StartsWith("position:", StringComparison.Ordinal) || key.StartsWith("cross:", StringComparison.Ordinal));

    /// <summary>Посада підприємства; null — рядки без посади.</summary>
    public static string Position(Guid enterprise, Guid? position) => $"position:{enterprise}:{position?.ToString() ?? "none"}";
}

/// <summary>Порахований місяць: вузли й таблиці «вузол → його рядки» (сума рядків — вузол).</summary>
public sealed record PayrollTree(IReadOnlyDictionary<string, PayrollCell> Cells, IReadOnlyDictionary<string, IReadOnlyList<string>> Children, bool HasSnapshot, bool HasPrevious)
{
    public PayrollCell? Cell(string key) => Cells.GetValueOrDefault(key);
    public IReadOnlyList<PayrollCell> Rows(string table) => Children.GetValueOrDefault(table)?.Select(k => Cells[k]).ToList() ?? [];

    /// <summary>Таблиця посад підприємства: інший поділ того самого вузла.</summary>
    public static string PositionsOf(Guid enterprise) => $"positions:{enterprise}";
}

/// <summary>
/// Чистий розрахунок контролю ФОП (TDD payroll-control): бюджет, факт, чинники, що складаються у відхилення, сигнали. Рахується одразу все дерево
/// «компанія → сегмент → підприємство → підрозділи» і посади підприємств, бо приховування малих груп спільне: вузол, схований в одній таблиці, схований і
/// там, де він — підсумок. Тож відповідь не залежить від того, хто й через який екран дивиться.
/// </summary>
public static class PayrollCalculator
{
    /// <param name="segments">Сегмент кожного підприємства.</param>
    /// <param name="hasSnapshot">Знімок окладів місяця є: без нього зайнятість невідома, усе відхилення окладу — <c>salary_level</c>.</param>
    /// <param name="hasPrevious">Є й знімок попереднього місяця: без нього підвищень і змін ставок не порахувати (null).</param>
    public static PayrollTree Build(
        IReadOnlyCollection<PayrollFact> facts, IReadOnlyCollection<PayrollStaff> staff, IReadOnlyCollection<PayrollDepartment> departments,
        IReadOnlyDictionary<Guid, string?> segments, bool hasSnapshot, bool hasPrevious, int minGroup)
    {
        var tree = departments.ToDictionary(d => d.Id);
        var parents = departments.Where(d => d.ParentId is not null).Select(d => d.ParentId!.Value).ToHashSet();
        var nodeFacts = new Dictionary<string, List<PayrollFact>>(StringComparer.Ordinal);
        var nodeStaff = new Dictionary<string, List<PayrollStaff>>(StringComparer.Ordinal);
        var children = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var paths = new Dictionary<(Guid, Guid), List<string>>();
        var crosses = new Dictionary<string, PayrollSuppression.Link>(StringComparer.Ordinal);

        foreach (var f in facts) Add(nodeFacts, f, f.EnterpriseId, f.DepartmentId, f.PositionId);
        foreach (var s in staff) Add(nodeStaff, s, s.EnterpriseId, s.DepartmentId, s.PositionId);

        var keys = nodeFacts.Keys.Concat(nodeStaff.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var raw = keys.ToDictionary(k => k, k => Raw.Of(k, nodeFacts.GetValueOrDefault(k) ?? [], nodeStaff.GetValueOrDefault(k) ?? [],
            // Рядки без посади не зіставляються зі штатом посад: їхнє відхилення окладу не ділиться.
            hasSnapshot && !PayrollNodes.IsNone(k)), StringComparer.Ordinal);
        var tables = children.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)x.Value.Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        // Рівняння підприємства як граф: вершина — рядки, що сходяться в суму, ребро — клітинка. Підсумок підприємства вважається відомим.
        var links = tables.Where(t => t.Key != PayrollNodes.Company && !t.Key.StartsWith("segment:", StringComparison.Ordinal))
            .SelectMany(t => t.Value.Select(row => new PayrollSuppression.Link(row, t.Key, row))).Concat(crosses.Values).ToList();
        var hidden = PayrollSuppression.Hidden(
            tables.Select(t => new PayrollSuppression.Table(TotalOf(t.Key), t.Value)).ToList(), raw.ToDictionary(r => r.Key, r => r.Value.People(), StringComparer.Ordinal),
            Raw.RowColumn, minGroup, links);
        return new PayrollTree(raw.Where(r => !crosses.ContainsKey(r.Key)).ToDictionary(r => r.Key, r => r.Value.Cell(hidden[r.Key], hasPrevious), StringComparer.Ordinal), tables, hasSnapshot, hasPrevious);

        void Add<T>(Dictionary<string, List<T>> nodes, T item, Guid enterprise, Guid department, Guid? position)
        {
            if (!paths.TryGetValue((enterprise, department), out var path)) paths[(enterprise, department)] = path = Path(enterprise, department);
            foreach (var key in path) Put(nodes, key, item);
            var cell = PayrollNodes.Position(enterprise, position);
            Child(PayrollTree.PositionsOf(enterprise), cell);
            Put(nodes, cell, item);
            // Перетин зв'язує розрізи: без нього посада, яка є лише в одному підрозділі, відкривала б решту цього підрозділу відніманням.
            var cross = PayrollNodes.Cross(path[0], cell);
            crosses[cross] = new PayrollSuppression.Link(cross, path[0], cell, NeverShown: true);
            Put(nodes, cross, item);
        }

        List<string> Path(Guid enterprise, Guid department)
        {
            var chain = new List<string>();
            // Підприємство рядка — на день завантаження, дерево — нинішнє: ланцюжок не виходить за межі підприємства рядка, інакше підрозділ, який
            // перейшов, показав би одному підприємству суми іншого.
            if (tree.GetValueOrDefault(department)?.EnterpriseId != enterprise) chain.Add(PayrollNodes.Moved(enterprise));
            else
            {
                if (parents.Contains(department)) chain.Add(PayrollNodes.Own(department));
                // Дерево Org — з матеріалізованим шляхом без циклів; множина — запобіжник.
                var seen = new HashSet<Guid>();
                for (var d = tree[department]; d is not null && d.EnterpriseId == enterprise && seen.Add(d.Id); d = d.ParentId is { } up ? tree.GetValueOrDefault(up) : null)
                    chain.Add(PayrollNodes.Department(d.Id));
            }
            chain.Add(PayrollNodes.Enterprise(enterprise));
            chain.Add(PayrollNodes.Segment(segments.GetValueOrDefault(enterprise)));
            chain.Add(PayrollNodes.Company);
            for (var i = 1; i < chain.Count; i++) Child(chain[i], chain[i - 1]);
            return chain;
        }

        void Child(string parent, string child)
        {
            if (!children.TryGetValue(parent, out var set)) children[parent] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(child);
        }

        static void Put<T>(Dictionary<string, List<T>> nodes, string key, T item)
        {
            if (!nodes.TryGetValue(key, out var list)) nodes[key] = list = [];
            list.Add(item);
        }

        static string TotalOf(string table) =>
            table.StartsWith("positions:", StringComparison.Ordinal) ? "enterprise:" + table["positions:".Length..] : table;
    }

    /// <summary>Відхилення у відсотках бюджету (десяті); без бюджету — null.</summary>
    public static decimal? Percent(decimal budget, decimal fact) =>
        budget > 0 ? Math.Round((fact - budget) / budget * 100m, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    /// Різні отримувачі: у межах пари «підрозділ, посада» — найбільша кількість серед статей (ті самі люди), між посадами — сума. Рядок підрозділу без
    /// посади — імовірно ті самі люди, що й у рядках за посадами, тож не додається, а порівнюється.
    /// </summary>
    public static int People(IEnumerable<PayrollFact> facts) =>
        facts.Where(f => f.Kind == PayrollKinds.Accrual).GroupBy(f => f.DepartmentId).Sum(d =>
        {
            var byPosition = d.GroupBy(f => f.PositionId).ToList();
            return Math.Max(byPosition.Where(g => g.Key is null).Sum(Largest), byPosition.Where(g => g.Key is not null).Sum(Largest));
        });

    private static int Largest(IEnumerable<PayrollFact> group) => group.Max(f => f.People ?? 0);

    private sealed class Raw
    {
        /// <summary>Стовпець «увесь рядок»: перед ним — чинники (у сумі дають відхилення), після нього — незалежні сигнали.</summary>
        public static readonly int RowColumn = PayrollDrivers.All.Count;

        private string _key = "";
        private decimal _budget, _fact, _plannedRate, _fte, _vacant, _raisesAmount;
        private int _people, _size, _raises, _rateChanges, _longAbsent;
        private bool _hasSnapshot;
        private readonly Dictionary<string, (decimal Amount, int People)> _drivers = new(StringComparer.Ordinal);

        public static Raw Of(string key, IReadOnlyCollection<PayrollFact> facts, IReadOnlyCollection<PayrollStaff> staff, bool hasSnapshot)
        {
            var r = new Raw
            {
                _key = key,
                _hasSnapshot = hasSnapshot,
                _budget = Sum(facts, PayrollKinds.Budget, null),
                _fact = Sum(facts, PayrollKinds.Accrual, null),
                _plannedRate = facts.Sum(f => f.Kind == PayrollKinds.Budget ? f.Rate ?? 0 : 0),
                _fte = staff.Sum(s => s.Fte),
                _people = PayrollCalculator.People(facts),
                _longAbsent = Persons(staff.Where(s => s.LongAbsent)),
                _rateChanges = Persons(staff.Where(s => s.HasPrevious && s.Fte != s.PreviousFte))
            };
            // Розмір групи: отримувачі; без нарахувань — планові ставки (бюджет однієї ставки — це плановий оклад однієї людини; без ставок — невідомо,
            // тож як одна особа), без бюджету — люди зі знімка.
            r._size = r._people > 0 ? r._people : r._budget != 0 ? Math.Max(1, (int)Math.Ceiling(r._plannedRate)) : Persons(staff);
            var raised = staff.Where(s => s.HasPrevious && s.Salary > s.PreviousSalary).ToList();
            r._raises = Persons(raised);
            r._raisesAmount = raised.Sum(s => (s.Salary!.Value - s.PreviousSalary!.Value) * s.Fte);

            // Частини окладу — за парами «підрозділ, посада»: середній плановий оклад ставки в кожної свій. Рядок бюджету без посади охоплює всі посади
            // підрозділу, для яких немає власного рядка бюджету.
            decimal headcount = 0, absence = 0;
            var unplannedPeople = 0;
            if (hasSnapshot)
            {
                var budgets = facts.Where(f => f.Kind == PayrollKinds.Budget && f.Article == PayrollArticles.Salary).GroupBy(f => (f.DepartmentId, f.PositionId)).ToList();
                var budgeted = budgets.Select(g => g.Key).ToHashSet();
                (Guid, Guid?) Plan(Guid department, Guid? position) => position is not null && budgeted.Contains((department, position)) ? (department, position) : (department, null);
                var staffBy = staff.ToLookup(s => Plan(s.DepartmentId, s.PositionId));
                foreach (var g in budgets)
                {
                    var rate = g.Sum(f => f.Rate ?? 0);
                    if (rate <= 0) continue;
                    var average = g.Sum(f => f.Amount) / rate;
                    var fte = staffBy[g.Key].Sum(s => s.Fte);
                    headcount += (fte - rate) * average;
                    absence -= staffBy[g.Key].Where(s => s.LongAbsent).Sum(s => s.Fte) * average;
                    r._vacant += Math.Max(0, rate - fte);
                }
                // Оклад посади, якої в бюджеті немає зовсім, — люди понад план.
                var unplanned = facts.Where(f => f.Kind == PayrollKinds.Accrual && f.Article == PayrollArticles.Salary && !budgeted.Contains(Plan(f.DepartmentId, f.PositionId))).ToList();
                headcount += unplanned.Sum(f => f.Amount);
                unplannedPeople = unplanned.Sum(f => f.People ?? 0);
            }
            var salary = Sum(facts, PayrollKinds.Accrual, PayrollArticles.Salary) - Sum(facts, PayrollKinds.Budget, PayrollArticles.Salary);
            headcount = Math.Round(headcount, 0, MidpointRounding.AwayFromZero);
            absence = Math.Round(absence, 0, MidpointRounding.AwayFromZero);
            // Кількість осіб чинника — чиї суми в ньому: незайняті ставки пораховано з плану, тож вони нікого не розкривають.
            r._drivers[PayrollDrivers.Headcount] = (headcount, unplannedPeople);
            r._drivers[PayrollDrivers.LongAbsence] = (absence, absence == 0 ? 0 : r._longAbsent);
            r._drivers[PayrollDrivers.SalaryLevel] = (salary - headcount - absence, ArticlePeople(facts, PayrollArticles.Salary));
            foreach (var article in PayrollArticles.All.Where(a => a != PayrollArticles.Salary))
                r._drivers[article] = (Sum(facts, PayrollKinds.Accrual, article) - Sum(facts, PayrollKinds.Budget, article), ArticlePeople(facts, article));
            return r;
        }

        /// <summary>Кількості осіб за стовпцями: чинники, увесь рядок, підвищення, зміни ставок, довгі відсутності.</summary>
        /// <remarks>Ненульовий чинник без отримувачів (вакансія, невикористаний бюджет статті) розкриває план групи, тож має розмір усього рядка.</remarks>
        public int[] People() =>
        [
            .. PayrollDrivers.All.Select(d => _drivers[d]).Select(d => d.People > 0 || d.Amount == 0 ? d.People : _size), _size, _raises, _rateChanges, _longAbsent
        ];

        public PayrollCell Cell(bool[] hidden, bool hasPrevious)
        {
            if (hidden[RowColumn])
                return new PayrollCell(_key, true, null, null, null, null, null, null, null, null, null, null, null, null,
                    PayrollDrivers.All.Select(d => new PayrollDriverValue(d, null, true)).ToList());
            var raises = hasPrevious && !hidden[RowColumn + 1];
            return new PayrollCell(_key, false, Whole(_budget), Whole(_fact), Whole(_fact) - Whole(_budget), Percent(_budget, _fact), _plannedRate,
                // Зайняті ставки поруч з отримувачами показують, що хтось довго відсутній: ховаються разом із кількістю відсутніх.
                _hasSnapshot && !hidden[RowColumn + 3] ? _fte : null, _hasSnapshot && !hidden[RowColumn + 3] ? _vacant : null, _people, raises ? _raises : null, raises ? Whole(_raisesAmount) : null,
                hasPrevious && !hidden[RowColumn + 2] ? _rateChanges : null, _hasSnapshot && !hidden[RowColumn + 3] ? _longAbsent : null,
                PayrollDrivers.All.Select((d, i) => new PayrollDriverValue(d, hidden[i] ? null : Whole(_drivers[d].Amount), hidden[i])).ToList());
        }

        private static int Persons(IEnumerable<PayrollStaff> staff) => staff.Select(s => s.PersonId).Distinct().Count();

        private static decimal Sum(IEnumerable<PayrollFact> facts, string kind, string? article) =>
            facts.Where(f => f.Kind == kind && (article is null || f.Article == article)).Sum(f => f.Amount);

        private static int ArticlePeople(IEnumerable<PayrollFact> facts, string article) =>
            PayrollCalculator.People(facts.Where(f => f.Article == article));

        private static decimal Whole(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// Приховування малих груп у зв'язаних таблицях: кожна таблиця — рядки й вузол-підсумок, вузол може бути рядком однієї й підсумком інших. Клітинка з
/// 1…<c>min − 1</c> особами ховається. Лінія (стовпець таблиці чи чинники вузла з його «увесь рядок») відніманням дає суму своїх прихованих клітинок, тож якщо
/// прихована рівно одна або разом у них менше <c>min</c> осіб, ховається ще одна — з найменшою кількістю осіб, підсумок лише в крайньому разі. Правило повторюється в усіх таблицях, доки таких ліній не лишиться; ланцюжки через обидва розрізи (підрозділи й посади)
/// перевіряє граф рівнянь (<see cref="Link"/>).
/// Прихований «увесь рядок» ховає весь вузол. Клітинка з 0 осіб нікого не розкриває.
/// </summary>
public static class PayrollSuppression
{
    public sealed record Table(string Total, IReadOnlyList<string> Rows);

    /// <summary>Клітинка як ребро між двома рівняннями. <paramref name="NeverShown"/> — перетин розрізів, якого немає на жодному екрані.</summary>
    public sealed record Link(string Key, string From, string To, bool NeverShown = false);

    /// <param name="rowColumn">Стовпець «увесь рядок»; стовпці перед ним у сумі його й дають, після — незалежні.</param>
    /// <param name="links">Граф рівнянь обох розрізів: кожна клітинка належить рівно двом рівнянням.</param>
    public static IReadOnlyDictionary<string, bool[]> Hidden(
        IReadOnlyList<Table> tables, IReadOnlyDictionary<string, int[]> people, int rowColumn, int min, IReadOnlyList<Link>? links = null)
    {
        var hidden = people.ToDictionary(p => p.Key, p => p.Value.Select(n => n > 0 && n < min).ToArray(), StringComparer.Ordinal);
        var parts = Parts(links ?? []);
        bool changed;
        do
        {
            do
            {
                changed = false;
                foreach (var (key, flags) in hidden)
                {
                    // Чинники — ті самі люди: разом у них осіб не менше, ніж у найбільшому.
                    if (!flags[rowColumn])
                        changed |= Line(Enumerable.Range(0, rowColumn + 1).Select(c => (key, c)).ToList(), (key, rowColumn), cells => cells.Max(x => people[x.Key][x.Column]));
                    if (flags[rowColumn] && flags.Contains(false)) { Array.Fill(flags, true); changed = true; }
                }
                foreach (var table in tables)
                    for (var c = 0; c < people[table.Total].Length; c++)
                    {
                        var column = c;
                        changed |= Line([.. table.Rows.Select(r => (r, c)), (table.Total, c)], (table.Total, c), cells => Size(cells.Select(x => x.Key), column));
                    }
            } while (changed);
            foreach (var part in parts)
                for (var c = 0; c < people[part[0].Key].Length; c++)
                    while (Unlink(part, c)) changed = true;
        } while (changed);
        return hidden;

        // Рядок «без посади» — імовірно ті самі люди, що й в інших рядках.
        int Size(IEnumerable<string> cells, int column)
        {
            var (none, rest) = (0, 0);
            foreach (var key in cells)
                if (PayrollNodes.IsNone(key)) none += people[key][column];
                else rest += people[key][column];
            return Math.Max(none, rest);
        }

        bool Line(List<(string Key, int Column)> line, (string Key, int Column) total, Func<IReadOnlyList<(string Key, int Column)>, int> size)
        {
            // Клітинки, де нікого немає, відомі й так: невідома в рівнянні лінії — лише прихована з людьми.
            var alive = line.Where(x => people[x.Key][x.Column] > 0).ToList();
            var unknown = alive.Where(x => hidden[x.Key][x.Column]).ToList();
            // Прихований підсумок сам невідомий: сума прихованих рядків з лінії не випливає.
            if (unknown.Count == 0 || (unknown.Count > 1 && (hidden[total.Key][total.Column] || size(unknown) >= min))) return false;
            var next = alive.Where(x => !hidden[x.Key][x.Column]).OrderBy(x => x == total).ThenBy(x => people[x.Key][x.Column]).ThenBy(x => x.Key, StringComparer.Ordinal)
                .ThenBy(x => x.Column).ToList();
            if (next.Count == 0) return false;
            hidden[next[0].Key][next[0].Column] = true;
            return true;
        }

        // Точна перевірка двох розрізів разом. Невідому клітинку рівняння визначають тоді й лише тоді, коли її ребро — міст у графі невідомих. Мала група, яку
        // так можна вирахувати, лишається невідомою, щойно поруч сховати клітинку, що з'єднує дві частини графа. true — сховано ще одну.
        bool Unlink(IReadOnlyList<Link> part, int column)
        {
            var alive = part.Where(l => people[l.Key][column] > 0).ToList();
            var unknown = alive.Where(l => l.NeverShown || hidden[l.Key][column]).ToList();
            var shown = alive.Where(l => !l.NeverShown && !hidden[l.Key][column]).OrderBy(l => people[l.Key][column]).ThenBy(l => l.Key, StringComparer.Ordinal).ToList();
            if (shown.Count == 0 || unknown.Count == 0) return false;
            var graph = new Dictionary<string, List<Link>>(StringComparer.Ordinal);
            foreach (var l in unknown) { At(graph, l.From).Add(l); At(graph, l.To).Add(l); }
            var bridges = Bridges(graph);
            foreach (var bridge in unknown.Where(l => bridges.Contains(l.Key) && people[l.Key][column] < min))
                if (Hide(bridge)) return true;
            // Невизначені клітинки одного рівняння відомі разом: їхня сума — теж група.
            foreach (var (vertex, edges) in graph)
            {
                var rest = edges.Where(l => !bridges.Contains(l.Key)).ToList();
                if (rest.Count == 0 || Size(rest.Select(l => l.Key), column) >= min) continue;
                if (shown.FirstOrDefault(l => l.From == vertex || l.To == vertex) is { } near) { hidden[near.Key][column] = true; return true; }
                foreach (var bridge in edges.Where(l => bridges.Contains(l.Key)).OrderBy(l => people[l.Key][column]))
                    if (Hide(bridge)) return true;
            }
            return false;

            bool Hide(Link bridge)
            {
                var side = Reach(graph, bridge.From, bridge.Key);
                var other = Reach(graph, bridge.To, bridge.Key);
                var next = shown.Where(l => side.Contains(l.From) != side.Contains(l.To) || other.Contains(l.From) != other.Contains(l.To))
                    .OrderBy(l => !((side.Contains(l.From) && other.Contains(l.To)) || (side.Contains(l.To) && other.Contains(l.From)))).FirstOrDefault();
                if (next is null) return false;
                return hidden[next.Key][column] = true;
            }
        }
    }

    private static List<Link> At(Dictionary<string, List<Link>> graph, string vertex)
    {
        if (!graph.TryGetValue(vertex, out var edges)) graph[vertex] = edges = [];
        return edges;
    }

    private static HashSet<string> Reach(Dictionary<string, List<Link>> graph, string start, string? without)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { start };
        var queue = new Queue<string>([start]);
        while (queue.TryDequeue(out var vertex))
            foreach (var l in graph.GetValueOrDefault(vertex) ?? [])
                if (l.Key != without && seen.Add(l.From == vertex ? l.To : l.From)) queue.Enqueue(l.From == vertex ? l.To : l.From);
        return seen;
    }

    /// <summary>Мости: ребра кістякового дерева, яких не накриває жодне інше ребро.</summary>
    private static HashSet<string> Bridges(Dictionary<string, List<Link>> graph)
    {
        var up = new Dictionary<string, (string? Parent, string? Edge, int Depth)>(StringComparer.Ordinal);
        var extra = new Dictionary<string, Link>(StringComparer.Ordinal);
        var bridges = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in graph.Keys)
        {
            if (!up.TryAdd(root, (null, null, 0))) continue;
            var queue = new Queue<string>([root]);
            while (queue.TryDequeue(out var vertex))
                foreach (var l in graph[vertex])
                {
                    var next = l.From == vertex ? l.To : l.From;
                    if (up.TryAdd(next, (vertex, l.Key, up[vertex].Depth + 1))) { bridges.Add(l.Key); queue.Enqueue(next); }
                    else if (up[vertex].Edge != l.Key && up[next].Edge != l.Key) extra[l.Key] = l;
                }
        }
        foreach (var l in extra.Values)
            for (var (a, b) = (l.From, l.To); a != b;)
            {
                if (up[a].Depth < up[b].Depth) (a, b) = (b, a);
                bridges.Remove(up[a].Edge!);
                a = up[a].Parent!;
            }
        return bridges;
    }

    /// <summary>Незв'язані частини графа (підприємства) перевіряються окремо.</summary>
    private static List<List<Link>> Parts(IReadOnlyList<Link> links)
    {
        var graph = new Dictionary<string, List<Link>>(StringComparer.Ordinal);
        foreach (var l in links) { At(graph, l.From).Add(l); At(graph, l.To).Add(l); }
        var part = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var vertex in graph.Keys)
            if (!part.ContainsKey(vertex))
                foreach (var v in Reach(graph, vertex, null)) part[v] = vertex;
        return links.GroupBy(l => part[l.From]).Select(g => g.ToList()).ToList();
    }
}
