using Hrm.Platform.Messaging;

namespace Hrm.Modules.Recruiting.Contracts;

[IntegrationEvent("recruiting.requisition-submitted")]
public sealed record RequisitionSubmitted(
    Guid RequisitionId, Guid DepartmentId, string DepartmentName, string PositionName, Guid? RequestedBy)
    : IIntegrationEvent;

[IntegrationEvent("recruiting.requisition-approved")]
public sealed record RequisitionApproved(Guid RequisitionId, Guid VacancyId, Guid DepartmentId, string PositionName)
    : IIntegrationEvent;
