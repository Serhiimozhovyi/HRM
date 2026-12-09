using Shouldly;
using System.Text.Json;
using Hrm.Modules.AiTasks.Application;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.Recruiting.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Hrm.UnitTests;

public class AiTasksTests
{
    private static CandidateDataGate Gate(string environment, bool approved = false, string reference = "", string on = "", bool enforce = false)
    {
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(environment);
        return new CandidateDataGate(Options.Create(new CandidateDataOptions
        {
            Approved = approved, ApprovalRef = reference, ApprovedOn = on, Enforce = enforce
        }), env);
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("Testing")]
    public void Gate_is_open_in_local_and_testing_environments(string environment) => Gate(environment).IsOpen.ShouldBeTrue();

    [Theory]
    [InlineData("Astarta_PredProd")]
    [InlineData("Astarta_Prod")]
    [InlineData("Production")]
    [InlineData("Test")]
    [InlineData("Development")]
    public void Gate_is_closed_elsewhere_until_approved(string environment) => Gate(environment).IsOpen.ShouldBeFalse();

    [Fact]
    public void Approval_date_must_be_iso()
    {
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1", on: "01.12.2026").IsOpen.ShouldBeFalse();
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1", on: "12/01/2026").IsOpen.ShouldBeFalse();
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1", on: "2026-12-01").IsOpen.ShouldBeTrue();
    }

    private static IConfigurationRoot Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Theory]
    [InlineData("Host=localhost;Database=hrm", "http://localhost:5090", false)]
    [InlineData("Host=127.0.0.1;Port=5432;Database=hrm", "http://portal.test", false)]
    [InlineData("Host=hrm-prod.postgres.database.azure.com;Database=hrm", "", true)]
    [InlineData("Host=localhost;Database=hrm", "https://portal.astarta.ua", true)]
    public void Production_markers_are_detected(string connection, string portal, bool expected) =>
        (CandidateDataGate.ProductionMarkers(Config(new() { ["ConnectionStrings:Hrm"] = connection, ["Portal:PublicBaseUrl"] = portal })) is not null)
            .ShouldBe(expected);

    [Fact]
    public void Approval_is_read_only_from_json_files_not_from_environment_variables()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "appsettings.json"),
                """{"AiTasks":{"CandidatePersonalData":{"Approved":false,"ApprovalRef":"","ApprovedOn":""}}}""");
            var config = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(dir.FullName, "appsettings.json"))
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    // Як змінні середовища AiTasks__CandidatePersonalData__Approved=true тощо.
                    ["AiTasks:CandidatePersonalData:Approved"] = "true",
                    ["AiTasks:CandidatePersonalData:ApprovalRef"] = "FAKE",
                    ["AiTasks:CandidatePersonalData:ApprovedOn"] = "2026-12-01",
                    ["AiTasks:CandidatePersonalData:Enforce"] = "true"
                })
                .Build();
            var options = new CandidateDataOptions();

            CandidateDataGate.Bind(options, config);

            options.Approved.ShouldBeFalse();
            options.ApprovalRef.ShouldBe("");
            options.Enforce.ShouldBeTrue();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData("model_error", "model_error")]
    [InlineData("unreadable_file", "unreadable_file")]
    [InlineData("Іван Петренко, тел. 0501234567", "agent_failure")]
    [InlineData("", "agent_failure")]
    [InlineData(null, "agent_failure")]
    public void Failure_code_is_whitelisted(string? code, string expected) => AgentText.FailureCode(code).ShouldBe(expected);

    [Fact]
    public void Model_and_run_id_are_whitelisted()
    {
        AgentText.Model("claude-opus-4-5-20251101").ShouldBe("claude-opus-4-5-20251101");
        AgentText.Model("<script>alert(1)</script>").ShouldBe(AgentText.UnknownModel);
        AgentText.Model(new string('a', 101)).ShouldBe(AgentText.UnknownModel);
        AgentText.RunId("run-1").ShouldBe("run-1");
        AgentText.RunId("Резюме Іван").ShouldBeNull();
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Webhook_allows_only_public_addresses(string ip, bool expected) =>
        WebhookAddressPolicy.IsPublic(System.Net.IPAddress.Parse(ip)).ShouldBe(expected);

    [Fact]
    public void Webhook_handler_does_not_follow_redirects() => WebhookAddressPolicy.Handler(relaxed: false).AllowAutoRedirect.ShouldBeFalse();

    [Fact]
    public void Gate_opens_only_with_reference_and_date()
    {
        Gate("Astarta_Prod", approved: true).IsOpen.ShouldBeFalse();
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1").IsOpen.ShouldBeFalse();
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1", on: "2026-12-01").IsOpen.ShouldBeTrue();
    }

    [Fact]
    public void Gate_can_be_enforced_in_testing_environment() => Gate("Testing", enforce: true).IsOpen.ShouldBeFalse();

    [Fact]
    public void Gate_validation_rejects_approval_without_reference() =>
        CandidateDataGate.Validate(new CandidateDataOptions { Approved = true }).ShouldNotBeNull();

    [Fact]
    public void Tokens_have_distinct_prefixes_and_are_hashed()
    {
        var agent = AgentTokens.NewAgentToken();
        var task = AgentTokens.NewTaskToken();

        AgentTokens.LooksLike(agent, AgentTokens.AgentPrefix).ShouldBeTrue();
        AgentTokens.LooksLike(agent, AgentTokens.TaskPrefix).ShouldBeFalse();
        AgentTokens.LooksLike(task, AgentTokens.TaskPrefix).ShouldBeTrue();
        AgentTokens.Hash(agent).ShouldNotContain(agent);
        AgentTokens.Hash(agent).ShouldBe(AgentTokens.Hash(agent));
        AgentTokens.Hash(agent).ShouldNotBe(AgentTokens.Hash(task));
        AgentTokens.LooksLike("hrmak_short", AgentTokens.AgentPrefix).ShouldBeFalse();
    }

    [Fact]
    public void Generated_schema_describes_result_fields()
    {
        var schema = AiResultSchema.For(typeof(ShortlistResult)).ToJsonString();

        schema.ShouldContain("ranking");
        schema.ShouldContain("alias");
        schema.ShouldContain("additionalProperties");
    }

    [Fact]
    public void Strict_parse_rejects_unknown_fields()
    {
        var json = JsonDocument.Parse("""{"criteria":[],"ranking":[],"extra":1}""").RootElement;

        var (_, errors) = AiResultSchema.Parse(json, typeof(ShortlistResult));

        errors.ShouldNotBeEmpty();
    }

    [Fact]
    public void Strict_parse_rejects_numbers_as_strings()
    {
        var json = JsonDocument.Parse("""{"criteria":[],"ranking":[{"alias":"c01","score":"90","fit":"strong","strengths":[],"gaps":[],"explanation":"ok"}]}""").RootElement;

        var (_, errors) = AiResultSchema.Parse(json, typeof(ShortlistResult));

        errors.ShouldNotBeEmpty();
    }

    [Fact]
    public void Validation_rejects_out_of_range_score_and_too_few_questions()
    {
        var ranking = JsonDocument.Parse("""{"criteria":[],"ranking":[{"alias":"c01","score":150,"fit":"strong","strengths":[],"gaps":[],"explanation":"ok"}]}""").RootElement;
        var (value, errors) = AiResultSchema.Parse(ranking, typeof(ShortlistResult));
        (errors.Count > 0 || AiResultSchema.Validate(value!).Count > 0).ShouldBeTrue();

        var questions = JsonDocument.Parse("""{"questions":[],"criteria":[]}""").RootElement;
        var (q, qErrors) = AiResultSchema.Parse(questions, typeof(InterviewQuestionsResult));
        (qErrors.Count > 0 || AiResultSchema.Validate(q!).Count > 0).ShouldBeTrue();
    }

    [Fact]
    public void Valid_resume_result_passes()
    {
        var json = JsonDocument.Parse("""{"fullName":"Іван Тестовий","emails":[],"phones":[],"skills":["C#"],"confidence":{"skills":0.9},"warnings":[]}""").RootElement;

        var (value, errors) = AiResultSchema.Parse(json, typeof(ResumeParseResult));

        errors.ShouldBeEmpty();
        AiResultSchema.Validate(value!).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"criteria":[],"ranking":null}""")]
    [InlineData("""{"criteria":null,"ranking":[]}""")]
    [InlineData("""{"criteria":[null],"ranking":[]}""")]
    [InlineData("""{"criteria":[],"ranking":[null]}""")]
    [InlineData("""{"criteria":[]}""")]
    [InlineData("""{"criteria":[],"ranking":[{"alias":"c01","score":90,"fit":"strong","strengths":null,"gaps":[],"explanation":"ok"}]}""")]
    [InlineData("""{"criteria":[],"ranking":[{"alias":null,"score":90,"fit":"strong","strengths":[],"gaps":[],"explanation":"ok"}]}""")]
    [InlineData("""{"criteria":[],"ranking":[{"score":90,"fit":"strong"}]}""")]
    [InlineData("""null""")]
    public void Strict_parse_rejects_nulls_and_missing_required_members(string json)
    {
        var (_, errors) = AiResultSchema.Parse(JsonDocument.Parse(json).RootElement, typeof(ShortlistResult));

        errors.ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("""{"emails":null}""")]
    [InlineData("""{"skills":["C#",null]}""")]
    [InlineData("""{"experience":[null]}""")]
    [InlineData("""{"questions":[]}""")]
    public void Strict_parse_rejects_null_in_resume_lists(string json)
    {
        var type = json.Contains("questions") ? typeof(InterviewQuestionsResult) : typeof(ResumeParseResult);

        var (_, errors) = AiResultSchema.Parse(JsonDocument.Parse(json).RootElement, type);

        errors.ShouldNotBeEmpty();
    }

    [Fact]
    public void Sanitize_strips_control_characters_from_strings()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse("""{"a":"x\u0000y","b":["z\u0007"]}""")!;

        AiResultSchema.Sanitize(node);

        node["a"]!.GetValue<string>().ShouldBe("xy");
        node["b"]![0]!.GetValue<string>().ShouldBe("z");
    }
}

public class AiSchemaFirstUseTests
{
    // Схема генерується до будь-якого розбору: опції мають власний резолвер (інакше InvalidOperationException).
    [Fact]
    public void Schema_can_be_generated_before_any_parse() =>
        Should.NotThrow(() => AiResultSchema.For(typeof(ResumeParseResult)));
}
