using System.Diagnostics;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Platform.Domain;

namespace Hrm.Modules.AiTasks.Application;

/// <summary>Пише tool_call_log: що викликано, результат і тривалість; значень аргументів не зберігає.</summary>
internal sealed class ToolCallRecorder(AiDbContext db, AgentContext agent, TimeProvider time, IHttpContextAccessor http)
{
    public async Task<T> Run<T>(string endpoint, Func<Task<T>> action, Func<T, string>? outcomeOf = null)
    {
        var watch = Stopwatch.StartNew();
        var outcome = ToolOutcomes.Ok;
        try
        {
            var result = await action();
            if (outcomeOf is not null) outcome = outcomeOf(result);
            return result;
        }
        catch (AppException ex)
        {
            outcome = ex.Status switch { 401 or 403 => ToolOutcomes.Denied, 400 or 422 => ToolOutcomes.Invalid, _ => ToolOutcomes.Error };
            throw;
        }
        catch
        {
            outcome = ToolOutcomes.Error;
            throw;
        }
        finally
        {
            if (outcome == ToolOutcomes.Denied) AiMetrics.Denied.Add(1);
            // Після збою в контексті можуть лишитися незбережені зміни задачі: пишемо лише рядок журналу.
            db.ChangeTracker.Clear();
            db.ToolCalls.Add(new ToolCallLog
            {
                TaskId = agent.TaskId, TokenId = agent.TokenId, ClientId = agent.ClientId == Guid.Empty ? null : agent.ClientId,
                Endpoint = endpoint, Outcome = outcome, DurationMs = (int)watch.ElapsedMilliseconds,
                Ip = http.HttpContext?.Connection.RemoteIpAddress?.ToString(), At = time.GetUtcNow()
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }
}
