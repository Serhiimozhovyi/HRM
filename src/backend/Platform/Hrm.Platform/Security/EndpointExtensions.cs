using Hrm.Platform.Domain;
using Hrm.Platform.Features;

namespace Hrm.Platform.Security;

public sealed record RequirePermissionMetadata(string Permission);
public sealed record RequireFeatureMetadata(string Key);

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
