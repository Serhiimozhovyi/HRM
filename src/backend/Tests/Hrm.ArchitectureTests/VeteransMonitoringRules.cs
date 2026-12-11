using System.Reflection;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Ветеранський напрям, PR 3 (TDD veterans-support, «AI-моніторинг», «Дописи, погодження й публікація»): AI лише пропонує — погодження допису можливе лише
/// людиною через ендпоінт; тип AI-задачі не бачить персональних даних реєстру; сутності моніторингу й дописів не мають полів особи.
/// </summary>
public class VeteransMonitoringRules
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static Assembly Veterans => Modules.All.Single(m => m.Name == "Veterans").Implementation;

    private static Type Type(string name) => Veterans.GetTypes().Single(t => t.Name == name);

    [Fact]
    public void Post_is_approved_only_by_the_post_service_and_the_service_only_from_endpoints()
    {
        var approve = Type("Post").GetMethod("Approve", All).ShouldNotBeNull();
        Callers(approve).ShouldBe(["VeteranPostService"], "Post.Approve викликає лише VeteranPostService (погодження людиною)");
        var serviceApprove = Type("VeteranPostService").GetMethod("Approve", All).ShouldNotBeNull();
        Callers(serviceApprove).ShouldBe(["VeteransEndpoints"], "VeteranPostService.Approve викликає лише ендпоінт approveVeteranPost");
    }

    [Fact]
    public void Monitoring_code_never_creates_publications_or_approves()
    {
        // Обробник результату AI і тип задачі не створюють публікацій і не погоджують: AI-чернетка лишається чернеткою.
        foreach (var name in new[] { "VeteranMonitoringFinishedHandler", "VeteranMonitoringTaskType", "VeteranMonitoringStarter" })
        {
            var targets = TypeAndNested(Type(name)).SelectMany(Methods).SelectMany(Callees).ToList();
            targets.Where(t => t.DeclaringType?.Name == "Publication" && t.IsConstructor).ShouldBeEmpty($"{name} створює публікацію");
            targets.Where(t => t.DeclaringType?.Name == "Post" && t.Name is "Approve" or "MarkPublished").ShouldBeEmpty($"{name} погоджує чи публікує допис");
        }
    }

    [Fact]
    public void Monitoring_task_type_reads_no_person_data_and_declares_none()
    {
        var type = Type("VeteranMonitoringTaskType");
        var forbidden = new[] { "VeteranCase", "SupportRequest", "CaseEvent", "VeteranCrypto", "VeteranViews", "IEmployeeDirectory", "IEmploymentFacts", "IAccessDirectory", "MilitarySuggestion" };
        var mentioned = TypeAndNested(type).SelectMany(t => t.GetFields(All).Select(f => f.FieldType)
                .Concat(t.GetConstructors(All).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)))
            .Concat(TypeAndNested(type).SelectMany(Methods).SelectMany(Callees).Select(m => m.DeclaringType!))
            .SelectMany(Expand).Select(t => t.Name).Distinct().ToList();
        mentioned.Where(forbidden.Contains).ShouldBeEmpty("тип задачі veterans.monitoring не читає реєстр і контакти");
        var instance = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        type.GetProperty("ContainsCandidatePersonalData")!.GetValue(instance).ShouldBe(false);
    }

    [Fact]
    public void Monitoring_entities_carry_no_person()
    {
        foreach (var name in new[] { "MonitoringSource", "MonitoringRun", "FoundItem", "Post", "PostEvent", "Publication" })
            Type(name).GetProperties().Select(p => p.Name)
                .Where(n => n.Contains("Person", StringComparison.Ordinal) || n.Contains("Case", StringComparison.Ordinal) || n.Contains("Email", StringComparison.Ordinal)
                            || n.Contains("Employee", StringComparison.Ordinal) || n.Contains("Phone", StringComparison.Ordinal))
                .ShouldBeEmpty($"{name}: публічний зміст без полів особи");
    }

    /// <summary>Зовнішні (не вкладені) типи збірки Veterans, у тілах методів яких (з лямбдами й async-машинами) є виклик <paramref name="target"/>.</summary>
    private static List<string> Callers(MethodBase target) =>
        Veterans.GetTypes().SelectMany(Methods)
            .Where(m => Callees(m).Any(c => c == target || (c is MethodInfo { IsGenericMethod: true } g && g.GetGenericMethodDefinition() == target)))
            .Select(m => Outer(m.DeclaringType!).Name).Distinct().Order().ToList();

    private static Type Outer(Type t)
    {
        while (t.DeclaringType is { } d) t = d;
        return t;
    }

    private static IEnumerable<Type> TypeAndNested(Type t) => t.GetNestedTypes(All).SelectMany(TypeAndNested).Prepend(t);

    private static IEnumerable<Type> Expand(Type t)
    {
        yield return t;
        if (t.HasElementType) foreach (var x in Expand(t.GetElementType()!)) yield return x;
        if (t.IsGenericType) foreach (var a in t.GetGenericArguments()) foreach (var x in Expand(a)) yield return x;
    }

    private static IEnumerable<MethodBase> Methods(Type t) => t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All));

    /// <summary>Цілі call/callvirt/newobj/ldftn/ldvirtftn у тілі методу.</summary>
    private static IEnumerable<MethodBase> Callees(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null) yield break;
        var module = method.Module;
        var typeArgs = method.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        var methodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;
        for (var i = 0; i < il.Length - 4; i++)
        {
            int token;
            if (il[i] is 0x28 or 0x6F or 0x73) token = BitConverter.ToInt32(il, i + 1);
            else if (il[i] == 0xFE && il[i + 1] is 0x06 or 0x07 && i + 5 < il.Length) token = BitConverter.ToInt32(il, i + 2);
            else continue;
            if ((token >> 24) is not (0x06 or 0x0A or 0x2B)) continue;
            MethodBase? target = null;
            try { target = module.ResolveMethod(token, typeArgs, methodArgs); }
            catch (ArgumentException) { }
            catch (BadImageFormatException) { }
            if (target is not null) yield return target;
        }
    }
}
