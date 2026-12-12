using System.ComponentModel;
using System.Text.Json;
using Hrm.Modules.AiTasks.Application;
using Hrm.Platform.Domain;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Hrm.Modules.AiTasks.Mcp;

/// <summary>
/// MCP-сервер агента (<c>/mcp</c>, без стану): лише ці шість інструментів. Немає інструмента, що змінює кандидата, заявку чи
/// будь-що поза результатом цієї задачі. Кожен виклик пишеться в tool_call_log.
/// </summary>
[McpServerToolType]
internal sealed class AgentToolbox(AgentWorkflow workflow, ToolCallRecorder recorder)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "get_task"), Description("Опис задачі: тип, інструкції, строки, ресурси й JSON Schema результату.")]
    public Task<string> GetTask(CancellationToken ct) =>
        Call("get_task", async () => JsonSerializer.Serialize(await workflow.GetTask(ct), Json));

    [McpServerTool(Name = "get_task_input"), Description("Вхідні дані задачі (мінімізований JSON). Дані резюме й інші ресурси читаються через get_resource.")]
    public Task<string> GetTaskInput(CancellationToken ct) =>
        Call("get_task_input", async () => (await workflow.GetInput(ct)).ToJsonString(Json));

    [McpServerTool(Name = "get_resource"), Description("Вміст ресурсу задачі за ref з get_task. Текст — як є; якщо тексту немає (скан, зображення) — JSON з mimeType і base64.")]
    public Task<string> GetResource([Description("ref ресурсу, напр. resume")] string reference, CancellationToken ct) =>
        Call("get_resource", async () =>
        {
            var resource = await workflow.GetResource(reference, ct);
            return resource.Text ?? JsonSerializer.Serialize(
                new { mimeType = resource.ContentType, name = resource.Name, base64 = Convert.ToBase64String(resource.Bytes ?? []) }, Json);
        });

    [McpServerTool(Name = "extend_lease"), Description("Продовжує оренду задачі (не далі строку задачі).")]
    public Task<string> ExtendLease(CancellationToken ct) =>
        Call("extend_lease", async () => JsonSerializer.Serialize(new { leaseUntil = await workflow.ExtendLease(ct) }, Json));

    [McpServerTool(Name = "submit_result"), Description("Єдиний результат задачі за resultSchema. model — фактичний id моделі; agentRunId — id запуску агента.")]
    public Task<string> SubmitResult(JsonElement result, string model, string? agentRunId, CancellationToken ct) =>
        Call("submit_result", async () =>
        {
            // Клієнти MCP (зокрема claude -p) інколи передають об'єкт результату рядком із JSON — розгортаємо його.
            if (result.ValueKind == JsonValueKind.String && result.GetString() is { } raw && raw.TrimStart().StartsWith('{'))
            {
                try { using var doc = JsonDocument.Parse(raw); result = doc.RootElement.Clone(); }
                catch (JsonException) { }
            }
            var outcome = await workflow.Submit(result, model, agentRunId, ct);
            if (outcome is SubmitInvalid invalid)
                throw new McpException("Результат не пройшов перевірку"
                    + (invalid.TaskFailed ? " (ліміт спроб вичерпано, задачу завершено з помилкою)" : "")
                    + ": " + string.Join(" | ", invalid.Errors.Take(20)));
            return JsonSerializer.Serialize(new { status = ((SubmitCompleted)outcome).AlreadyCompleted ? "already_completed" : "completed" }, Json);
        });

    [McpServerTool(Name = "report_failure"), Description("Повідомляє, що задачу виконати неможливо. retryable — чи є сенс повторити пізніше.")]
    public Task<string> ReportFailure(string code, string? message, bool retryable, CancellationToken ct) =>
        Call("report_failure", async () =>
        {
            await workflow.ReportFailure(code, message, retryable, ct);
            return JsonSerializer.Serialize(new { status = retryable ? "requeued_or_failed" : "failed" }, Json);
        });

    private async Task<string> Call(string tool, Func<Task<string>> action)
    {
        try
        {
            return await recorder.Run($"mcp:{tool}", action);
        }
        catch (McpException)
        {
            throw;
        }
        catch (AppException ex)
        {
            throw new McpException(ex.Message);
        }
    }
}
