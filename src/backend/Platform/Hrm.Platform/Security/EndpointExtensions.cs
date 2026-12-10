using Hrm.Platform.Domain;
using Hrm.Platform.Features;

namespace Hrm.Platform.Security;

public sealed record RequirePermissionMetadata(string Permission);
public sealed record RequireFeatureMetadata(string Key);

/// <summary>Ендпоінт для будь-якого автентифікованого користувача: дозволи й область перевіряє сам обробник (джерела даних).</summary>
public sealed record AuthenticatedOnlyMetadata;

public static class EndpointExtensions
{
    /// <summary>Ендпоінт без дозволу не проходить архітектурний тест.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.WithMetadata(new RequirePermissionMetadata(permission));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var user = ctx.HttpContext.RequestServices.GetRequiredService<ICurrentUser>();
            if (!user.Has(permission)) throw new ForbiddenException();
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>
    /// Лише автентифікація, без дозволу: відповідь складається з даних, кожне джерело яких саме перевіряє дозволи й область
    /// (напр. вхідні дії). Архітектурний тест приймає такий ендпоінт замість <see cref="RequirePermission"/>.
    /// </summary>
    public static TBuilder RequireAuthenticatedUser<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.WithMetadata(new AuthenticatedOnlyMetadata());
        return builder;
    }

    /// <summary>Якщо тогл вимкнено — ендпоінт поводиться як неіснуючий (404).</summary>
    public static TBuilder RequireFeature<TBuilder>(this TBuilder builder, string key)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RequireFeatureMetadata(key));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var toggles = ctx.HttpContext.RequestServices.GetRequiredService<IFeatureToggles>();
            if (!await toggles.IsEnabled(key, ctx.HttpContext.RequestAborted))
                throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
            return await next(ctx);
        });
        return builder;
    }
}
