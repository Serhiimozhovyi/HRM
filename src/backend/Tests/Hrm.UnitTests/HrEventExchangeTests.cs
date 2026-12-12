using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Кадрові події, PR 3 (TDD hr-events-orders): правила звірки, пакет наказу з окладом і без, перевірка адаптерів, цикл адаптера в домені. Вигадані дані.</summary>
public class HrEventExchangeTests
{
    private static readonly DateOnly Monday = new(2027, 3, 1);
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Dept = Guid.CreateVersion7();
    private static readonly Guid Target = Guid.CreateVersion7();
    private static readonly Guid Pos = Guid.CreateVersion7();

    private static HrEventPlacementFact At(Guid dept, Guid? pos, DateOnly start, DateOnly? end = null) => new(dept, pos, start, end);

    [Fact]
    public void Reconcile_rules_match_and_flag_differences_for_three_kinds()
    {
        var date = Monday.AddDays(10);
        // Прийом: відносини в підрозділі з тією самою датою — збіг; інша дата в межах 60 днів — date_differs; давні відносини — не результат події.
        HrEventReconcile.Hire(date, Dept, [At(Dept, Pos, date)]).ShouldBe(HrEventReconcileResult.Match);
        HrEventReconcile.Hire(date, Dept, [At(Dept, Pos, date.AddDays(3))]).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        HrEventReconcile.Hire(date, Dept, [At(Dept, Pos, date.AddDays(-400))]).ShouldBe(HrEventReconcileResult.NotFound);
        HrEventReconcile.Hire(date, Dept, [At(Target, Pos, date)]).ShouldBe(HrEventReconcileResult.NotFound);

        // Переведення: цільовий підрозділ і посада з датою — збіг; інша дата — date_differs; інша посада — position_differs; старе місце не рахується.
        HrEventReconcile.Transfer(date, Target, Pos, [At(Dept, Pos, date.AddDays(-500)), At(Target, Pos, date)]).Matched.ShouldBeTrue();
        HrEventReconcile.Transfer(date, Target, null, [At(Target, Guid.CreateVersion7(), date)]).Matched.ShouldBeTrue();
        HrEventReconcile.Transfer(date, Target, Pos, [At(Target, Pos, date.AddDays(7))]).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        HrEventReconcile.Transfer(date, Target, Pos, [At(Target, Guid.CreateVersion7(), date)]).MismatchCode.ShouldBe(HrEventMismatchCodes.PositionDiffers);
        HrEventReconcile.Transfer(date, Target, Pos, [At(Dept, Pos, date.AddDays(-500))]).ShouldBe(HrEventReconcileResult.NotFound);

        // Звільнення: дата закінчення = останній день — збіг; інша — date_differs; немає дати — чекаємо.
        HrEventReconcile.Dismissal(date, date).Matched.ShouldBeTrue();
        HrEventReconcile.Dismissal(date, date.AddDays(1)).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        HrEventReconcile.Dismissal(date, null).ShouldBe(HrEventReconcileResult.NotFound);
    }

    private static HrOrderPackageItem Item(decimal? salary, bool hidden) => new(
        Guid.CreateVersion7(), "HE-000042", HrEventKinds.Transfer, "Переведення", Monday, null, null, Guid.CreateVersion7(), "file:org", "P-0042",
        "Вигаданенко Петро", true, Guid.CreateVersion7(), Dept, "Відділ А", "Агроном", Target, "Відділ Б", Pos, "Старший агроном", null, "15-ос", Monday, salary, hidden);

    [Fact]
    public void Package_has_salary_column_only_without_salary_hidden()
    {
        var withSalary = new HrOrderPackage(HrEventSystems.OneC, Now, false, [Item(48750m, false)]);
        using (var json = JsonDocument.Parse(HrOrderPackageFiles.ToJson(withSalary)))
        {
            json.RootElement.GetProperty("salary_hidden").GetBoolean().ShouldBeFalse();
            json.RootElement.GetProperty("items")[0].GetProperty("new_salary").GetDecimal().ShouldBe(48750m);
            json.RootElement.GetProperty("items")[0].GetProperty("person").GetProperty("ext_ref").GetString().ShouldBe("P-0042");
        }
        HrOrderPackageFiles.Headers(false).ShouldContain("Новий оклад");
        using (var book = new XLWorkbook(new MemoryStream(HrOrderPackageFiles.ToXlsx(withSalary))))
        {
            var sheet = book.Worksheets.First();
            sheet.Row(1).CellsUsed().Select(c => c.GetString()).ShouldContain("Новий оклад");
            sheet.Row(2).CellsUsed().Select(c => c.GetString()).ShouldContain("48750");
        }

        var hidden = new HrOrderPackage(HrEventSystems.OneC, Now, true, [Item(null, true)]);
        var text = System.Text.Encoding.UTF8.GetString(HrOrderPackageFiles.ToJson(hidden));
        text.ShouldNotContain("new_salary");
        using (var json = JsonDocument.Parse(text)) json.RootElement.GetProperty("salary_hidden").GetBoolean().ShouldBeTrue();
        HrOrderPackageFiles.Headers(true).ShouldNotContain("Новий оклад");
        using (var book = new XLWorkbook(new MemoryStream(HrOrderPackageFiles.ToXlsx(hidden))))
            book.Worksheets.First().Row(1).CellsUsed().Select(c => c.GetString()).ShouldNotContain("Новий оклад");
        // ToString рядка не друкує ні ПІБ, ні суми.
        Item(48750m, false).ToString().ShouldNotContain("48750");
        Item(48750m, false).ToString().ShouldNotContain("Вигаданенко");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Astarta_PredProd")]
    public void Stub_adapter_is_refused_outside_local_ci_testing(string environment) =>
        Should.Throw<InvalidOperationException>(() => HrEventAdapters.Validate("stub", "manual", environment, true)).Message.ShouldContain("stub");

    [Fact]
    public void Adapter_configuration_is_validated()
    {
        HrEventAdapters.Validate("manual", "manual", "Production", false);
        HrEventAdapters.Validate("stub", "stub", "Testing", true);
        Should.Throw<InvalidOperationException>(() => HrEventAdapters.Validate("stub", "manual", "Local", false)).Message.ShouldContain("AllowStub");
        Should.Throw<InvalidOperationException>(() => HrEventAdapters.Validate("onec", "manual", "Local", true)).Message.ShouldContain("ще не реалізовано");
        Should.Throw<InvalidOperationException>(() => HrEventAdapters.Validate("manual", "docnet", "Local", true)).Message.ShouldContain("ще не реалізовано");
        Should.Throw<InvalidOperationException>(() => HrEventAdapters.Validate("sap", "manual", "Local", true)).Message.ShouldContain("невідомий");
    }

    private static HrEvent OpenAtOneC(string kind = HrEventKinds.Transfer)
    {
        var e = HrEvent.Open(kind, HrEventOrigins.Manual, null, null, Guid.CreateVersion7(), Guid.CreateVersion7(), Dept, Target, null, null, Monday.AddDays(20), null,
            HrEventConfig.Default.StepsFor(kind), [], false, null, Now, Monday, HrEventTerms.Default);
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, null, Now, Monday, HrEventTerms.Default, null, null, "");
        return e;
    }

    [Fact]
    public void Adapter_cycle_accepts_registers_and_fails_after_max_attempts()
    {
        var e = OpenAtOneC();
        e.AdapterAccepted(HrEventSteps.OneC, "STUB-42", Now);
        e.Active!.Status.ShouldBe(HrEventStepStatuses.WaitingAdapter);
        e.Active.ExternalRef.ShouldBe("STUB-42");
        e.AdapterRegistered(HrEventSteps.OneC, "42-к", Monday, Now, Monday, HrEventTerms.Default);
        var onec = e.Steps.Single(s => s.Code == HrEventSteps.OneC);
        onec.Status.ShouldBe(HrEventStepStatuses.Done);
        onec.DoneOrigin.ShouldBe(HrEventDoneOrigins.Adapter);
        onec.Reference.ShouldBe("42-к");
        e.CurrentStep.ShouldBe(HrEventSteps.DocNet);

        var f = OpenAtOneC();
        for (var i = 0; i < 2; i++) f.AdapterAttemptFailed(HrEventSteps.OneC, "timeout", false, 3, Now).ShouldBeFalse();
        f.AdapterAttemptFailed(HrEventSteps.OneC, "timeout", false, 3, Now).ShouldBeTrue();
        f.Active!.Status.ShouldBe(HrEventStepStatuses.Failed);
        f.Log.Count(l => l.Kind == HrEventLogKinds.AdapterFailed).ShouldBe(1);
        // Повтор — знову активний; ручне закриття працює й без повтору.
        f.RetryAdapter(HrEventSteps.OneC, null, Now);
        f.Active!.Status.ShouldBe(HrEventStepStatuses.Active);
        f.Active.AdapterAttempts.ShouldBe(0);
        Should.Throw<Hrm.Platform.Domain.AppException>(() => f.RetryAdapter(HrEventSteps.OneC, null, Now)).Code.ShouldBe("invalid_step");
        f.AdapterAttemptFailed(HrEventSteps.OneC, "rejected", true, 5, Now).ShouldBeTrue();
        f.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, null, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        f.CurrentStep.ShouldBe(HrEventSteps.DocNet);
    }

    [Fact]
    public void Reconcile_mismatch_raises_event_once_per_code_and_match_closes_event()
    {
        var e = OpenAtOneC(HrEventKinds.Dismissal);
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, null, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        e.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, null, Now, Monday, HrEventTerms.Default, "DN-1", null, "");
        e.Status.ShouldBe(HrEventStatuses.AwaitingConfirmation);
        e.ClearEvents();
        e.FlagReconcileMismatch(HrEventMismatchCodes.DateDiffers, Now).ShouldBeTrue();
        e.FlagReconcileMismatch(HrEventMismatchCodes.DateDiffers, Now).ShouldBeFalse();
        e.IntegrationEvents.OfType<HrEventMismatch>().Single().Code.ShouldBe(HrEventMismatchCodes.DateDiffers);
        e.ClearReconcileMismatch(Now).ShouldBeTrue();
        e.MismatchCode.ShouldBeNull();
        e.ConfirmByReconcile(Now, Monday, HrEventTerms.Default);
        e.Status.ShouldBe(HrEventStatuses.Done);
        e.Steps.Single(s => s.Code == HrEventSteps.Confirm).DoneOrigin.ShouldBe(HrEventDoneOrigins.Reconcile);
    }
}
