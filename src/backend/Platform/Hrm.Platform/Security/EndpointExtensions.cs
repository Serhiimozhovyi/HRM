using Hrm.Platform.Domain;
using Hrm.Platform.Features;

namespace Hrm.Platform.Security;

public sealed record RequirePermissionMetadata(string Permission);
public sealed record RequireFeatureMetadata(string Key);
public sealed record RequireAnyPermissionMetadata(IReadOnlyList<string> Permissions);
public sealed record RequireAnyFeatureMetadata(IReadOnlyList<string> Keys);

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

    /// <summary>
    /// Ендпоінт відкритий, якщо користувач має хоча б один із дозволів (область рядків перевіряє обробник). Перший дозвіл — у
    /// <see cref="RequirePermissionMetadata"/>, щоб архітектурні тести бачили дозвіл ендпоінта.
    /// </summary>
    public static TBuilder RequireAnyPermission<TBuilder>(this TBuilder builder, params string[] permissions)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.WithMetadata(new RequirePermissionMetadata(permissions[0]), new RequireAnyPermissionMetadata(permissions));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var user = ctx.HttpContext.RequestServices.GetRequiredService<ICurrentUser>();
            if (!permissions.Any(user.Has)) throw new ForbiddenException();
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>Ендпоінт працює, якщо ввімкнено хоча б один із тоглів (дані вимкнених областей відсікає обробник); інакше 404.</summary>
    public static TBuilder RequireAnyFeature<TBuilder>(this TBuilder builder, params string[] keys)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RequireFeatureMetadata(keys[0]), new RequireAnyFeatureMetadata(keys));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var toggles = ctx.HttpContext.RequestServices.GetRequiredService<IFeatureToggles>();
            foreach (var key in keys)
                if (await toggles.IsEnabled(key, ctx.HttpContext.RequestAborted)) return await next(ctx);
            throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
        });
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
