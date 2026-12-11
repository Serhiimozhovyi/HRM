using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Modules.AiTasks.Contracts;

namespace Hrm.Modules.AiTasks.Application;

/// <summary>
/// Веб-читання агента (<see cref="IAiTaskType.WebDomains"/>, TDD ветеранів «Зміни в AI Tasks», п. 2). Інваріант: задача, що читає ПД кандидатів
/// (<see cref="IAiTaskType.ReadsCandidateData"/>), не отримує жодного домену — інакше дані задачі могли б піти в мережу. Порушення реєстрації зупиняє хост
/// (<see cref="RegistrationError"/>), порушення конкретної задачі — не дає її захопити (<see cref="Violates"/>).
/// </summary>
public static partial class AiWebDomains
{
    public const string ErrorCode = "web_domains_forbidden";

    // Зона — латинські літери або punycode (xn--…, напр. .укр = xn--j1amh).
    [GeneratedRegex(@"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+([a-z]{2,63}|xn--[a-z0-9-]{1,59})$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    /// <summary>Хост для <c>WebFetch(domain:…)</c>: ASCII (punycode), нижній регістр, без порту, шляху, зірочок і IP.</summary>
    public static bool IsValidHost(string? host) => host is not null && HostPattern().IsMatch(host);

    /// <summary>true — тип віддає домени задачі, що читає ПД кандидатів (або домен некоректний): задачу не можна захоплювати.</summary>
    public static bool Violates(IAiTaskType type, AiTaskRef task)
    {
        var domains = type.WebDomains(task);
        return domains.Count > 0 && (type.ReadsCandidateData(task.SubjectType) || domains.Any(d => !IsValidHost(d)));
    }

    /// <summary>Домени для <c>get_task</c>: впорядковані й без повторів; порушення інваріанту — <see cref="InvalidOperationException"/>.</summary>
    public static IReadOnlyList<string> For(IAiTaskType type, AiTaskRef task)
    {
        if (Violates(type, task))
            throw new InvalidOperationException($"Тип AI-задачі {type.Type}: webDomains недопустимі для задачі з ПД кандидатів або некоректні.");
        return type.WebDomains(task).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Перевірка реєстрації типів під час старту: для кожного предмета, що читає ПД кандидатів (тип без предметів — порожній предмет), тип не повертає доменів.
    /// null — гаразд.
    /// </summary>
    public static string? RegistrationError(IEnumerable<IAiTaskType> types)
    {
        using var empty = JsonDocument.Parse("{}");
        foreach (var type in types)
        {
            var subjects = type.SubjectTypes.Count == 0 ? [""] : type.SubjectTypes;
            foreach (var subject in subjects.Where(type.ReadsCandidateData))
            {
                var probe = new AiTaskRef(Guid.Empty, type.Type, type.Version, subject, Guid.Empty, null, empty.RootElement.Clone(), null);
                if (type.WebDomains(probe).Count > 0)
                    return $"Тип AI-задачі {type.Type} читає ПД кандидатів (предмет «{subject}»), але оголошує webDomains: веб-доступ таким задачам заборонено.";
            }
        }
        return null;
    }
}
