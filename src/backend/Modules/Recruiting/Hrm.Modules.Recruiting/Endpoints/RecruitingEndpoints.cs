using System.Text.Json;
using Hrm.Modules.Recruiting.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Recruiting.Endpoints;

public sealed record CreateRequisitionRequest(Guid StaffingUnitId, int Headcount, JsonElement? Fields);
public sealed record DecisionRequest(string? Comment);

internal static class RecruitingEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/recruiting").WithTags("Recruiting");
        var feature = RecruitingModule.RequisitionsFeature.Key;

        g.MapGet("/requisitions", (string? cursor, int? limit, string? status, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListRequisitionsQuery(cursor, limit ?? 25, status), ct))
            .WithName("listRequisitions")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionRead);

        g.MapGet("/requisitions/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetRequisitionQuery(id), ct))
            .WithName("getRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionRead);

        g.MapPost("/requisitions", async (CreateRequisitionRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateRequisitionCommand(body.StaffingUnitId, body.Headcount, body.Fields), ct);
                return TypedResults.Created($"/api/v1/recruiting/requisitions/{result.Id}", result);
            })
            .WithName("createRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionCreate);

        g.MapPost("/requisitions/{id:guid}/submit", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Send(new SubmitRequisitionCommand(id), ct))
            .WithName("submitRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionSubmit);

        g.MapPost("/requisitions/{id:guid}/approve", (Guid id, DecisionRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ApproveRequisitionCommand(id, body?.Comment), ct))
            .WithName("approveRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapPost("/requisitions/{id:guid}/reject", (Guid id, DecisionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new RejectRequisitionCommand(id, body.Comment ?? ""), ct))
            .WithName("rejectRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapGet("/vacancies", (IDispatcher d, CancellationToken ct) => d.Query(new ListVacanciesQuery(), ct))
            .WithName("listVacancies")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.VacancyRead);
    }
}
