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
    /// ExecuteUpdate/ExecuteDelete оминають аудит (інтерцептор), тому заборонені в коді модулів.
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
                .Where(n => n.StartsWith("ExecuteUpdate", StringComparison.Ordinal) || n.StartsWith("ExecuteDelete", StringComparison.Ordinal))
                .Distinct()
                .ToList();
            calls.ShouldBeEmpty($"Модуль {module.Name} викликає {string.Join(", ", calls)}: це оминає аудит");
        }
    }

    /// <summary>AI лише пропонує (SDR-0001): код AI-обробників Recruiting не викликає переходів етапів і відмов.</summary>
    [Fact]
    public void Recruiting_ai_handlers_never_move_or_reject_applications()
    {
        var recruiting = Modules.All.Single(m => m.Name == "Recruiting").Implementation;
        var offenders = recruiting.GetTypes()
            .Where(t => t.Namespace is "Hrm.Modules.Recruiting.Application.Ai")
            .Where(t => t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                    | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)
                .Any(m => m.GetMethodBody() is not null && CallsForbidden(m)))
            .Select(t => t.FullName).ToList();
        offenders.ShouldBeEmpty("AI-обробники викликають MoveTo чи Withdraw");
    }

    private static bool CallsForbidden(System.Reflection.MethodInfo method)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var module = method.Module;
        for (var i = 0; i < il.Length - 4; i++)
        {
            if (il[i] is not (0x28 or 0x6F)) continue; // call, callvirt
            var token = BitConverter.ToInt32(il, i + 1);
            try
            {
                var target = module.ResolveMethod(token);
                if (target?.DeclaringType?.Name == "JobApplication" && target.Name is "MoveTo" or "Withdraw") return true;
            }
            catch (ArgumentException) { }
        }
        return false;
    }
}
