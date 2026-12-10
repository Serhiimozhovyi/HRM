using Hrm.Modules.Processes.Application;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Shouldly;

namespace Hrm.UnitTests;

public class ProcessesRulesTests
{
    [Theory]
    [InlineData(true, "hr-requests.salary_change", "hr-requests.salary_change", true, "bpms")]
    [InlineData(true, "hr-requests.salary_change, hr-requests.allowance", "hr-requests.allowance", true, "bpms")]
    [InlineData(true, "hr-requests.salary_change", "hr-requests.transfer", true, "manual")]
    [InlineData(false, "hr-requests.salary_change", "hr-requests.salary_change", true, "manual")]
    [InlineData(true, "hr-requests.salary_change", "hr-requests.salary_change", false, "manual")]
    [InlineData(true, "", "hr-requests.salary_change", true, "manual")]
    public void Engine_is_bpms_only_for_listed_keys_with_toggle_and_client(bool toggle, string keys, string key, bool client, string expected) =>
        EngineChoice.Choose(toggle, keys, key, client).ShouldBe(expected);

    [Fact]
    public void Start_data_accepts_ids_codes_and_dates_only()
    {
        ProcessStartRules.Check(new Dictionary<string, string>
        {
            ["request_id"] = Guid.NewGuid().ToString(), ["type"] = "salary_change", ["due_on"] = "2026-12-15"
        }).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("name", "Іваненко Іван")]
    [InlineData("salary", "25000.50")]
    [InlineData("salary", "25000,50")]
    [InlineData("Comment", "x")]
    [InlineData("note", "дуже довгий текст з пробілами")]
    public void Start_data_rejects_names_amounts_with_kopecks_and_free_text(string key, string value)
    {
        var errors = ProcessStartRules.Check(new Dictionary<string, string> { [key] = value });
        errors.ShouldNotBeEmpty();
        errors.ShouldAllBe(e => !e.Contains(value));
    }

    [Fact]
    public void Start_data_is_capped_at_twenty_entries()
    {
        var data = Enumerable.Range(0, 21).ToDictionary(i => $"k{i}", i => "v");
        ProcessStartRules.Check(data).ShouldNotBeEmpty();
    }

    private static BpmsFeatureGuard Guard(string? client, string environment)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(client is null ? [] : new Dictionary<string, string?> { ["Processes:Bpms:Client"] = client }).Build();
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(environment);
        return new BpmsFeatureGuard(configuration, env);
    }

    [Fact]
    public async Task Bpms_toggle_cannot_be_enabled_without_a_client_or_with_the_stub_outside_local_and_testing()
    {
        (await Should.ThrowAsync<AppException>(() => Guard(null, "Local").EnsureCanEnable(ProcessesFeatureKeys.Bpms))).Code.ShouldBe("bpms_client_missing");
        (await Should.ThrowAsync<AppException>(() => Guard("Stub", "Production").EnsureCanEnable(ProcessesFeatureKeys.Bpms))).Code.ShouldBe("bpms_stub_forbidden");
        await Guard("Stub", "Local").EnsureCanEnable(ProcessesFeatureKeys.Bpms);
        await Guard("Stub", "Testing").EnsureCanEnable(ProcessesFeatureKeys.Bpms);
        await Guard(null, "Production").EnsureCanEnable("hr-requests");
    }
}
