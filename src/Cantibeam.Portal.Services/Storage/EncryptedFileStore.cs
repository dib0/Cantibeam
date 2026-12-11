using System.Buffers.Binary;
using System.Security.Cryptography;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Storage;

/// <summary>Size and hash of a file as it was written (before encryption).</summary>
public sealed record StoredContent(long Size, string Sha256);

/// <summary>
/// Keeps files encrypted in <c>&lt;data&gt;/organisations/&lt;org&gt;/files/&lt;id&gt;.bin</c>.
/// <para>
/// Format: "CBF1", chunk size (int32 BE), an 8-byte random nonce prefix, then chunks of at most 64 KiB, each
/// AES-256-GCM sealed with the organisation's data key. A chunk's nonce is the prefix and its number; its
/// associated data is the file id, its number and a last-chunk flag, so chunks cannot be reordered, moved to
/// another file or cut off without the read failing.
/// </para>
/// </summary>
public sealed class EncryptedFileStore(IOptions<PortalOptions> options)
{
    internal const int ChunkSize = 64 * 1024;
    private const int TagBytes = 16;
    private const int HeaderBytes = 16;
    private static readonly byte[] Magic = "CBF1"u8.ToArray();

    private readonly string _root = Path.Combine(options?.Value.DataPath ?? throw new ArgumentNullException(nameof(options)), "organisations");

    /// <summary>The folder of one organisation's files.</summary>
    public string OrganisationDirectory(Guid organisationId) => Path.Combine(_root, organisationId.ToString("N"));

    private string FilePath(Guid organisationId, Guid fileId) => Path.Combine(OrganisationDirectory(organisationId), "files", fileId.ToString("N") + ".bin");

    /// <summary>
    /// Encrypts <paramref name="content"/> into the store. Throws <see cref="PortalException"/> when it is larger
    /// than <paramref name="maxBytes"/>; nothing is left behind then.
    /// </summary>
    public async Task<StoredContent> WriteAsync(Guid organisationId, byte[] dataKey, Guid fileId, Stream content, long maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataKey);
        ArgumentNullException.ThrowIfNull(content);
        var path = FilePath(organisationId, fileId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        var prefix = RandomNumberGenerator.GetBytes(8);
        using var aes = new AesGcm(dataKey, TagBytes);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var header = new byte[HeaderBytes];
                Magic.CopyTo(header, 0);
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), ChunkSize);
                prefix.CopyTo(header, 8);
                await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);

                var current = new byte[ChunkSize];
                var next = new byte[ChunkSize];
                var currentLength = await FillAsync(content, current, cancellationToken).ConfigureAwait(false);
                var sealedChunk = new byte[ChunkSize + TagBytes];
                for (uint index = 0; ; index++)
                {
                    // Read ahead, so the last chunk is known when it is sealed.
                    var nextLength = currentLength == ChunkSize ? await FillAsync(content, next, cancellationToken).ConfigureAwait(false) : 0;
                    var last = nextLength == 0;
                    total += currentLength;
                    if (total > maxBytes)
                    {
                        throw PortalException.Invalid("The file is larger than {0} MB.", maxBytes / (1024 * 1024));
                    }

                    sha.AppendData(current, 0, currentLength);
                    aes.Encrypt(Nonce(prefix, index), current.AsSpan(0, currentLength), sealedChunk.AsSpan(0, currentLength), sealedChunk.AsSpan(currentLength, TagBytes), Associated(fileId, index, last));
                    await output.WriteAsync(sealedChunk.AsMemory(0, currentLength + TagBytes), cancellationToken).ConfigureAwait(false);
                    if (last)
                    {
                        break;
                    }

                    (current, next) = (next, current);
                    currentLength = nextLength;
                }
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        return new StoredContent(total, Convert.ToHexStringLower(sha.GetHashAndReset()));
    }

    /// <summary>
    /// A read-only stream of the decrypted file; null when the file is not there. Reading throws
    /// <see cref="CryptographicException"/> when the file was changed, cut short or belongs to another id.
    /// </summary>
    public Stream? OpenRead(Guid organisationId, byte[] dataKey, Guid fileId)
    {
        ArgumentNullException.ThrowIfNull(dataKey);
        var path = FilePath(organisationId, fileId);
        if (!File.Exists(path))
        {
            return null;
        }

        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        try
        {
            return new DecryptingStream(file, dataKey, fileId);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Deletes one file; a missing file is fine.</summary>
    public void Delete(Guid organisationId, Guid fileId) => TryDelete(FilePath(organisationId, fileId));

    /// <summary>Deletes all files of an organisation.</summary>
    public void DeleteOrganisation(Guid organisationId)
    {
        var directory = OrganisationDirectory(organisationId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    internal static byte[] Nonce(byte[] prefix, uint index)
    {
        var nonce = new byte[12];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), index);
        return nonce;
    }

    internal static byte[] Associated(Guid fileId, uint index, bool last)
    {
        var data = new byte[21];
        fileId.TryWriteBytes(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), index);
        data[20] = last ? (byte)1 : (byte)0;
        return data;
    }

    private static async Task<int> FillAsync(Stream input, byte[] buffer, CancellationToken cancellationToken)
    {
        var filled = 0;
        while (filled < buffer.Length)
        {
            var read = await input.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return filled;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Left for the next clean-up; the file is encrypted either way.
        }
    }

    /// <summary>Decrypts chunk by chunk while it is read.</summary>
    private sealed class DecryptingStream : Stream
    {
        private readonly FileStream _file;
        private readonly AesGcm _aes;
        private readonly Guid _fileId;
        private readonly byte[] _prefix = new byte[8];
        private readonly int _chunkSize;
        private readonly byte[] _sealed;
        private readonly byte[] _plain;
        private int _plainLength;
        private int _plainOffset;
        private uint _index;
        private bool _done;

        public DecryptingStream(FileStream file, byte[] key, Guid fileId)
        {
            _file = file;
            _fileId = fileId;
            Span<byte> header = stackalloc byte[HeaderBytes];
            file.ReadExactly(header);
            if (!header[..4].SequenceEqual(Magic))
            {
                throw new CryptographicException("Not an encrypted portal file.");
            }

            _chunkSize = BinaryPrimitives.ReadInt32BigEndian(header[4..]);
            if (_chunkSize is < 1024 or > 4 * 1024 * 1024)
            {
                throw new CryptographicException("Damaged portal file.");
            }

            header[8..].CopyTo(_prefix);
            _sealed = new byte[_chunkSize + TagBytes];
            _plain = new byte[_chunkSize];
            _aes = new AesGcm(key, TagBytes);
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_plainOffset == _plainLength && !_done)
            {
                NextChunk();
            }

            var count = Math.Min(buffer.Length, _plainLength - _plainOffset);
            _plain.AsSpan(_plainOffset, count).CopyTo(buffer);
            _plainOffset += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        private void NextChunk()
        {
            var read = _file.ReadAtLeast(_sealed, _sealed.Length, throwOnEndOfStream: false);
            if (read < TagBytes)
            {
                throw new CryptographicException("The portal file is cut short.");
            }

            // A chunk shorter than the full size must be the last one; a full one is last when the file ends here.
            var last = read < _sealed.Length || _file.Position == _file.Length;
            var length = read - TagBytes;
            _aes.Decrypt(Nonce(_prefix, _index), _sealed.AsSpan(0, length), _sealed.AsSpan(length, TagBytes), _plain.AsSpan(0, length), Associated(_fileId, _index, last));
            _index++;
            _plainLength = length;
            _plainOffset = 0;
            _done = last;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _aes.Dispose();
                _file.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
