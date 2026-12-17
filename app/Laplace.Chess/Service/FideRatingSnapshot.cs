using Microsoft.Extensions.Logging;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Laplace.Engine.Core;

namespace Laplace.Chess.Service;

/// <summary>
/// Durable, derived projection of one successfully parsed FIDE rating publication.
///
/// The XML/ZIP remains the provider artifact and the native XML grammar remains the
/// field authority. This snapshot only prevents an interactive read from paying the
/// provider download + complete grammar projection again after every API restart.
/// It is never admitted as an independent witness.
/// </summary>
internal static class FideRatingSnapshot
{
    private const int SnapshotVersion = 1;
    private const string SnapshotFileName = "rating-list.snapshot.json.gz";

    private sealed record Envelope(
        int Version,
        string SourceUrl,
        DateTimeOffset FetchedAt,
        string ArchiveSha256,
        string PlayersSha256,
        FideRatingList.Player[] Players);

    internal sealed record Loaded(
        FideRatingList.Player[] Players,
        DateTimeOffset FetchedAt,
        string ArchiveSha256);

    internal static string DefaultPath
    {
        get
        {
            string? configured = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_FIDE_SNAPSHOT");
            if (!string.IsNullOrWhiteSpace(configured))
                return Path.GetFullPath(configured.Trim());

            return Path.Combine(
                ChessLabPaths.ResolveWritableChessStateDir(null, "fide"),
                SnapshotFileName);
        }
    }

    internal static async Task<Loaded?> TryLoadAsync(
        string path,
        CancellationToken ct)
    {
        Envelope? envelope;
        try
        {
            await using var raw = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var gzip = new GZipStream(raw, CompressionMode.Decompress, leaveOpen: false);
            envelope = await JsonSerializer.DeserializeAsync<Envelope>(gzip, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingSnapshot), ex,
                "FIDE_SNAPSHOT_READ_FAILED path={SnapshotPath}; the derived snapshot will be rebuilt.", path);
            return null;
        }

        if (envelope is null
            || envelope.Version != SnapshotVersion
            || !string.Equals(envelope.SourceUrl, FideRatingList.XmlArchiveUrl, StringComparison.Ordinal)
            || !ValidSha256(envelope.ArchiveSha256)
            || !ValidSha256(envelope.PlayersSha256)
            || envelope.Players is null
            || envelope.Players.Length == 0
            || envelope.Players.Any(static p =>
                p is null || p.FideId is null || p.FideId.Length is < 4 or > 12
                || !p.FideId.All(char.IsDigit)
                || string.IsNullOrWhiteSpace(p.Name)))
        {
            Laplace.Ops.LaplaceLogging.For(typeof(FideRatingSnapshot)).LogWarning(
                "FIDE_SNAPSHOT_REJECTED path={SnapshotPath} reason=invalid-envelope; rebuilding derived state.", path);
            return null;
        }

        string actualPlayersSha = PlayerPayloadSha256(envelope.Players);
        if (!actualPlayersSha.Equals(envelope.PlayersSha256, StringComparison.OrdinalIgnoreCase))
        {
            Laplace.Ops.LaplaceLogging.For(typeof(FideRatingSnapshot)).LogWarning(
                "FIDE_SNAPSHOT_REJECTED path={SnapshotPath} reason=payload-digest-mismatch; rebuilding derived state.", path);
            return null;
        }

        var interned = FideRatingList.InternSharedFields(envelope.Players);
        return new Loaded(interned, envelope.FetchedAt, envelope.ArchiveSha256);
    }

    internal static async Task SaveAsync(
        string path,
        FideRatingList.Player[] players,
        DateTimeOffset fetchedAt,
        string archiveSha256,
        CancellationToken ct)
    {
        if (players.Length == 0)
            throw new ArgumentException("FIDE snapshot cannot contain zero players.", nameof(players));
        if (!ValidSha256(archiveSha256))
            throw new ArgumentException("FIDE archive SHA-256 must be 64 hex characters.", nameof(archiveSha256));

        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("FIDE snapshot path has no parent directory.");
        Directory.CreateDirectory(directory);

        string tempPath = fullPath + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            var envelope = new Envelope(
                SnapshotVersion,
                FideRatingList.XmlArchiveUrl,
                fetchedAt,
                archiveSha256.ToUpperInvariant(),
                PlayerPayloadSha256(players),
                players);

            await using (var file = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.WriteThrough))
            {
                await using (var gzip = new GZipStream(
                    file, CompressionLevel.Fastest, leaveOpen: true))
                {
                    await JsonSerializer.SerializeAsync(gzip, envelope, cancellationToken: ct)
                        .ConfigureAwait(false);
                }

                await file.FlushAsync(ct).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }

            // A single atomic replacement owns activation. The active file contains both
            // provenance and its projected-player payload digest, so there is no two-file
            // rename window that can destroy the last known-good generation.
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    // Stream JSON serialization directly into IncrementalHash so hashing ~1.5M+ FIDE players
    // never allocates a 300+ MB contiguous LOH buffer on small hosting VMs.
    private static string PlayerPayloadSha256(FideRatingList.Player[] players)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sink = new HashingWriteStream(hash);
        JsonSerializer.Serialize(sink, players);
        return Convert.ToHexString(hash.GetCurrentHash());
    }

    private sealed class HashingWriteStream(IncrementalHash hash) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => hash.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => hash.AppendData(buffer);
    }

    private static bool ValidSha256(string? value)
        => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingSnapshot), ex,
                "FIDE snapshot temporary file cleanup failed for {TemporaryPath}.", path);
        }
    }
}
