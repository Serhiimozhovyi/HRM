using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Scriban;
using Template = Scriban.Template;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Відтворює email-шаблони Scriban із таблиці notify.template; спільний для листів і перегляду перед відправкою.</summary>
internal sealed class LetterRenderer(NotificationsDbContext db) : ILetterRenderer
{
    public async Task<RenderedLetter?> Render(string templateCode, LetterModel model, CancellationToken ct = default)
    {
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == templateCode && t.Channel == Channels.Email, ct);
        return template is null ? null : new RenderedLetter(Scribe.Render(template.Subject, model), Scribe.Render(template.Body, model));
    }
}

internal static class Scribe
{
    public static string Render(string template, object model)
    {
        var parsed = Template.Parse(template);
        if (parsed.HasErrors) throw new InvalidOperationException($"Шаблон не розібрано: {string.Join("; ", parsed.Messages)}");
        return parsed.Render(model);
    }
}
