using Shouldly;
using System.Text.Json;
using Hrm.Modules.AiTasks.Application;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.Recruiting.Application.Ai;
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
    [InlineData("Test")]
    [InlineData("Testing")]
    public void Gate_is_open_in_local_and_test_environments(string environment) => Gate(environment).IsOpen.ShouldBeTrue();

    [Theory]
    [InlineData("Astarta_PredProd")]
    [InlineData("Astarta_Prod")]
    [InlineData("Production")]
    public void Gate_is_closed_elsewhere_until_approved(string environment) => Gate(environment).IsOpen.ShouldBeFalse();

    [Fact]
    public void Gate_opens_only_with_reference_and_date()
    {
        Gate("Astarta_Prod", approved: true).IsOpen.ShouldBeFalse();
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1").IsOpen.ShouldBeFalse();
        Gate("Astarta_Prod", approved: true, reference: "LEGAL-1", on: "2026-12-01").IsOpen.ShouldBeTrue();
    }

    [Fact]
    public void Gate_can_be_enforced_in_test_environment() => Gate("Test", enforce: true).IsOpen.ShouldBeFalse();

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
