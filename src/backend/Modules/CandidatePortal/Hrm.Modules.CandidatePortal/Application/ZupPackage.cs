using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Hrm.Modules.CandidatePortal.Domain;

namespace Hrm.Modules.CandidatePortal.Application;

/// <summary>
/// Пакет для 1С: поля «Особового листка» з назвами, близькими до реквізитів ЗУП. Мапінг на реальну конфігурацію —
/// після доступу до 1С (відкрите питання 2 BRD). Розділ IV (SecurityOnly: склад сім'ї, періоди без роботи, згода СБ) у пакет
/// не йде ніколи: його бачить лише служба безпеки (TDD, «Зміни після рев'ю»).
/// </summary>
internal sealed class ZupPackage
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private sealed record Row(string Label, string Key, string? Value);

    private readonly List<Row> _person = [];
    private readonly List<(string Sheet, string[] Headers, List<string?[]> Rows)> _tables = [];
    private readonly JsonObject _json = new();

    public static ZupPackage From(Questionnaire q, JsonObject data, DateTimeOffset now, ConsentMetaDto? consent = null)
    {
        var p = new ZupPackage();
        var template = QuestionnaireTemplate.For(q.TemplateVersion);
        string? Text(string section, string key) => Value(template, data, section, key);

        void Person(string label, string key, string section, string field) => p._person.Add(new Row(label, key, Text(section, field)));
        Person("Прізвище", "lastName", "personal", "last_name");
        Person("Ім'я", "firstName", "personal", "first_name");
        Person("По батькові", "middleName", "personal", "middle_name");
        Person("Дата народження", "birthDate", "personal", "birth_date");
        Person("Місце народження", "birthPlace", "personal", "birth_place");
        Person("Стать", "gender", "personal", "gender");
        Person("Громадянство", "citizenship", "personal", "citizenship");
        Person("Сімейний стан", "maritalStatus", "personal", "marital_status");
        Person("ІНН (РНОКПП)", "taxId", "personal", "tax_id");
        Person("Вид документа, що посвідчує особу", "documentType", "personal", "passport_type");
        Person("Серія документа", "documentSeries", "personal", "passport_series");
        Person("Номер документа", "documentNumber", "personal", "passport_number");
        Person("Ким виданий", "documentIssuedBy", "personal", "passport_issued_by");
        Person("Дата видачі", "documentIssuedOn", "personal", "passport_issued_on");
        Person("Адреса за реєстрацією", "registrationAddress", "personal", "registration_address");
        Person("Адреса проживання", "residenceAddress", "personal", "residence_address");
        Person("Телефон (мобільний)", "phone", "personal", "phone_mobile");
        Person("Телефон (додатковий)", "phoneOther", "personal", "phone_other");
        Person("Електронна пошта", "email", "personal", "email");
        Person("Військовий облік", "militaryRegistration", "personal", "military_registration");
        Person("Іноземні мови", "foreignLanguages", "personal", "foreign_languages");
        Person("Наукові праці й винаходи", "works", "education", "works");
        Person("Державні нагороди", "awards", "personal", "awards");
        // §17 листка (шаблон v3): пільги (Protected, розшифровані лише тут) і дати ознайомлень — дата підпису анкети.
        string? Flag(string key) => (data["consent"] as JsonObject)?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? (b ? "Так" : "Ні") : null;
        string? AckDate(string key) => Flag(key) == "Так" && consent is not null
            ? TimeZoneInfo.ConvertTime(consent.SignedAt, Kyiv).ToString("yyyy-MM-dd") : null;
        p._person.Add(new Row("Є пільги", "hasBenefits", Flag("has_benefits")));
        Person("Пільги", "benefits", "consent", "benefits");
        p._person.Add(new Row("Ознайомлення з нормами захисту персональних даних (дата)", "ackPersonalDataOn", AckDate("ack_personal_data")));
        p._person.Add(new Row("Ознайомлення з правилами внутрішнього трудового розпорядку (дата)", "ackInternalRulesOn", AckDate("ack_internal_rules")));
        Person("Підприємство", "enterprise", "header", "enterprise");
        Person("Підрозділ", "department", "header", "department");
        Person("Посада", "position", "header", "vacancy");

        p._json["questionnaireId"] = q.Id;
        p._json["templateVersion"] = q.TemplateVersion;
        p._json["exportedAt"] = now;
        var person = new JsonObject();
        foreach (var row in p._person) person[row.Key] = row.Value;
        p._json["person"] = person;

        p.Table(data, template, "education", "education", "Освіта", "education",
            [("Навчальний заклад", "institution"), ("Факультет", "faculty"), ("Місто", "city"), ("Спеціальність", "specialty"),
             ("Форма навчання", "studyForm"), ("Початок навчання", "startedOn"), ("Закінчення навчання", "endedOn"), ("Документ про освіту", "diploma"),
             ("Кваліфікація", "qualification"), ("Дата видачі диплома", "diplomaDate")],
            ["institution", "faculty", "city", "specialty", "study_form", "started_on", "ended_on", "diploma", "qualification", "diploma_date"]);
        p.Table(data, template, "education", "degrees", "Наукові ступені", "degrees",
            [("Ступінь / звання", "kind"), ("Назва", "title"), ("Рік присвоєння", "year"), ("Документ", "document"), ("Дата документа", "documentDate")],
            ["kind", "title", "year", "document", "document_date"]);
        p.Table(data, template, "experience", "jobs", "Трудова діяльність", "employment",
            [("Початок роботи", "startedOn"), ("Закінчення роботи", "endedOn"), ("Роботодавець", "employer"), ("ЄДРПОУ", "edrpou"), ("Посада", "position"),
             ("Підрозділ", "department"), ("Причина звільнення", "dismissalReason"), ("Рекомендації (ПІБ)", "referenceName"), ("Рекомендації (телефон)", "referencePhone"),
             ("Вид діяльності роботодавця", "employerActivity")],
            ["started_on", "ended_on", "employer", "edrpou", "position", "department", "dismissal_reason", "reference_name", "reference_phone", "employer_activity"]);
        return p;
    }

    private void Table(JsonObject data, QuestionnaireTemplate template, string sectionId, string listKey, string sheet, string jsonKey,
        (string Header, string Key)[] columns, string[] fields)
    {
        var rows = new List<string?[]>();
        var array = new JsonArray();
        var list = (data[sectionId] as JsonObject)?[listKey] as JsonArray ?? [];
        // Схема пакета однакова для всіх версій шаблону: полів, яких немає у версії анкети (v1), — порожні колонки.
        var field = template.Section(sectionId)!.Fields.FirstOrDefault(f => f.Key == listKey);
        foreach (var item in list.OfType<JsonObject>())
        {
            var obj = new JsonObject();
            var cells = new string?[fields.Length];
            for (var i = 0; i < fields.Length; i++)
            {
                obj[columns[i].Key] = item[fields[i]]?.DeepClone();
                cells[i] = Label(field?.Items?.FirstOrDefault(f => f.Key == fields[i]), item[fields[i]]);
            }
            array.Add(obj);
            rows.Add(cells);
        }
        _json[jsonKey] = array;
        _tables.Add((sheet, columns.Select(c => c.Header).ToArray(), rows));
    }

    private static string? Value(QuestionnaireTemplate template, JsonObject data, string sectionId, string key)
    {
        var field = template.Section(sectionId)!.Fields.FirstOrDefault(f => f.Key == key);
        return Label(field, (data[sectionId] as JsonObject)?[key]);
    }

    /// <summary>Для списків значень — підпис варіанта (в xlsx), для решти — як є.</summary>
    private static string? Label(TemplateField? field, JsonNode? node)
    {
        var text = node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (text is null) return null;
        return field?.Options?.FirstOrDefault(o => o.Value == text)?.Label ?? text;
    }

    public byte[] ToJson()
    {
        // У JSON — коди значень списків (не підписи): беремо вихідні дані, а не підписи xlsx.
        return JsonSerializer.SerializeToUtf8Bytes(_json, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public byte[] ToXlsx()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Фізична особа");
        sheet.Cell(1, 1).Value = "Реквізит";
        sheet.Cell(1, 2).Value = "Значення";
        var r = 2;
        foreach (var row in _person)
        {
            sheet.Cell(r, 1).Value = row.Label;
            sheet.Cell(r, 2).SetValue(row.Value ?? "");
            r++;
        }
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Columns().AdjustToContents();

        foreach (var (name, headers, rows) in _tables)
        {
            var ws = workbook.AddWorksheet(name);
            for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
            ws.Row(1).Style.Font.Bold = true;
            for (var i = 0; i < rows.Count; i++)
                for (var c = 0; c < headers.Length; c++)
                    ws.Cell(i + 2, c + 1).SetValue(rows[i][c] ?? "");
            ws.Columns().AdjustToContents();
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
