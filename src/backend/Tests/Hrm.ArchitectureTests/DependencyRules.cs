using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using Shouldly;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Assembly = System.Reflection.Assembly;

namespace Hrm.ArchitectureTests;

public class DependencyRules
{
    private static readonly Architecture Architecture = new ArchLoader()
        .LoadAssemblies(Modules.All.SelectMany(m => new[] { m.Implementation, m.Contracts })
            .Append(typeof(Hrm.Platform.Domain.Entity).Assembly)
            // Зовнішні збірки потрібно завантажити, щоб правила бачили їхні типи й методи.
            .Append(typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly)
            .Append(typeof(Microsoft.EntityFrameworkCore.RelationalQueryableExtensions).Assembly)
            .Append(typeof(Microsoft.AspNetCore.Http.StatusCodes).Assembly)
            .Append(typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly)
            .ToArray())
        .Build();

    [Fact]
    public void Module_references_only_platform_own_contracts_and_other_contracts()
    {
        foreach (var module in Modules.All)
        {
            var allowed = Modules.All.Select(m => $"Hrm.Modules.{m.Name}.Contracts").ToHashSet();
            var offending = module.Implementation.GetReferencedAssemblies()
                .Select(a => a.Name!)
                .Where(n => n.StartsWith("Hrm.", StringComparison.Ordinal))
                .Where(n => !n.StartsWith("Hrm.Platform", StringComparison.Ordinal) && !allowed.Contains(n))
                .ToList();
            offending.ShouldBeEmpty($"Модуль {module.Name} посилається на чужу реалізацію або хост");
        }
    }

    [Fact]
    public void Contracts_do_not_reference_any_module_implementation()
    {
        foreach (var module in Modules.All)
        {
            var offending = module.Contracts.GetReferencedAssemblies()
                .Select(a => a.Name!)
                .Where(n => n.StartsWith("Hrm.Modules.", StringComparison.Ordinal) && !n.EndsWith(".Contracts", StringComparison.Ordinal))
                .ToList();
            offending.ShouldBeEmpty($"Contracts {module.Name} залежить від реалізації модуля");
        }
    }

    [Fact]
    public void Module_types_do_not_depend_on_types_of_another_module_implementation()
    {
        foreach (var module in Modules.All)
        {
            var others = Modules.All.Where(m => m.Name != module.Name).Select(m => m.Name);
            var pattern = $@"^Hrm\.Modules\.({string.Join("|", others)})(\.(Domain|Application|Infrastructure|Endpoints|Migrations)(\..*)?)?$";
            var rule = Types().That().ResideInAssembly(module.Implementation)
                .Should().NotDependOnAny(Types().That().ResideInNamespaceMatching(pattern));
            rule.Check(Architecture);
        }
    }

    [Fact]
    public void Domain_does_not_depend_on_ef_core_aspnet_or_hangfire()
    {
        var rule = Types().That().ResideInNamespaceMatching(@"^Hrm\.Modules\.\w+\.Domain(\..*)?$")
            .Should().NotDependOnAny(Types().That().ResideInNamespaceMatching(
                @"^(Microsoft\.EntityFrameworkCore|Microsoft\.AspNetCore|Hangfire|Npgsql)(\..*)?$"));
        rule.Check(Architecture);
    }

    /// <summary>
    /// ArchUnitNET не бачить виклики generic-методів розширення EF, тому читаємо посилання на методи з метаданих збірки.
    /// ExecuteUpdate/ExecuteDelete оминають аудит (інтерцептор), тому заборонені в коді модулів. Єдиний виняток — ExecuteUpdate лічильників місць
    /// групових занять Psychology (TDD зрізу 3, ADR-0026): лише в типі GroupSeats (PsychologyRules.Only_group_seats_calls_ExecuteUpdate_in_psychology).
    /// </summary>
    [Fact]
    public void Modules_do_not_call_ExecuteUpdate_or_ExecuteDelete()
    {
        foreach (var module in Modules.All)
        {
            using var stream = File.OpenRead(module.Implementation.Location);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            var calls = reader.MemberReferences
                .Select(h => reader.GetString(reader.GetMemberReference(h).Name))
                .Where(n => (n.StartsWith("ExecuteUpdate", StringComparison.Ordinal) && module.Name != "Psychology")
                            || n.StartsWith("ExecuteDelete", StringComparison.Ordinal))
                .Distinct()
                .ToList();
            calls.ShouldBeEmpty($"Модуль {module.Name} викликає {string.Join(", ", calls)}: це оминає аудит");
        }
    }

    /// <summary>
    /// AI лише пропонує (SDR-0001): з коду AI-обробників Recruiting (простір імен <c>Application.Ai</c>, з лямбдами й async-машинами)
    /// не досяжний жоден виклик переходу етапу чи відмови — ні прямо, ні через інші типи Recruiting (граф викликів за IL,
    /// віртуальні й інтерфейсні виклики — до всіх реалізацій у збірці).
    /// </summary>
    [Fact]
    public void Recruiting_ai_handlers_never_move_or_reject_applications()
    {
        var recruiting = Modules.All.Single(m => m.Name == "Recruiting").Implementation;
        var roots = recruiting.GetTypes().Where(t => t.Namespace is "Hrm.Modules.Recruiting.Application.Ai").SelectMany(Methods).ToList();
        roots.ShouldNotBeEmpty();
        var path = ForbiddenPath(recruiting, roots, IsForbidden);
        path.ShouldBeNull($"З AI-обробників досяжний MoveTo/Withdraw: {path}");
    }

    /// <summary>
    /// ADR-0024: висновок психолога недосяжний з AI. З AI-обробників Recruiting (IL-граф, як вище) не досяжні ні виклики членів порту
    /// <c>IPsychAssessmentStatusSource</c>, ні конструктори <c>GetHiringCardQuery</c>, <c>AcceptPsychConclusionResponsibilityCommand</c> і
    /// <c>MoveApplicationCommand</c> (тобто <c>IDispatcher</c> AI-обробника не може ні запитати карту найму, ні прийняти відповідальність, ні
    /// перемістити заявку, де перевіряється висновок).
    /// </summary>
    [Fact]
    public void Recruiting_ai_handlers_never_reach_the_psych_conclusion_port_or_the_hiring_card_query()
    {
        var recruiting = Modules.All.Single(m => m.Name == "Recruiting").Implementation;
        var roots = recruiting.GetTypes().Where(t => t.Namespace is "Hrm.Modules.Recruiting.Application.Ai").SelectMany(Methods).ToList();
        roots.ShouldNotBeEmpty();
        var path = ForbiddenPath(recruiting, roots, IsPsychConclusion);
        path.ShouldBeNull($"З AI-обробників досяжний висновок психолога: {path}");

        // Аналіз бачить обидві цілі: з карти найму досяжний порт, з ендпоінтів — конструктор запиту карти.
        ForbiddenPath(recruiting, recruiting.GetTypes().Where(t => t.Name == "GetHiringCardHandler").SelectMany(Methods), IsPsychConclusion).ShouldNotBeNull();
        ForbiddenPath(recruiting, recruiting.GetTypes().Where(t => t.Namespace == "Hrm.Modules.Recruiting.Endpoints").SelectMany(Methods), IsPsychConclusion)
            .ShouldNotBeNull();
        foreach (var command in new[] { "AcceptPsychConclusionResponsibilityCommand", "MoveApplicationCommand" })
            recruiting.GetTypes().Single(t => t.Name == command).GetConstructors().ShouldNotBeEmpty($"Немає типу {command}");
    }

    /// <summary>AiTasks (разом з MCP AgentToolbox) не посилається ні на реалізацію Recruiting, ні на його Contracts (ADR-0024).</summary>
    [Fact]
    public void Ai_tasks_reference_neither_recruiting_nor_its_contracts()
    {
        var aiTasks = Modules.All.Single(m => m.Name == "AiTasks");
        foreach (var assembly in new[] { aiTasks.Implementation, aiTasks.Contracts })
            assembly.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("Hrm.Modules.Recruiting", StringComparison.Ordinal))
                .ShouldBeEmpty($"{assembly.GetName().Name} посилається на Recruiting");
    }

    private static bool IsPsychConclusion(System.Reflection.MethodBase m) =>
        m.DeclaringType?.Name == "IPsychAssessmentStatusSource"
        || (m.DeclaringType?.Name is "GetHiringCardQuery" or "AcceptPsychConclusionResponsibilityCommand" or "MoveApplicationCommand" && m.IsConstructor);

    /// <summary>Сам аналіз знаходить непрямий виклик: з обробника переміщення заявки досяжний MoveTo.</summary>
    [Fact]
    public void Forbidden_call_analysis_detects_indirect_calls()
    {
        var recruiting = Modules.All.Single(m => m.Name == "Recruiting").Implementation;
        var roots = recruiting.GetTypes().Where(t => t.Name.Contains("MoveApplication", StringComparison.Ordinal) && t.Name.EndsWith("Handler", StringComparison.Ordinal))
            .SelectMany(Methods).ToList();
        roots.ShouldNotBeEmpty();
        ForbiddenPath(recruiting, roots, IsForbidden).ShouldNotBeNull();
    }

    private const System.Reflection.BindingFlags All = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;

    private static IEnumerable<System.Reflection.MethodBase> Methods(System.Type t) =>
        t.GetMethods(All).Cast<System.Reflection.MethodBase>().Concat(t.GetConstructors(All));

    private static bool IsForbidden(System.Reflection.MethodBase m) =>
        m.DeclaringType?.Name == "JobApplication" && m.Name is "MoveTo" or "Withdraw";

    private static string? ForbiddenPath(
        System.Reflection.Assembly assembly, IEnumerable<System.Reflection.MethodBase> roots, Func<System.Reflection.MethodBase, bool> isForbidden)
    {
        var types = assembly.GetTypes();
        // Корінь — і сам метод, і тіло async-методу (MoveNext його машини станів): інакше async-корінь лишився б заглушкою без викликів.
        var queue = new Queue<(System.Reflection.MethodBase Method, string Path)>(
            roots.SelectMany(r => Implementations(r, types).Prepend(r).Distinct()).Select(r => (r, $"{r.DeclaringType?.Name}.{r.Name}")));
        var seen = new HashSet<System.Reflection.MethodBase>(queue.Select(q => q.Method));
        while (queue.Count > 0)
        {
            var (method, path) = queue.Dequeue();
            foreach (var target in Callees(method))
            {
                if (isForbidden(target)) return $"{path} → {target.DeclaringType?.Name}.{target.Name}";
                if (target.Module.Assembly != assembly) continue;
                foreach (var impl in Implementations(target, types))
                    if (seen.Add(impl)) queue.Enqueue((impl, $"{path} → {impl.DeclaringType?.Name}.{impl.Name}"));
            }
        }
        return null;
    }

    /// <summary>Сам метод і, для абстрактного/віртуального/інтерфейсного, його перевизначення й реалізації у збірці.</summary>
    private static IEnumerable<System.Reflection.MethodBase> Implementations(System.Reflection.MethodBase target, System.Type[] types)
    {
        var definition = target is System.Reflection.MethodInfo { IsGenericMethod: true } g ? g.GetGenericMethodDefinition() : target;
        if (definition.GetMethodBody() is not null) yield return definition;
        // async/iterator: тіло — у MoveNext машини станів, на яку IL методу прямо не посилається.
        if (definition.GetCustomAttributes(typeof(System.Runtime.CompilerServices.StateMachineAttribute), false)
                .FirstOrDefault() is System.Runtime.CompilerServices.StateMachineAttribute sm
            && sm.StateMachineType.GetMethod("MoveNext", All) is { } moveNext)
            yield return moveNext;
        if (definition is not System.Reflection.MethodInfo { IsVirtual: true } virt || virt.DeclaringType is null) yield break;
        foreach (var type in types.Where(t => !t.IsInterface && virt.DeclaringType.IsAssignableFrom(t)))
            foreach (var candidate in type.GetMethods(All).Where(m => m.Name == virt.Name || m.Name.EndsWith("." + virt.Name, StringComparison.Ordinal)))
                if (candidate.GetParameters().Length == virt.GetParameters().Length && candidate.GetMethodBody() is not null)
                    yield return candidate;
    }

    /// <summary>Цілі call/callvirt/newobj/ldftn/ldvirtftn у тілі методу.</summary>
    internal static IEnumerable<System.Reflection.MethodBase> Callees(System.Reflection.MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null) yield break;
        var module = method.Module;
        System.Type[]? typeArgs = method.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        System.Type[]? methodArgs = method is System.Reflection.MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;
        for (var i = 0; i < il.Length - 4; i++)
        {
            int token;
            if (il[i] is 0x28 or 0x6F or 0x73) token = BitConverter.ToInt32(il, i + 1);            // call, callvirt, newobj
            else if (il[i] == 0xFE && il[i + 1] is 0x06 or 0x07 && i + 5 < il.Length) token = BitConverter.ToInt32(il, i + 2); // ldftn, ldvirtftn
            else continue;
            if ((token >> 24) is not (0x06 or 0x0A or 0x2B)) continue;                           // MethodDef, MemberRef, MethodSpec
            System.Reflection.MethodBase? target = null;
            try { target = module.ResolveMethod(token, typeArgs, methodArgs); }
            catch (ArgumentException) { }
            catch (BadImageFormatException) { }
            if (target is not null) yield return target;
        }
    }
}
