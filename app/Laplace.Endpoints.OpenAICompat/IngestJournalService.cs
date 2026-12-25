using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed class IngestJournalUnavailableException(Exception inner)
    : Exception("The application ingest journal could not be read.", inner);

/// <summary>
/// Reads and administers durable operational ingest journals directly in the application
/// database (<c>app.ingest_runs</c>, <c>app.ingest_run_files</c>, <c>app.ingest_run_events</c>),
/// written in real time by the native <c>laplace</c> engine. No filesystem polling or
/// intermediate <c>.jsonl</c> log scraping is performed.
/// </summary>
internal sealed partial class IngestJournalService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<IngestJournalService> _logger;

    internal sealed class RunState
    {
        public Guid RunId { get; set; }
        public Guid? ParentRunId { get; set; }
        public string RunKind { get; set; } = "recipe";
        public string? TargetLabel { get; set; }
        public string? TraceId { get; set; }
        public string SourceName { get; set; } = "";
        public string? SourceId { get; set; }
        public string? Generation { get; set; }
        public string? Host { get; set; }
        public int? Pid { get; set; }
        public string Status { get; set; } = "running";
        public string? Phase { get; set; }
        public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? EndedAt { get; set; }
        public long FilesDone { get; set; }
        public long FilesTotal { get; set; }
        public long BytesDone { get; set; }
        public long BytesTotal { get; set; }
        public long Entities { get; set; }
        public long Physicalities { get; set; }
        public long Attestations { get; set; }
        public bool AttestationsMeasured { get; set; }
        public long ElapsedMs { get; set; }
        public string? Error { get; set; }
    }

    internal sealed class FileState
    {
        public Guid RunId { get; set; }
        public string FileLabel { get; set; } = "";
        public string SourceName { get; set; } = "";
        public string? FileId { get; set; }
        public string Status { get; set; } = "running";
        public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? EndedAt { get; set; }
        public long Bytes { get; set; }
        public long Records { get; set; }
        public long Entities { get; set; }
        public long Physicalities { get; set; }
        public long Attestations { get; set; }
        public string? Error { get; set; }
    }

    internal sealed record LatestSourceRun(
        string SourceName,
        string RunId,
        string Status,
        string? Phase,
        DateTimeOffset? StartedAt,
        DateTimeOffset? EndedAt);

    public IngestJournalService(IServiceProvider services, ILogger<IngestJournalService> logger)
    {
        _services = services;
        _logger = logger;
    }

    internal static (double? DecomposeMbPerS, double? LoadRowsPerS) ComputePhaseRates(
        long bytesDone, long entities, long physicalities, long? decomposeMs, long? copyMs)
    {
        double? decRate = (decomposeMs is > 0 && bytesDone > 0)
            ? Math.Round((bytesDone / 1e6) / (decomposeMs.Value / 1000.0), 2)
            : null;
        long totalRows = entities + physicalities;
        double? loadRate = (copyMs is > 0 && totalRows > 0)
            ? Math.Round(totalRows / (copyMs.Value / 1000.0), 1)
            : null;
        return (decRate, loadRate);
    }
}
