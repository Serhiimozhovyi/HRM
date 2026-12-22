using System.Text.Json.Serialization;

namespace Hrm.Modules.CandidatePortal.Domain;

public enum FieldType { Text, TextArea, Date, Email, Phone, Select, Checkbox, List }

public sealed record TemplateOption(string Value, string Label);

/// <summary>Поле стає обов'язковим, коли поле <see cref="Field"/> (того самого розділу, або розділу <see cref="Section"/>) дорівнює <see cref="Value"/>.</summary>
public sealed record RequiredWhen(string Field, string Value, string? Section = null);

/// <summary>
/// Поле шаблону. <see cref="Protected"/> — значення шифрується в БД (AES-GCM) і ніколи не потрапляє в журнали й аудит.
/// <see cref="SecurityOnly"/> — поле розділу загального доступу, значення якого бачить лише служба безпеки
/// (portal.questionnaire.security): кадровик його не отримує й не перезаписує, у пакет для 1С воно не йде (рішення Сергія, 2026-12-14, Q-285).
/// <see cref="ConflictsWith"/> — для прапорця: увімкнений прапорець несумісний із заповненим списком-сусідом (напр. «перерв не було» і періоди).
/// <see cref="PersonalSheet"/> — поле входить до «Особового листка» для кадровика (проєкція без копіювання даних, TDD questionnaire-fields-v2, PR 2);
/// для списку — список включається, а з його записів — лише вкладені поля з цією ознакою. Поля SecurityOnly і розділ IV до листка не входять ніколи.
/// <see cref="RequiresFlag"/> — поле заповнюють лише разом з увімкненим прапорцем-сусідом (опис пільг без позначки «є пільги» не приймається
/// при надсиланні): зайві чутливі дані не потрапляють до кадровика. Перевіряє лише сервер, у контракт API не входить.
/// Для <see cref="FieldType.List"/> вкладені поля — в <see cref="Items"/>, кількість записів — <see cref="MinItems"/>…<see cref="MaxItems"/>.
/// </summary>
public sealed record TemplateField(
    string Key,
    string Label,
    FieldType Type,
    bool Required = false,
    string? Format = null,
    int MaxLength = 0,
    bool Protected = false,
    IReadOnlyList<TemplateOption>? Options = null,
    RequiredWhen? RequiredWhen = null,
    IReadOnlyList<TemplateField>? Items = null,
    int MinItems = 0,
    int MaxItems = 0,
    string? Hint = null,
    bool SecurityOnly = false,
    string? ConflictsWith = null,
    bool PersonalSheet = false,
    [property: JsonIgnore] string? RequiresFlag = null);

/// <summary>Вид документа розділу «Документи» (БВ-11): <see cref="Required"/> або умовна обов'язковість.</summary>
public sealed record DocumentKind(string Code, string Label, bool Required = false, RequiredWhen? RequiredWhen = null);

/// <summary>Розділ анкети. <see cref="SecurityOnly"/> — розділ СБ (IV): його зміст бачить лише дозвіл portal.questionnaire.security; у пакет для 1С не йде.</summary>
public sealed record TemplateSection(
    string Id, string Title, IReadOnlyList<TemplateField> Fields, bool SecurityOnly = false, string? Description = null,
    IReadOnlyList<DocumentKind>? Documents = null);

public sealed record QuestionnaireTemplate(int Version, IReadOnlyList<TemplateSection> Sections)
{
    /// <summary>Версія для нових анкет. Анкета зберігає свою версію; валідація й відображення — за <see cref="For"/>.</summary>
    public const int CurrentVersion = 3;

    public TemplateSection? Section(string id) => Sections.FirstOrDefault(s => s.Id == id);

    /// <summary>Шаблон версії 1: Шапка (БВ-2), I–V (БВ-3…БВ-7), Документи (БВ-11). Покриває поля «Особового листка» (БВ-8).</summary>
    public static QuestionnaireTemplate V1 { get; } = Build(1);

    /// <summary>
    /// Шаблон версії 2 (TDD questionnaire-fields-v2, PR 1): спеціалізація роботодавця й посада рекомендодавця, кваліфікація й дата
    /// диплома, наукові ступені/звання й праці; у розділі IV — посада й телефон родича, вид перерви, «перерв не було».
    /// Нові поля необов'язкові до Q-305.
    /// </summary>
    public static QuestionnaireTemplate V2 { get; } = Build(2);

    /// <summary>
    /// Шаблон версії 3 (TDD questionnaire-fields-v2, PR 2): у розділі V — «є пільги» й пільги (Protected, Q-308), два обов'язкові
    /// ознайомлення (§17, Q-305) і текст повідомлення про наслідки; версії текстів пишуться в <c>consent_meta</c> під час підпису
    /// (<see cref="ConsentTexts"/>). Окрема версія — щоб уже розпочаті анкети v2 не отримали нових обов'язкових полів.
    /// </summary>
    public static QuestionnaireTemplate V3 { get; } = Build(3);

    public static QuestionnaireTemplate Current => For(CurrentVersion);

    /// <summary>Шаблон за версією анкети; невідома версія — помилка даних, а не тихий перехід на іншу.</summary>
    public static QuestionnaireTemplate For(int version) => version switch
    {
        1 => V1,
        2 => V2,
        3 => V3,
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Невідома версія шаблону анкети.")
    };

    public static IReadOnlyList<TemplateField> Walk(IEnumerable<TemplateField> fields) =>
        fields.SelectMany(f => new[] { f }.Concat(f.Items is null ? [] : Walk(f.Items))).ToList();

    private static QuestionnaireTemplate Build(int version)
    {
        var v2 = version >= 2;
        var v3 = version >= 3;
        TemplateField[] V2Only(params TemplateField[] fields) => v2 ? fields : [];
        TemplateField[] V3Only(params TemplateField[] fields) => v3 ? fields : [];
        TemplateOption[] YesNo = [new("no", "Ні"), new("yes", "Так")];
        var header = new TemplateSection("header", "Шапка", [
            new("enterprise", "Підприємство", FieldType.Text, MaxLength: 300, PersonalSheet: true),
            new("department", "Підрозділ", FieldType.Text, MaxLength: 300, PersonalSheet: true),
            new("manager_name", "ПІБ керівника", FieldType.Text, MaxLength: 300),
            new("manager_position", "Посада керівника", FieldType.Text, MaxLength: 300),
            new("vacancy", "Вакантна посада", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true)
        ], Description: "Підрозділ і посада заповнені з вакансії; перевірте їх. Фото додайте в розділі «Документи».");

        var personal = new TemplateSection("personal", "I. Персональні дані", [
            new("last_name", "Прізвище", FieldType.Text, Required: true, MaxLength: 100, PersonalSheet: true),
            new("first_name", "Ім'я", FieldType.Text, Required: true, MaxLength: 100, PersonalSheet: true),
            new("middle_name", "По батькові", FieldType.Text, MaxLength: 100, PersonalSheet: true),
            new("birth_date", "Дата народження", FieldType.Date, Required: true, Format: "birth_date", Protected: true, PersonalSheet: true),
            new("birth_place", "Місце народження", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
            new("gender", "Стать", FieldType.Select, Required: true, Options: [new("male", "Чоловіча"), new("female", "Жіноча")], PersonalSheet: true),
            new("marital_status", "Сімейний стан", FieldType.Select, Required: true, Options: [
                new("single", "Неодружений / незаміжня"), new("married", "Одружений / заміжня"), new("divorced", "Розлучений / розлучена"),
                new("widowed", "Удівець / удова"), new("other", "Інше")], PersonalSheet: true),
            new("citizenship", "Громадянство", FieldType.Text, Required: true, MaxLength: 100, PersonalSheet: true),
            new("registration_address", "Адреса реєстрації", FieldType.TextArea, Required: true, MaxLength: 500, Protected: true, PersonalSheet: true),
            new("residence_address", "Адреса проживання", FieldType.TextArea, Required: true, MaxLength: 500, Protected: true, PersonalSheet: true),
            new("criminal_record", "Чи були судимості", FieldType.Select, Required: true, Options: YesNo),
            new("criminal_details", "Відомості про судимість", FieldType.TextArea, MaxLength: 1000, RequiredWhen: new("criminal_record", "yes"),
                Protected: true, SecurityOnly: true),
            new("phone_mobile", "Мобільний телефон", FieldType.Phone, Required: true, PersonalSheet: true),
            new("phone_other", "Додатковий телефон", FieldType.Phone, PersonalSheet: true),
            new("email", "Електронна пошта", FieldType.Email, Required: true, PersonalSheet: true),
            new("passport_type", "Документ, що посвідчує особу", FieldType.Select, Required: true, Options: [
                new("id_card", "ID-картка"), new("paper", "Паспорт-книжечка")], PersonalSheet: true),
            new("passport_series", "Серія паспорта", FieldType.Text, Format: "passport_series", Protected: true,
                RequiredWhen: new("passport_type", "paper"), Hint: "Дві літери, лише для паспорта-книжечки", PersonalSheet: true),
            new("passport_number", "Номер паспорта / ID-картки", FieldType.Text, Required: true, Format: "passport_number", Protected: true,
                Hint: "6 цифр для книжечки, 9 цифр для ID-картки", PersonalSheet: true),
            new("passport_issued_by", "Ким виданий", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
            new("passport_issued_on", "Дата видачі", FieldType.Date, Required: true, Format: "past_date", PersonalSheet: true),
            new("tax_id", "РНОКПП (ІПН)", FieldType.Text, Required: true, Format: "tax_id", Protected: true, Hint: "10 цифр", PersonalSheet: true),
            new("military_registration", "Військовий облік (категорія, звання, придатність)", FieldType.Text, MaxLength: 300, PersonalSheet: true),
            new("foreign_languages", "Знання іноземних мов", FieldType.Text, MaxLength: 300, PersonalSheet: true),
            new("awards", "Державні нагороди, почесні звання", FieldType.Text, MaxLength: 500, PersonalSheet: true)
        ]);

        var education = new TemplateSection("education", "II. Освіта", [
            new("education", "Навчальні заклади", FieldType.List, Required: true, MinItems: 1, MaxItems: 10, PersonalSheet: true, Items: [
                new("institution", "Навчальний заклад", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
                new("faculty", "Факультет", FieldType.Text, MaxLength: 300, PersonalSheet: true),
                new("city", "Місто", FieldType.Text, Required: true, MaxLength: 100, PersonalSheet: true),
                new("specialty", "Спеціальність", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
                new("study_form", "Форма навчання", FieldType.Select, Required: true, Options: [
                    new("full_time", "Денна"), new("part_time", "Заочна"), new("evening", "Вечірня"), new("distance", "Дистанційна")], PersonalSheet: true),
                new("started_on", "Початок навчання", FieldType.Date, Required: true, Format: "past_date", PersonalSheet: true),
                new("ended_on", "Закінчення навчання", FieldType.Date, Format: "date_any", PersonalSheet: true),
                new("diploma", "Документ про освіту (серія, номер)", FieldType.Text, MaxLength: 100, PersonalSheet: true),
                ..V2Only(
                    new("qualification", "Кваліфікація за дипломом", FieldType.Text, MaxLength: 300, PersonalSheet: true),
                    new("diploma_date", "Дата видачі диплома", FieldType.Date, Format: "past_date", PersonalSheet: true))
            ]),
            ..V2Only(
                new("degrees", "Науковий ступінь, вчене звання", FieldType.List, MaxItems: 5, PersonalSheet: true, Items: [
                    new("kind", "Ступінь чи звання", FieldType.Select, Required: true, Options: [
                        new("degree", "Науковий ступінь"), new("title", "Вчене звання")], PersonalSheet: true),
                    new("title", "Назва (напр. кандидат наук, доцент)", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
                    new("year", "Рік присвоєння", FieldType.Text, Format: "year", Hint: "Чотири цифри", PersonalSheet: true),
                    new("document", "Документ (серія, номер)", FieldType.Text, MaxLength: 100, PersonalSheet: true),
                    new("document_date", "Дата видачі документа", FieldType.Date, Format: "past_date", PersonalSheet: true)
                ]),
                new("works", "Наукові праці й винаходи", FieldType.TextArea, MaxLength: 2000, PersonalSheet: true))
        ]);

        var experience = new TemplateSection("experience", "III. Досвід роботи", [
            new("jobs", "Місця роботи (від останнього)", FieldType.List, MaxItems: 20, PersonalSheet: true, Items: [
                new("started_on", "Початок роботи", FieldType.Date, Required: true, Format: "past_date", PersonalSheet: true),
                new("ended_on", "Закінчення роботи (порожньо — працюєте зараз)", FieldType.Date, Format: "date_any", PersonalSheet: true),
                new("employer", "Юридична назва роботодавця", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
                new("edrpou", "ЄДРПОУ", FieldType.Text, Format: "edrpou", PersonalSheet: true),
                new("position", "Посада", FieldType.Text, Required: true, MaxLength: 300, PersonalSheet: true),
                new("department", "Підрозділ", FieldType.Text, MaxLength: 300, PersonalSheet: true),
                new("dismissal_reason", "Причина звільнення", FieldType.Text, MaxLength: 300, PersonalSheet: true),
                new("reference_name", "Контакт для рекомендацій (ПІБ)", FieldType.Text, MaxLength: 300),
                new("reference_phone", "Телефон для рекомендацій", FieldType.Phone),
                ..V2Only(
                    new("employer_activity", "Спеціалізація (вид діяльності) роботодавця", FieldType.Text, MaxLength: 300, PersonalSheet: true),
                    new("reference_position", "Посада особи для рекомендацій", FieldType.Text, MaxLength: 300))
            ])
        ]);

        var family = new TemplateSection("family", "IV. Родина й перевірка", [
            new("family", "Члени родини", FieldType.List, MaxItems: 20, Items: [
                new("relation", "Ступінь спорідненості", FieldType.Select, Required: true, Options: [
                    new("spouse", "Чоловік / дружина"), new("child", "Син / дочка"), new("father", "Батько"), new("mother", "Мати"),
                    new("sibling", "Брат / сестра"), new("other", "Інше")]),
                new("full_name", "ПІБ", FieldType.Text, Required: true, MaxLength: 300),
                new("birth_date", "Дата народження", FieldType.Date, Format: "past_date", Protected: true),
                new("tax_id", "РНОКПП (ІПН)", FieldType.Text, Format: "tax_id", Protected: true),
                new("workplace", "Місце роботи / навчання", FieldType.Text, MaxLength: 300),
                new("residence", "Місце проживання", FieldType.TextArea, MaxLength: 500, Protected: true),
                ..V2Only(
                    new("position", "Посада", FieldType.Text, MaxLength: 300),
                    new("phone", "Телефон", FieldType.Phone, Protected: true))
            ]),
            new("gaps", v2 ? "Перерви в роботі чи навчанні понад місяць" : "Періоди без роботи понад місяць", FieldType.List, MaxItems: 20, Items: [
                ..V2Only(new TemplateField("kind", "Робота чи навчання", FieldType.Select, Options: [new("work", "Робота"), new("study", "Навчання")])),
                new("from", "З", FieldType.Date, Required: true, Format: "past_date"),
                new("to", "По", FieldType.Date, Required: true, Format: "past_date"),
                new("reason", "Причина", FieldType.Text, Required: true, MaxLength: 500)
            ]),
            ..V2Only(new TemplateField("no_gaps", "Перерв понад місяць не було", FieldType.Checkbox, ConflictsWith: "gaps")),
            new("verification_consent", "Погоджуюсь на перевірку наданих даних службою безпеки", FieldType.Checkbox, Required: true)
        ], SecurityOnly: true, Description: "Цей розділ бачить лише служба безпеки.");

        var consent = new TemplateSection("consent", "V. Згода", [
            new("personal_data_consent", "Даю згоду на обробку моїх персональних даних для цілей відбору та прийняття на роботу", FieldType.Checkbox, Required: true),
            new("accuracy_confirmed", "Підтверджую достовірність наданих відомостей", FieldType.Checkbox, Required: true),
            ..V3Only(
                new("has_benefits", "Маю пільги, передбачені законодавством", FieldType.Checkbox, PersonalSheet: true),
                // Q-308: пільги можуть містити відомості про здоров'я чи інвалідність — лише зашифровано (Protected).
                new("benefits", "Пільги (вид, підстава, документ)", FieldType.TextArea, MaxLength: 1000, Protected: true, PersonalSheet: true,
                    RequiresFlag: "has_benefits"),
                new("ack_personal_data", ConsentTexts.AckPersonalData, FieldType.Checkbox, Required: true, PersonalSheet: true),
                new("ack_internal_rules", ConsentTexts.AckInternalRules, FieldType.Checkbox, Required: true, PersonalSheet: true)),
            new("signature_name", "Підпис (введіть ПІБ)", FieldType.Text, Required: true, MaxLength: 300)
        ], Description: v3 ? ConsentTexts.ConsequencesNotice : null);

        var documents = new TemplateSection("documents", "Документи", [], Description: "Скани або фото документів: PDF, JPG або PNG.", Documents: [
            new("passport", "Паспорт-книжечка", RequiredWhen: new("passport_type", "paper", "personal")),
            new("id_card", "ID-картка (обидва боки)", RequiredWhen: new("passport_type", "id_card", "personal")),
            new("tax_id", "Довідка про РНОКПП (ІПН)", Required: true),
            new("photo", "Фото"),
            new("other", "Інші документи")
        ]);

        return new QuestionnaireTemplate(version, [header, personal, education, experience, family, consent, documents]);
    }
}

/// <summary>
/// Тексти розділу V, версії яких фіксуються разом із підписом (<c>consent_meta</c>, БВ-Q-7, БВ-Q-9). Змінили текст — змінюємо
/// і його версію (дата набрання чинності). Тексти тимчасові до відповіді юриста (Q-02) — припущення, підтвердити.
/// </summary>
public static class ConsentTexts
{
    public const string AckPersonalData = "Ознайомлений(-а) з нормами законодавства про захист персональних даних і своїми правами суб'єкта персональних даних";
    public const string AckPersonalDataVersion = "2026-12-14";

    public const string AckInternalRules = "Ознайомлений(-а) з правилами внутрішнього трудового розпорядку";
    public const string AckInternalRulesVersion = "2026-12-14";

    public const string ConsequencesNotice =
        "Повідомляємо: ненадання обов'язкових відомостей унеможливлює розгляд кандидатури й оформлення на роботу, а подання " +
        "недостовірних відомостей може бути підставою для відмови в прийнятті на роботу чи для звільнення відповідно до законодавства.";
    public const string NoticeVersion = "2026-12-14";
}
