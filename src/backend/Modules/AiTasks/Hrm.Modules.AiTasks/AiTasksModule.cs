using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Hrm.Modules.AiTasks.Application;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Endpoints;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.AiTasks.Mcp;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;

namespace Hrm.Modules.AiTasks;

public static class AiPermissions
{
    public const string TaskView = "ai.task.view";
    public const string TaskRead = "ai.task.read";
    public const string AgentClientManage = "ai.agent-client.manage";
    public const string ToolLogRead = "ai.tool-log.read";
}

/// <summary>
/// AI Tasks (схема <c>ai</c>): загальна черга задач для зовнішнього агента, життєвий цикл й оренда, токени агентів і задач,
/// REST <c>/agent/v1</c>, MCP <c>/mcp</c>, журнал викликів, вебхук-підказка. Про рекрутинг нічого не знає: типи задач
/// реалізують доменні модулі (<see cref="IAiTaskType"/>). HRM сам LLM не викликає (ADR-0007).
/// </summary>
public sealed class AiTasksModule : ModuleBase
{
    public static readonly FeatureDefinition TasksFeature = new(
        AiFeatureKeys.Tasks, "—", "AI-задачі для агента",
        "Вмикає чергу AI-задач: /agent/v1, /mcp, ендпоінти /api/v1/ai і джоби ai-task-expiry та ai-retention. Вимкнено — вони відповідають 404, нові задачі не ставляться.");

    public static readonly FeatureDefinition WebhookFeature = new(
        AiFeatureKeys.AgentWebhook, "—", "Вебхук-підказка агентам",
        "Вмикає вебхук-підказку агентам про нову задачу (без ПД і токена, підпис HMAC). Вимкнено — агенти лише опитують чергу.");

    public override string Name => "AiTasks";
    public override string Schema => "ai";
    public override Type DbContextType => typeof(AiDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [TasksFeature, WebhookFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(AiPermissions.TaskView, "Перегляд стану й скасування своїх AI-задач"),
        new(AiPermissions.TaskRead, "Перегляд черги AI-задач (без змісту)"),
        new(AiPermissions.AgentClientManage, "Реєстрація агентів AI, їхні токени й відкликання"),
        new(AiPermissions.ToolLogRead, "Журнал викликів агентів AI")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<AiDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(AiTaskCreated).Assembly);
        services.Configure<CandidateDataOptions>(configuration.GetSection(CandidateDataOptions.Section));
        services.AddSingleton<CandidateDataGate>();
        services.AddHostedService<AiConfigurationCheck>();
        services.AddScoped<AiAvailability>();
        services.AddScoped<IFeatureGuard, CandidateDataFeatureGuard>();
        services.AddScoped<TaskTransitions>();
        services.AddScoped<AiTaskQueue>();
        services.AddScoped<IAiTaskQueue>(sp => sp.GetRequiredService<AiTaskQueue>());
        services.AddScoped<IAiTaskResults>(sp => sp.GetRequiredService<AiTaskQueue>());
        services.AddScoped<IAiTaskJobs, AiTaskJobs>();
        services.AddScoped<AccessToTask>();
        services.AddScoped<AgentContext>();
        services.AddScoped<AgentWorkflow>();
        services.AddScoped<ToolCallRecorder>();
        services.AddScoped<IAgentHook, WebhookAgentHook>();
        services.AddHttpClient(WebhookAgentHook.ClientName, c => c.Timeout = TimeSpan.FromSeconds(5));
        services.AddHandlersFrom(typeof(AiTasksModule).Assembly);
    }

    /// <summary>Лише для веб-хоста: схеми токенів, ліміти запитів і MCP-сервер без стану.</summary>
    public override void AddWebServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, AgentClientAuthHandler>(AgentSchemes.Client, _ => { })
            .AddScheme<AuthenticationSchemeOptions, AgentTaskAuthHandler>(AgentSchemes.Task, _ => { });
        services.AddAuthorizationBuilder()
            .AddPolicy(AgentSchemes.ClientPolicy, p => p.AddAuthenticationSchemes(AgentSchemes.Client).RequireAuthenticatedUser())
            .AddPolicy(AgentSchemes.TaskPolicy, p => p.AddAuthenticationSchemes(AgentSchemes.Task).RequireAuthenticatedUser()
                .RequireClaim(AgentSchemes.StateClaim, AgentContext.TaskActive))
            .AddPolicy(AgentSchemes.TaskOrCompletedPolicy, p => p.AddAuthenticationSchemes(AgentSchemes.Task).RequireAuthenticatedUser());

        var limits = configuration.GetSection("AiTasks:RateLimit");
        var perAgent = limits.GetValue("AgentPerMinute", 120);
        var perTask = limits.GetValue("TaskPerMinute", 60);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AiRateLimits.Agent, ctx => Window(ctx, perAgent));
            o.AddPolicy(AiRateLimits.Task, ctx => Window(ctx, perTask));
        });

        services.AddMcpServer()
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<AgentToolbox>();
    }

    /// <summary>Розділ ліміту — хеш токена (на токен, не на IP).</summary>
    private static RateLimitPartition<string> Window(HttpContext ctx, int perMinute)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        var key = header.Length == 0
            ? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(header)));
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        });
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => AiEndpoints.MapStaff(endpoints);

    public override void MapRootEndpoints(IEndpointRouteBuilder root)
    {
        AiEndpoints.MapAgent(root);
        root.MapMcp("/mcp")
            .RequireAuthorization(AgentSchemes.TaskOrCompletedPolicy)
            .RequireRateLimiting(AiRateLimits.Task)
            .WithMetadata(new RequireAgentAuthMetadata(AgentSchemes.Task));
    }
}
