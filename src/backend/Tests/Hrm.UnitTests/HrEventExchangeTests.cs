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

    // ---- Рев'ю PR 3 ----

    [Fact]
    public void Transfer_reconcile_ignores_the_placement_held_before_the_event()
    {
        var date = Monday.AddDays(10);
        var source = Guid.CreateVersion7();
        var otherPos = Guid.CreateVersion7();
        HrEventPlacementFact Placement(Guid dept, Guid? pos, DateOnly start, DateOnly? end = null, Guid? employment = null) => new(dept, pos, start, end, employment);

        // Переведення в межах того самого підрозділу: старе місце (відносини-джерело, почались 20 днів тому) — не розбіжність ні дати, ні посади.
        HrEventReconcile.Transfer(date, Dept, Pos, [Placement(Dept, otherPos, date.AddDays(-20), null, source)], source).ShouldBe(HrEventReconcileResult.NotFound);
        HrEventReconcile.Transfer(date, Dept, null, [Placement(Dept, Pos, date.AddDays(-20), null, source)], source).ShouldBe(HrEventReconcileResult.NotFound);
        // Те саме місце, що закінчилось до дати події, — теж стан до події.
        HrEventReconcile.Transfer(date, Dept, Pos, [Placement(Dept, Pos, date.AddDays(-30), date.AddDays(-1))]).ShouldBe(HrEventReconcileResult.NotFound);
        // Нове місце, яке створило переведення: збіг; та сама дата на іншій посаді — position_differs; та сама посада з іншою датою — date_differs.
        HrEventReconcile.Transfer(date, Dept, Pos, [Placement(Dept, otherPos, date.AddDays(-20), date.AddDays(-1), source), Placement(Dept, Pos, date)], source)
            .ShouldBe(HrEventReconcileResult.Match);
        HrEventReconcile.Transfer(date, Dept, Pos, [Placement(Dept, otherPos, date.AddDays(-20), null, source), Placement(Dept, otherPos, date)], source)
            .MismatchCode.ShouldBe(HrEventMismatchCodes.PositionDiffers);
        HrEventReconcile.Transfer(date, Target, Pos, [Placement(Target, Pos, date.AddDays(3))]).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        // І посада, і дата інші — не результат цієї події: чекаємо.
        HrEventReconcile.Transfer(date, Target, Pos, [Placement(Target, otherPos, date.AddDays(3))]).ShouldBe(HrEventReconcileResult.NotFound);
    }

    [Fact]
    public void Reconcile_window_is_sixty_days_inclusive()
    {
        var date = Monday.AddDays(100);
        HrEventReconcile.Hire(date, Dept, [At(Dept, Pos, date.AddDays(HrEventReconcile.WindowDays))]).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        HrEventReconcile.Hire(date, Dept, [At(Dept, Pos, date.AddDays(-HrEventReconcile.WindowDays))]).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        HrEventReconcile.Hire(date, Dept, [At(Dept, Pos, date.AddDays(HrEventReconcile.WindowDays + 1))]).ShouldBe(HrEventReconcileResult.NotFound);
        HrEventReconcile.Transfer(date, Target, Pos, [At(Target, Pos, date.AddDays(-HrEventReconcile.WindowDays))]).MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
        HrEventReconcile.Transfer(date, Target, Pos, [At(Target, Pos, date.AddDays(-HrEventReconcile.WindowDays - 1))]).ShouldBe(HrEventReconcileResult.NotFound);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://example.invalid\",\"x\")")]
    [InlineData("=1+1")]
    [InlineData("@SUM(A1:A2)")]
    [InlineData("+380000000000")]
    [InlineData("-2+3")]
    public void Xlsx_stores_formula_like_text_as_text(string text)
    {
        var item = Item(null, true) with { PersonName = text, DepartmentName = text, OrderNumber = text };
        using var book = new XLWorkbook(new MemoryStream(HrOrderPackageFiles.ToXlsx(new HrOrderPackage(HrEventSystems.OneC, Now, true, [item]))));
        var sheet = book.Worksheets.First();
        var headers = HrOrderPackageFiles.Headers(true);
        foreach (var column in new[] { "ПІБ", "Поточний підрозділ", "Номер наказу" })
        {
            var cell = sheet.Cell(2, headers.ToList().IndexOf(column) + 1);
            cell.HasFormula.ShouldBeFalse(column);
            cell.FormulaA1.ShouldBeNullOrEmpty();
            cell.DataType.ShouldBe(XLDataType.Text);
            cell.GetString().ShouldBe(text);
        }
    }

    [Fact]
    public void Xlsx_has_salary_hidden_column()
    {
        HrOrderPackageFiles.Headers(true).ShouldContain("Оклад приховано");
        HrOrderPackageFiles.Headers(false).ShouldContain("Оклад приховано");
        var headers = HrOrderPackageFiles.Headers(true).ToList();
        using var book = new XLWorkbook(new MemoryStream(HrOrderPackageFiles.ToXlsx(new HrOrderPackage(HrEventSystems.OneC, Now, true, [Item(null, true), Item(null, false)]))));
        var sheet = book.Worksheets.First();
        var column = headers.IndexOf("Оклад приховано") + 1;
        sheet.Cell(2, column).GetString().ShouldBe("так");
        sheet.Cell(3, column).GetString().ShouldBe("ні");
    }

    [Fact]
    public void Stub_ledger_dedupes_submissions_by_idempotency_key()
    {
        var ledger = new HrEventStubLedger();
        var calls = 0;
        ExchangeResult Create() => new(ExchangeStatuses.Accepted, $"STUB-{++calls}", null, null, null);
        var id = Guid.CreateVersion7();
        var key = HrEventAdapterRules.SubmitKey(id, HrEventSteps.OneC, Now, 0);
        ledger.Submit(key, Create).ExternalRef.ShouldBe("STUB-1");
        ledger.Submit(HrEventAdapterRules.SubmitKey(id, HrEventSteps.OneC, Now, 0), Create).ExternalRef.ShouldBe("STUB-1");
        ledger.Created.ShouldBe(1);
        // Повернення кроку (retry) чи нова активація — новий ключ, нова передача.
        ledger.Submit(HrEventAdapterRules.SubmitKey(id, HrEventSteps.OneC, Now, 1), Create).ExternalRef.ShouldBe("STUB-2");
        ledger.Submit(HrEventAdapterRules.SubmitKey(id, HrEventSteps.OneC, Now.AddMinutes(1), 0), Create).ExternalRef.ShouldBe("STUB-3");
        ledger.Submit(HrEventAdapterRules.SubmitKey(id, HrEventSteps.DocNet, Now, 0), Create).ExternalRef.ShouldBe("STUB-4");
        ledger.Created.ShouldBe(4);
    }

    [Fact]
    public void Adapter_rules_fail_accepted_without_ref_and_cap_waiting()
    {
        var accepted = new ExchangeResult(ExchangeStatuses.Accepted, "EXT-1", null, null, null);
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Submit, accepted, null, Now, 5).ShouldBe(HrEventAdapterVerdict.Accept);
        // Прийнято без id: опитувати нічого — кінцевий збій.
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Submit, accepted with { ExternalRef = " " }, null, Now, 5)
            .ShouldBe(HrEventAdapterVerdict.Fail(HrEventAdapterRules.NoRef, true));
        // «Ще обробляється»: чекаємо до межі, далі — кінцевий збій.
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Poll, accepted, Now.AddDays(-5), Now, 5).ShouldBe(HrEventAdapterVerdict.Wait);
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Poll, accepted, Now.AddDays(-5).AddMinutes(-1), Now, 5)
            .ShouldBe(HrEventAdapterVerdict.Fail(HrEventAdapterRules.WaitTimeout, true));
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Poll, ExchangeResult.ManualRequired, null, Now, 5).ShouldBe(HrEventAdapterVerdict.None);
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Poll, new ExchangeResult(ExchangeStatuses.Rejected, "EXT-1", null, null, null), null, Now, 5)
            .ShouldBe(HrEventAdapterVerdict.Fail("rejected", true));
        HrEventAdapterRules.Classify(HrEventExchangeOperations.Poll, new ExchangeResult(ExchangeStatuses.Failed, "EXT-1", null, null, "timeout"), null, Now, 5)
            .ShouldBe(HrEventAdapterVerdict.Fail("timeout", false));
    }
}
