using Hrm.Modules.Files.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Files.Endpoints;

internal static class FilesEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/files").WithTags("Files");

        g.MapGet("/{id:guid}", async (Guid id, HttpContext http, IDispatcher d, CancellationToken ct) =>
            {
                var file = await d.Query(new GetFileQuery(id), ct);
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.File(file.Content, file.ContentType, file.Name);
            })
            .WithName("getFile")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(FilesPermissions.Read);
    }
}
