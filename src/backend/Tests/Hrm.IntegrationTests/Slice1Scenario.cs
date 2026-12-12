using System.Text;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Підрозділи, користувачі й клієнти зрізу 1: рекрутери Схід/Захід, керівник Комерційного департаменту, HR Admin.</summary>
internal sealed class Slice1Scenario
{
    public required HrmFixture Fx { get; init; }
    public required OrgTree Org { get; init; }
    public required string Tag { get; init; }
    public required ApiClient Hr { get; init; }
    public required ApiClient Manager { get; init; }
    public required TestUser ManagerUser { get; init; }
    public required ApiClient RecruiterEast { get; init; }
    public required TestUser RecruiterEastUser { get; init; }
    public required ApiClient RecruiterWest { get; init; }

    public static async Task<Slice1Scenario> Create(HrmFixture fx)
    {
        // Тег має містити хоча б одну літеру: рядок з самих цифр пошук трактує як номер чи телефон.
        string tag;
        do tag = Guid.NewGuid().ToString("N")[..6]; while (tag.All(char.IsAsciiDigit));
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var managerUser = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales);
        var recruiterEastUser = await fx.CreateUser("recruiter", ScopeKind.Subtree, org.East);
        return new Slice1Scenario
        {
            Fx = fx, Org = org, Tag = tag, Hr = hr,
            Manager = fx.ClientFor(managerUser), ManagerUser = managerUser,
            RecruiterEast = fx.ClientFor(recruiterEastUser), RecruiterEastUser = recruiterEastUser,
            RecruiterWest = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, org.West))
        };
    }

    /// <summary>Заявку створює й подає керівник, погоджує HR Admin: відкривається вакансія (повертається її id).</summary>
    public async Task<Guid> OpenVacancy(int headcount = 1, object? fields = null, bool west = false)
    {
        var created = await Manager.Read<JsonNode>(await Manager.Post("/api/v1/recruiting/requisitions",
            new { staffingUnitId = west ? Org.WestUnit : Org.EastUnit, headcount, fields = fields ?? new { reason = "Розширення команди" } }));
        var requisitionId = created["id"]!.GetValue<Guid>();
        (await Manager.Post($"/api/v1/recruiting/requisitions/{requisitionId}/submit")).EnsureSuccessStatusCode();
        (await Hr.Post($"/api/v1/recruiting/requisitions/{requisitionId}/approve")).EnsureSuccessStatusCode();
        var vacancies = (await Hr.Read<JsonNode>(await Hr.Get("/api/v1/recruiting/vacancies"))).AsArray();
        return vacancies.First(v => v!["requisitionId"]!.GetValue<Guid>() == requisitionId)!["id"]!.GetValue<Guid>();
    }

    /// <summary>
    /// Унікальний у межах прогону телефон (база тестів своя на прогін): лічильник, а не випадкове число — випадкові 7 цифр за тисяч кандидатів
    /// збігалися з наявними (409 candidate_possible_duplicate). Лічильник перемішано взаємно однозначно (множник взаємно простий з 7 000 000), щоб у
    /// номері не було довгих нулів і малих чисел, які пошук знайшов би як номер кандидата чи найму. Діапазон 2 000 000–8 999 999 не перетинає
    /// фіксованих номерів тестів (050 123 45 67, 050 999 88 77).
    /// </summary>
    public static string RandomPhoneDigits() => "050" + (2_000_000 + Interlocked.Increment(ref _phone) * 2_718_281 % 7_000_000);

    private static long _phone;

    public static string UniqueEmail(string prefix = "cand") => $"{prefix}-{Guid.NewGuid():N}@example.test";

    public async Task<Guid> NewCandidate(
        ApiClient client, string fullName, string? email = null, string[]? phones = null, string source = "work.ua")
    {
        var response = await client.Post("/api/v1/recruiting/candidates", new
        {
            fullName, email = email ?? UniqueEmail(), phones = phones ?? [RandomPhoneDigits()], city = "Київ",
            sourceCode = source, consentGivenOn = "2026-12-01"
        });
        return (await client.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    public async Task<Guid> Apply(ApiClient client, Guid vacancyId, Guid candidateId, bool sendLetter = true)
    {
        var response = await client.Post($"/api/v1/recruiting/vacancies/{vacancyId}/applications", new { candidateId, sendLetter });
        return (await client.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    public Task<HttpResponseMessage> Move(ApiClient client, Guid applicationId, string stage, string? comment = null,
        bool sendLetter = true, string? rejectReason = null) =>
        client.Post($"/api/v1/recruiting/applications/{applicationId}/move", new { stage, comment, sendLetter, rejectReason });

    public async Task MoveOk(ApiClient client, Guid applicationId, string stage, bool sendLetter = true, string? rejectReason = null)
    {
        var response = await Move(client, applicationId, stage, null, sendLetter, rejectReason);
        response.IsSuccessStatusCode.ShouldBeTrue($"{stage}: {await response.Content.ReadAsStringAsync()}");
    }

    public static byte[] Pdf(string extra = "") => Encoding.ASCII.GetBytes($"%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% {extra}\n%%EOF");

    public async Task<Guid> UploadResume(ApiClient client, Guid candidateId, string extra = "")
    {
        var response = await client.PostUpload($"/api/v1/recruiting/candidates/{candidateId}/files?kind=resume", Pdf(extra), "Резюме.pdf", "application/pdf");
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await client.Read<JsonNode>(response))["fileId"]!.GetValue<Guid>();
    }
}

internal static class OutboxExtensions
{
    /// <summary>Розбирає чергу листів до кінця (пачки по 50): у спільній БД тестів там можуть лежати чужі листи.</summary>
    public static async Task<int> SendAllEmails(this HrmFixture fx)
    {
        var total = 0;
        for (var i = 0; i < 30; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            total += await scope.ServiceProvider.GetRequiredService<Hrm.Modules.Notifications.Contracts.IEmailQueueProcessor>().SendPending();
        }
        return total;
    }

    /// <summary>Доставляє всі накопичені події (по пачках), як це робить джоба outbox-dispatch.</summary>
    public static async Task Drain(this HrmFixture fx)
    {
        for (var i = 0; i < 50 && await fx.Dispatch() > 0; i++) { }
    }
}
