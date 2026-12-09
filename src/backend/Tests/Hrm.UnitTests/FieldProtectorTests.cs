using System.Security.Cryptography;
using Hrm.Platform.Security;
using Shouldly;

namespace Hrm.UnitTests;

public class FieldProtectorTests
{
    private static string Key(byte seed) => Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(seed + i)).ToArray());

    private static FieldProtector Protector(byte fieldSeed = 1, int version = 1, Dictionary<string, string>? retired = null, byte blindSeed = 100) =>
        new(new FieldProtectionOptions
        {
            FieldKey = Key(fieldSeed),
            FieldKeyVersion = version,
            RetiredFieldKeys = retired ?? [],
            BlindIndexKey = Key(blindSeed)
        });

    [Theory]
    [InlineData("AA123456")]
    [InlineData("3000000000")]
    [InlineData("вул. Хрещатик, 1, кв. 5, м. Київ — адреса з юнікодом ✓")]
    public void Round_trip_returns_the_original_and_hides_the_plaintext(string plaintext)
    {
        var protector = Protector();

        var cipher = protector.Protect(plaintext);

        cipher.ShouldStartWith("v1:");
        cipher.ShouldNotContain(plaintext);
        protector.Unprotect(cipher).ShouldBe(plaintext);
    }

    [Fact]
    public void Same_plaintext_gives_different_ciphertext_each_time()
    {
        var protector = Protector();

        protector.Protect("same").ShouldNotBe(protector.Protect("same"));
    }

    [Fact]
    public void Empty_value_stays_empty()
    {
        var protector = Protector();

        protector.Protect("").ShouldBe("");
        protector.Unprotect("").ShouldBe("");
    }

    [Fact]
    public void Tampered_or_foreign_ciphertext_is_rejected()
    {
        var protector = Protector();
        var cipher = protector.Protect("secret");
        var bytes = Convert.FromBase64String(cipher[3..]);
        bytes[^1] ^= 1;

        Should.Throw<CryptographicException>(() => protector.Unprotect("v1:" + Convert.ToBase64String(bytes)));
        Should.Throw<CryptographicException>(() => Protector(fieldSeed: 50).Unprotect(cipher));
        Should.Throw<CryptographicException>(() => protector.Unprotect("not-a-cipher"));
    }

    [Fact]
    public void Version_prefix_is_authenticated()
    {
        var old = Protector(fieldSeed: 1, version: 1);
        var cipher = old.Protect("secret");
        // Ключ версії 2 розшифрує лише те, що зашифроване ним: підміна префікса v1 → v2 не проходить перевірку тега.
        var retired = new Dictionary<string, string> { ["1"] = Key(1), ["2"] = Key(1) };
        var tricked = Protector(fieldSeed: 9, version: 3, retired: retired);

        Should.Throw<CryptographicException>(() => tricked.Unprotect("v2:" + cipher[3..]));
    }

    [Fact]
    public void Key_rotation_keeps_old_values_readable_and_flags_them()
    {
        var before = Protector(fieldSeed: 1, version: 1);
        var oldCipher = before.Protect("РНОКПП 3000000000");

        var after = Protector(fieldSeed: 2, version: 2, retired: new() { ["1"] = Key(1) });
        var newCipher = after.Protect("РНОКПП 3000000000");

        after.CurrentVersion.ShouldBe(2);
        newCipher.ShouldStartWith("v2:");
        after.Unprotect(oldCipher).ShouldBe("РНОКПП 3000000000");
        after.Unprotect(newCipher).ShouldBe("РНОКПП 3000000000");
        after.NeedsRotation(oldCipher).ShouldBeTrue();
        after.NeedsRotation(newCipher).ShouldBeFalse();
        // Без старого ключа старі значення не читаються: ротація без RetiredFieldKeys втратила б дані.
        Should.Throw<CryptographicException>(() => Protector(fieldSeed: 2, version: 2).Unprotect(oldCipher));
    }

    [Fact]
    public void Blind_index_is_deterministic_keyed_and_not_reversible_text()
    {
        var protector = Protector();

        var first = protector.BlindIndex("3000000000");

        first.ShouldBe(protector.BlindIndex("3000000000"));
        first.Length.ShouldBe(64);
        first.ShouldNotContain("3000000000");
        first.ShouldNotBe(protector.BlindIndex("3000000001"));
        // Інший ключ — інший хеш; ротація ключа шифрування blind index не змінює.
        first.ShouldNotBe(Protector(blindSeed: 7).BlindIndex("3000000000"));
        first.ShouldBe(Protector(fieldSeed: 77, version: 5).BlindIndex("3000000000"));
    }

    [Fact]
    public void IsProtected_recognizes_only_protector_output()
    {
        var protector = Protector();

        protector.IsProtected(protector.Protect("x")).ShouldBeTrue();
        protector.IsProtected("3000000000").ShouldBeFalse();
        protector.IsProtected("v:abc").ShouldBeFalse();
        protector.IsProtected("v1:%%%").ShouldBeFalse();
    }

    [Fact]
    public void Missing_or_malformed_keys_fail_fast()
    {
        Should.Throw<InvalidOperationException>(() => new FieldProtector(new FieldProtectionOptions { BlindIndexKey = Key(1) }));
        Should.Throw<InvalidOperationException>(() => new FieldProtector(new FieldProtectionOptions { FieldKey = Key(1) }));
        Should.Throw<InvalidOperationException>(() => new FieldProtector(new FieldProtectionOptions { FieldKey = "not base64!", BlindIndexKey = Key(1) }));
        Should.Throw<InvalidOperationException>(() =>
            new FieldProtector(new FieldProtectionOptions { FieldKey = Convert.ToBase64String(new byte[16]), BlindIndexKey = Key(1) }));
        Should.Throw<InvalidOperationException>(() =>
            new FieldProtector(new FieldProtectionOptions { FieldKey = Key(1), BlindIndexKey = Convert.ToBase64String(new byte[8]) }));
    }
}
