using Hrm.Modules.Recruiting.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class CandidateNormalizerTests
{
    [Theory]
    [InlineData("Олександр Щербина", "oleksandr shcherbyna")]
    [InlineData("Щербина Олександр", "shcherbyna oleksandr")]
    [InlineData("Oleksandr Shcherbyna", "oleksandr shcherbyna")]
    [InlineData("  ОЛЕКСАНДР   ЩЕРБИНА ", "oleksandr shcherbyna")]
    [InlineData("Юрій Яремчук", "yurii yaremchuk")]
    [InlineData("Ярослав Єрмоленко", "yaroslav yermolenko")]
    [InlineData("Андрій Йосипенко", "andrii yosypenko")]
    [InlineData("Олексій Ющенко", "oleksii yushchenko")]
    [InlineData("Тетяна Гуляєва", "tetiana huliaieva")]
    [InlineData("Софія Їжакевич", "sofiia yizhakevych")]
    [InlineData("Мирослав Згуровський", "myroslav zghurovskyi")]
    [InlineData("Дмитро Ґудзь", "dmytro gudz")]
    [InlineData("Мар'яна Кузьменко", "mariana kuzmenko")]
    [InlineData("Мар’яна Кузьменко", "mariana kuzmenko")]
    [InlineData("Іваненко-Петренко Ірина", "ivanenko-petrenko iryna")]
    [InlineData("Сергей Рыжов", "serhei ryzhov")]
    [InlineData("Эдуард Фёдоров", "eduard fiodorov")]
    [InlineData("Объедов Иван", "obedov yvan")]
    public void Name_is_transliterated_by_kmu_2010(string input, string expected) =>
        CandidateNormalizer.Name(input).ShouldBe(expected);

    [Fact]
    public void Ukrainian_and_english_spelling_give_the_same_keys_in_both_orders()
    {
        var ua = CandidateNormalizer.NameKeys("Олександр Щербина");
        var en = CandidateNormalizer.NameKeys("Oleksandr Shcherbyna");

        ua.ShouldBe(["oleksandr shcherbyna", "shcherbyna oleksandr"], ignoreOrder: true);
        en.ShouldBe(ua, ignoreOrder: true);
    }

    [Fact]
    public void Surname_name_patronymic_gives_both_orders_of_the_first_two_words_and_the_full_form()
    {
        var keys = CandidateNormalizer.NameKeys("Щербина Олександр Іванович");

        keys.ShouldContain("shcherbyna oleksandr");
        keys.ShouldContain("oleksandr shcherbyna");
        keys.ShouldContain("shcherbyna oleksandr ivanovych");
        CandidateNormalizer.NameKeys("Щербина").ShouldBe(["shcherbyna"]);
        CandidateNormalizer.NameKeys("  ").ShouldBeEmpty();
        CandidateNormalizer.NameKeys(null).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("+380501234567", "380501234567")]
    [InlineData("+38 (050) 123-45-67", "380501234567")]
    [InlineData("050 123 45 67", "380501234567")]
    [InlineData("0501234567", "380501234567")]
    [InlineData("380501234567", "380501234567")]
    [InlineData("80501234567", "380501234567")]
    [InlineData("501234567", "380501234567")]
    [InlineData("(050)123-4567", "380501234567")]
    [InlineData("+38-050-123-45-67", "380501234567")]
    [InlineData("tel: 050.123.45.67", "380501234567")]
    [InlineData("+48 601 234 567", "48601234567")]
    public void Phone_is_normalized_to_380XXXXXXXXX(string input, string expected) =>
        CandidateNormalizer.Phone(input).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("не телефон")]
    [InlineData("0501234567890123456")]
    public void Invalid_phone_is_rejected(string? input) => CandidateNormalizer.Phone(input).ShouldBeNull();

    [Theory]
    [InlineData("Ivan.Petrenko@Example.COM", "ivan.petrenko@example.com")]
    [InlineData("  a@b.ua ", "a@b.ua")]
    public void Email_is_trimmed_and_lowercased(string input, string expected) =>
        CandidateNormalizer.Email(input).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no-at-sign")]
    [InlineData("a@b")]
    [InlineData("Ім'я <a@b.ua>")]
    public void Invalid_email_is_rejected(string? input) => CandidateNormalizer.Email(input).ShouldBeNull();

    [Fact]
    public void Identities_contain_name_keys_email_and_distinct_phones()
    {
        var id = Guid.NewGuid();

        var identities = CandidateIdentity.For(id, "Олександр Щербина", "A@B.UA", ["050 123 45 67", "+380501234567", "bad"]).ToList();

        identities.Select(i => (i.Kind, i.Value)).ShouldBe(
        [
            ("name", "oleksandr shcherbyna"), ("name", "shcherbyna oleksandr"), ("email", "a@b.ua"), ("phone", "380501234567")
        ], ignoreOrder: true);
        identities.ShouldAllBe(i => i.CandidateId == id);
    }

    [Fact]
    public void Candidate_full_name_loses_control_characters_and_newlines()
    {
        var candidate = Candidate.Create("  Іван\r\nПетренко\tІванович\0 ", null, ["380501234567"], null, Guid.NewGuid(), new DateOnly(2026, 12, 1));

        candidate.FullName.ShouldBe("Іван Петренко Іванович");
    }
}
