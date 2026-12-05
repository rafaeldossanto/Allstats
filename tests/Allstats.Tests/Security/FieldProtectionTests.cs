using System.Security.Cryptography;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Tests.Support;

namespace Allstats.Tests.Security;

public class AesGcmFieldProtectorTests
{
    private const string Context = "finance_transactions.description";

    private static AesGcmFieldProtector NewProtector() => new(RandomNumberGenerator.GetBytes(AesGcmFieldProtector.KeySize));

    [Theory]
    [InlineData("MERCADO EXEMPLO")]
    [InlineData("")]
    [InlineData("Pão de açúcar — 日本語 😀")]
    public void Round_trips(string text)
    {
        AesGcmFieldProtector protector = NewProtector();

        string protectedText = protector.Protect(text, Context);

        Assert.StartsWith("v1:", protectedText);
        Assert.Equal(text, protector.Unprotect(protectedText, Context));
    }

    [Fact]
    public void The_same_text_encrypts_differently_each_time()
    {
        AesGcmFieldProtector protector = NewProtector();

        Assert.NotEqual(protector.Protect("same", Context), protector.Protect("same", Context));
    }

    [Fact]
    public void The_ciphertext_does_not_contain_the_text()
    {
        string protectedText = NewProtector().Protect("MERCADO EXEMPLO", Context);

        Assert.DoesNotContain("MERCADO", protectedText);
        Assert.DoesNotContain("MERCADO", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[3..])));
    }

    [Fact]
    public void The_layout_is_nonce_data_tag()
    {
        string protectedText = NewProtector().Protect("abc", Context);

        Assert.Equal(12 + 3 + 16, Convert.FromBase64String(protectedText[3..]).Length);
    }

    [Fact]
    public void A_different_key_fails()
    {
        string protectedText = NewProtector().Protect("secret", Context);

        Assert.Throws<FieldProtectionException>(() => NewProtector().Unprotect(protectedText, Context));
    }

    [Fact]
    public void A_different_context_fails()
    {
        AesGcmFieldProtector protector = NewProtector();
        string protectedText = protector.Protect("secret", Context);

        Assert.Throws<FieldProtectionException>(() => protector.Unprotect(protectedText, "finance_transactions.merchant"));
    }

    [Fact]
    public void A_tampered_value_fails()
    {
        AesGcmFieldProtector protector = NewProtector();
        byte[] bytes = Convert.FromBase64String(protector.Protect("secret", Context)[3..]);
        bytes[13] ^= 0x01;

        Assert.Throws<FieldProtectionException>(() => protector.Unprotect("v1:" + Convert.ToBase64String(bytes), Context));
    }

    [Theory]
    [InlineData("plain text")]
    [InlineData("v2:AAAA")]
    [InlineData("v1:not base64!")]
    [InlineData("v1:AAAA")]
    public void A_malformed_value_fails_without_echoing_it(string value)
    {
        FieldProtectionException error = Assert.Throws<FieldProtectionException>(() => NewProtector().Unprotect(value, Context));

        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public void Only_a_32_byte_key_is_accepted()
    {
        Assert.Throws<ArgumentException>(() => new AesGcmFieldProtector(new byte[16]));
    }
}

public class DataKeyManagerTests
{
    private static (DataKeyManager Manager, SecretStore Secrets, FakeMarkStore Marks) Create(string? existingKey = null, string? mark = null)
    {
        var secrets = new SecretStore(new InMemorySecretVault(), new FakeEnvironment());
        if (existingKey is not null)
        {
            secrets.Set(SecretKey.DataKey, existingKey);
        }

        var marks = new FakeMarkStore { Fingerprint = mark };
        return (new DataKeyManager(secrets, marks), secrets, marks);
    }

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static string FingerprintOf(string key) => DataKeyManager.Fingerprint(Convert.FromBase64String(key));

    [Fact]
    public async Task Cannot_encrypt_before_initialization()
    {
        (DataKeyManager manager, _, _) = Create();

        Assert.Throws<InvalidOperationException>(() => manager.Protect("x", "ctx"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_reader_loads_the_matching_key_without_writing()
    {
        string key = NewKey();
        (DataKeyManager manager, SecretStore secrets, FakeMarkStore marks) = Create(key, FingerprintOf(key));

        await manager.InitializeReadOnlyAsync(TestContext.Current.CancellationToken);

        Assert.Equal("data", manager.Unprotect(manager.Protect("data", "ctx"), "ctx"));
        Assert.Equal(FingerprintOf(key), marks.Fingerprint);
        Assert.Equal(key, secrets.Get(SecretKey.DataKey)!.Reveal());
    }

    [Fact]
    public async Task A_reader_never_creates_a_key_or_a_mark()
    {
        (DataKeyManager manager, SecretStore secrets, FakeMarkStore marks) = Create();

        await Assert.ThrowsAsync<DataKeyException>(() => manager.InitializeReadOnlyAsync(TestContext.Current.CancellationToken));

        Assert.Null(secrets.Get(SecretKey.DataKey));
        Assert.Null(marks.Fingerprint);
    }

    [Fact]
    public async Task A_reader_refuses_a_missing_or_different_key()
    {
        (DataKeyManager missing, _, _) = Create(null, FingerprintOf(NewKey()));
        (DataKeyManager different, _, _) = Create(NewKey(), FingerprintOf(NewKey()));

        await Assert.ThrowsAsync<DataKeyException>(() => missing.InitializeReadOnlyAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<DataKeyException>(() => different.InitializeReadOnlyAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_reader_takes_the_key_from_the_environment_when_the_vault_has_none()
    {
        string key = NewKey();
        var secrets = new SecretStore(new UnsupportedSecretVault(), new FakeEnvironment().Set("ALLSTATS_DATA_KEY", key));
        var manager = new DataKeyManager(secrets, new FakeMarkStore { Fingerprint = FingerprintOf(key) });

        await manager.InitializeReadOnlyAsync(TestContext.Current.CancellationToken);

        Assert.Equal("data", manager.Unprotect(manager.Protect("data", "ctx"), "ctx"));
    }

    [Fact]
    public async Task A_database_without_mark_gets_a_new_key_and_a_mark()
    {
        (DataKeyManager manager, SecretStore secrets, FakeMarkStore marks) = Create();

        await manager.InitializeAsync(TestContext.Current.CancellationToken);

        string key = secrets.Get(SecretKey.DataKey)!.Reveal();
        Assert.Equal(32, Convert.FromBase64String(key).Length);
        Assert.Equal(FingerprintOf(key), marks.Fingerprint);
        Assert.Equal("data", manager.Unprotect(manager.Protect("data", "ctx"), "ctx"));
    }

    [Fact]
    public async Task The_fingerprint_is_the_first_8_bytes_of_the_sha256_in_hex()
    {
        byte[] key = new byte[32];

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(key)[..8]), DataKeyManager.Fingerprint(key));
        Assert.Equal(16, DataKeyManager.Fingerprint(key).Length);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task An_existing_key_without_mark_is_adopted_not_replaced()
    {
        string key = NewKey();
        (DataKeyManager manager, SecretStore secrets, FakeMarkStore marks) = Create(existingKey: key);

        await manager.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(key, secrets.Get(SecretKey.DataKey)!.Reveal());
        Assert.Equal(FingerprintOf(key), marks.Fingerprint);
    }

    [Fact]
    public async Task A_matching_key_and_mark_load()
    {
        string key = NewKey();
        (DataKeyManager manager, _, _) = Create(key, FingerprintOf(key));

        await manager.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Equal("x", manager.Unprotect(manager.Protect("x", "ctx"), "ctx"));
    }

    [Fact]
    public async Task A_mark_without_a_key_stops_and_never_generates_one()
    {
        (DataKeyManager manager, SecretStore secrets, FakeMarkStore marks) = Create(mark: "0123456789abcdef");

        await Assert.ThrowsAsync<DataKeyException>(() => manager.InitializeAsync(TestContext.Current.CancellationToken));

        Assert.Null(secrets.Get(SecretKey.DataKey));
        Assert.Equal("0123456789abcdef", marks.Fingerprint);
    }

    [Fact]
    public async Task A_mark_with_a_different_key_stops_and_keeps_both()
    {
        string vaultKey = NewKey();
        (DataKeyManager manager, SecretStore secrets, FakeMarkStore marks) = Create(vaultKey, FingerprintOf(NewKey()));
        string markBefore = marks.Fingerprint!;

        DataKeyException error = await Assert.ThrowsAsync<DataKeyException>(() => manager.InitializeAsync(TestContext.Current.CancellationToken));

        Assert.Equal(vaultKey, secrets.Get(SecretKey.DataKey)!.Reveal());
        Assert.Equal(markBefore, marks.Fingerprint);
        Assert.DoesNotContain(vaultKey, error.Message);
        Assert.Throws<InvalidOperationException>(() => manager.Protect("x", "ctx"));
    }

    [Fact]
    public async Task A_vault_value_that_is_not_a_32_byte_key_stops()
    {
        (DataKeyManager manager, _, _) = Create(existingKey: Convert.ToBase64String(new byte[8]));

        await Assert.ThrowsAsync<DataKeyException>(() => manager.InitializeAsync(TestContext.Current.CancellationToken));
    }
}
