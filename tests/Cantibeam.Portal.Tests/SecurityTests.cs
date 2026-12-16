using System.Security.Cryptography;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Tests;

public sealed class SecurityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-portal-sec-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Argon2_hashes_verify_and_differ_per_salt()
    {
        var hasher = new Argon2PasswordHasher();
        var user = new PortalUser();
        var hash = hasher.HashPassword(user, "correct horse battery");
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", hash, StringComparison.Ordinal);
        Assert.NotEqual(hash, hasher.HashPassword(user, "correct horse battery"));
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(user, hash, "correct horse battery"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, hash, "wrong horse battery"));
    }

    [Fact]
    public void Weaker_hashes_ask_for_a_rehash()
    {
        var weak = new Argon2PasswordHasher(new Argon2Parameters(64, 1, 1));
        var hash = weak.HashPassword(new PortalUser(), "secret password");
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, new Argon2PasswordHasher().VerifyHashedPassword(new PortalUser(), hash, "secret password"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain")]
    [InlineData("$argon2i$v=19$m=64,t=1,p=1$c2FsdHNhbHQ$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=64,t=1$c2FsdHNhbHQ$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=99999999,t=1,p=1$c2FsdHNhbHQ$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=64,t=1,p=1$!!!$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=64,t=1,p=1$c2FsdHNhbHQ$aGFzaA")]
    [InlineData("$argon2id$v=19$x=64,t=1,p=1$c2FsdHNhbHQ$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=64,t=1,p=1$c2FsdHNhbHQ")]
    public void Damaged_or_hostile_hashes_fail(string stored) =>
        Assert.Equal(PasswordVerificationResult.Failed, new Argon2PasswordHasher().VerifyHashedPassword(new PortalUser(), stored, "anything"));

    [Fact]
    public void The_key_ring_wraps_keys_and_secrets()
    {
        var ring = new KeyRing(RandomNumberGenerator.GetBytes(32));
        var wrapped = ring.NewWrappedDataKey();
        Assert.Equal(32, ring.UnwrapDataKey(wrapped).Length);
        var secret = ring.ProtectSecret(wrapped, "sk-test");
        Assert.Equal("sk-test", ring.UnprotectSecret(wrapped, secret));
        Assert.Equal(string.Empty, ring.UnprotectSecret(wrapped, []));

        // Another master key, a changed byte or a damaged value: a clear error, and the data stays as it was.
        var other = new KeyRing(RandomNumberGenerator.GetBytes(32));
        Assert.Equal(PortalErrorKind.Unavailable, Assert.Throws<PortalException>(() => other.UnwrapDataKey(wrapped)).Kind);
        Assert.StartsWith("The organisation's protected data cannot be opened", Assert.Throws<PortalException>(() => other.UnprotectSecret(wrapped, secret)).Message, StringComparison.Ordinal);
        Assert.Equal("sk-test", ring.UnprotectSecret(wrapped, secret));
        wrapped[^1] ^= 1;
        Assert.Throws<PortalException>(() => ring.UnwrapDataKey(wrapped));
        Assert.Throws<PortalException>(() => ring.UnwrapDataKey([1, 2, 3]));
        Assert.Throws<ArgumentException>(() => new KeyRing(new byte[5]));
    }

    [Fact]
    public void The_master_key_is_generated_once_or_taken_from_the_settings()
    {
        var options = Options.Create(new PortalOptions { DataDirectory = _dir });
        var first = new KeyRing(options);
        var wrapped = first.NewWrappedDataKey();
        Assert.True(File.Exists(Path.Combine(_dir, "keys", "master.key")));
        Assert.NotNull(new KeyRing(options).UnwrapDataKey(wrapped));

        var configured = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var ring = new KeyRing(Options.Create(new PortalOptions { DataDirectory = _dir, MasterKey = configured }));
        Assert.Throws<PortalException>(() => ring.UnwrapDataKey(wrapped));

        Assert.Throws<InvalidOperationException>(() => new KeyRing(Options.Create(new PortalOptions { DataDirectory = _dir, MasterKey = "not base64!" })));
        Assert.Throws<InvalidOperationException>(() => new KeyRing(Options.Create(new PortalOptions { DataDirectory = _dir, MasterKey = Convert.ToBase64String(new byte[8]) })));
        File.WriteAllBytes(Path.Combine(_dir, "keys", "master.key"), [1, 2]);
        Assert.Throws<InvalidOperationException>(() => new KeyRing(options));
    }

    [Fact]
    public void Tokens_hashes_and_pkce()
    {
        var token = Secrets.NewToken();
        Assert.Equal(43, token.Length);
        Assert.Equal(64, Secrets.Hash(token).Length);
        Assert.NotEqual(token, Secrets.NewToken());
        // RFC 7636 appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Secrets.PkceChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        Assert.True(Secrets.IsValidPkceVerifier("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        Assert.False(Secrets.IsValidPkceVerifier("short"));
        Assert.False(Secrets.IsValidPkceVerifier(new string('a', 42) + "!"));
        Assert.False(Secrets.IsValidPkceVerifier(null));
        Assert.True(Secrets.FixedTimeEquals("a", "a"));
        Assert.False(Secrets.FixedTimeEquals("a", "b"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(EncryptedFileStore.ChunkSize)]
    [InlineData(EncryptedFileStore.ChunkSize * 2 + 7)]
    public async Task Files_round_trip_encrypted(int size)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new EncryptedFileStore(Options.Create(new PortalOptions { DataDirectory = _dir }));
        var key = RandomNumberGenerator.GetBytes(32);
        var org = Guid.NewGuid();
        var id = Guid.NewGuid();
        var content = RandomNumberGenerator.GetBytes(size);
        var written = await store.WriteAsync(org, key, id, new MemoryStream(content), long.MaxValue, ct);
        Assert.Equal(size, written.Size);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), written.Sha256);

        var onDisk = await File.ReadAllBytesAsync(Path.Combine(store.OrganisationDirectory(org), "files", id.ToString("N") + ".bin"), ct);
        if (size >= 16)
        {
            Assert.DoesNotContain(Convert.ToHexString(content.AsSpan(0, 16)), Convert.ToHexString(onDisk), StringComparison.Ordinal);
        }

        await using var read = store.OpenRead(org, key, id)!;
        var back = new MemoryStream();
        await read.CopyToAsync(back, ct);
        Assert.Equal(content, back.ToArray());
        Assert.True(read.CanRead);
        Assert.False(read.CanSeek);
        Assert.False(read.CanWrite);
        Assert.Throws<NotSupportedException>(() => read.Length);
        Assert.Throws<NotSupportedException>(() => read.Position);
        Assert.Throws<NotSupportedException>(() => read.Position = 1);
        Assert.Throws<NotSupportedException>(() => read.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => read.SetLength(1));
        Assert.Throws<NotSupportedException>(() => read.Write([1], 0, 1));
        read.Flush();
    }

    [Fact]
    public async Task Tampered_truncated_or_moved_files_do_not_decrypt()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new EncryptedFileStore(Options.Create(new PortalOptions { DataDirectory = _dir }));
        var key = RandomNumberGenerator.GetBytes(32);
        var org = Guid.NewGuid();
        var id = Guid.NewGuid();
        await store.WriteAsync(org, key, id, new MemoryStream(new byte[EncryptedFileStore.ChunkSize * 2]), long.MaxValue, ct);
        var path = Path.Combine(store.OrganisationDirectory(org), "files", id.ToString("N") + ".bin");
        var original = await File.ReadAllBytesAsync(path, ct);

        async Task AssertFails(byte[] bytes, Guid asId)
        {
            var target = Path.Combine(store.OrganisationDirectory(org), "files", asId.ToString("N") + ".bin");
            await File.WriteAllBytesAsync(target, bytes, ct);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await using var stream = store.OpenRead(org, key, asId)!;
                await stream.CopyToAsync(Stream.Null, ct);
            });
        }

        var flipped = (byte[])original.Clone();
        flipped[100] ^= 1;
        await AssertFails(flipped, id);
        // Cut after the first chunk: the first chunk is not marked last, so the end is noticed.
        await AssertFails(original[..(16 + EncryptedFileStore.ChunkSize + 16)], id);
        await AssertFails(original[..20], id);
        await AssertFails(original, Guid.NewGuid());
        var badMagic = (byte[])original.Clone();
        badMagic[0] = (byte)'X';
        await AssertFails(badMagic, id);
        var badChunk = (byte[])original.Clone();
        badChunk[4] = 0x7F;
        await AssertFails(badChunk, id);

        Assert.Null(store.OpenRead(org, key, Guid.NewGuid()));
        store.Delete(org, id);
        store.Delete(org, id);
        store.DeleteOrganisation(org);
        store.DeleteOrganisation(org);
        Assert.False(Directory.Exists(store.OrganisationDirectory(org)));
    }

    [Fact]
    public async Task Files_over_the_limit_are_refused_and_not_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new EncryptedFileStore(Options.Create(new PortalOptions { DataDirectory = _dir }));
        var org = Guid.NewGuid();
        var error = await Assert.ThrowsAsync<PortalException>(() =>
            store.WriteAsync(org, RandomNumberGenerator.GetBytes(32), Guid.NewGuid(), new MemoryStream(new byte[EncryptedFileStore.ChunkSize + 1]), EncryptedFileStore.ChunkSize, ct));
        Assert.Equal(PortalErrorKind.Invalid, error.Kind);
        Assert.Empty(Directory.GetFiles(Path.Combine(store.OrganisationDirectory(org), "files")));
    }
}
