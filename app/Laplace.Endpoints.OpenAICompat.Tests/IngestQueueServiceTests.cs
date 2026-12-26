using System.Collections.Concurrent;
using Laplace.Endpoints.OpenAICompat;
using Laplace.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class IngestQueueServiceTests
{
    private sealed class FakeLauncher
    {
        private int _nextPid = 4000;
        private int _activeCount;
        public int MaxConcurrentActive { get; private set; }
        public List<string> StartedOrder { get; } = [];
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<IngestProcessRunner.CompletionReceipt>> _completions = new();
        private readonly ConcurrentDictionary<int, (Guid RunId, IngestProcessRunner.StartReceipt Receipt)> _byPid = new();

        public IngestQueueService.LaunchCallbacks Callbacks => new(
            Start: spec =>
            {
                int pid = Interlocked.Increment(ref _nextPid);
                var runId = Guid.NewGuid();
                var receipt = new IngestProcessRunner.StartReceipt(
                    pid, spec.SourceName, spec.TargetPath, "laplace", ["ingest", spec.SourceName], DateTimeOffset.UtcNow)
                { ProcessRunId = runId };
                int nowActive = Interlocked.Increment(ref _activeCount);
                lock (StartedOrder)
                {
                    if (nowActive > MaxConcurrentActive) MaxConcurrentActive = nowActive;
                    StartedOrder.Add(spec.SourceName);
                }
                _completions[runId] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _byPid[pid] = (runId, receipt);
                return receipt;
            },
            WaitForCompletion: (runId, ct) => _completions[runId].Task.WaitAsync(ct),
            Stop: pid =>
            {
                if (_byPid.TryGetValue(pid, out var entry) && _completions.TryGetValue(entry.RunId, out var tcs))
                {
                    if (tcs.TrySetResult(new IngestProcessRunner.CompletionReceipt(
                        entry.Receipt, DateTimeOffset.UtcNow, "stopped", null, false)))
                        Interlocked.Decrement(ref _activeCount);
                    return new IngestProcessRunner.StopReceipt(pid, true, true, true);
                }
                return new IngestProcessRunner.StopReceipt(pid, false, false, false);
            },
            HasExternalActiveProcess: () => false);

        public void Complete(Guid runId, int exitCode = 0, string stderr = "")
        {
            var entry = _byPid.Values.Single(x => x.RunId == runId);
            var status = exitCode == 0 ? "completed" : "failed";
            if (_completions[runId].TrySetResult(new IngestProcessRunner.CompletionReceipt(
                entry.Receipt, DateTimeOffset.UtcNow, status, exitCode, false) { Stderr = stderr }))
                Interlocked.Decrement(ref _activeCount);
        }
    }

    private static IngestQueueService CreateQueue(FakeLauncher launcher, IReadOnlyDictionary<string, int>? orderMap = null)
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new IngestQueueService(
            services,
            NullLogger<IngestQueueService>.Instance,
            launcher.Callbacks,
            () => orderMap ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["fide"] = 10,
                ["fide-links"] = 11,
                ["chess-books"] = 12,
                ["prosocial-dialog"] = 20,
            });
    }

    [Fact]
    public async Task EnqueueBatch_RunsStrictlySequentiallyAndContinuesPastFailure()
    {
        var launcher = new FakeLauncher();
        using var queue = CreateQueue(launcher);

        var enq = await queue.EnqueueAsync(
        [
            new("source", "fide"),
            new("source", "fide-links"),
            new("source", "chess-books"),
            new("source", "prosocial-dialog"),
        ], canonicalOrder: false, allowDuplicate: false);

        Assert.Equal(4, enq.Items.Count);
        Assert.Equal("running", enq.Items[0].Status);
        Assert.All(enq.Items.Skip(1), i => Assert.Equal("queued", i.Status));
        Assert.Equal(1, launcher.MaxConcurrentActive);

        // Finish #1 (completed) -> #2 starts.
        launcher.Complete(enq.Items[0].ProcessRunId!.Value, exitCode: 0);
        await WaitUntilAsync(async () => (await queue.GetSnapshotAsync()).Active?.SourceName == "fide-links");

        // Fail #2 -> #3 still starts automatically.
        var snap2 = await queue.GetSnapshotAsync();
        launcher.Complete(snap2.Active!.ProcessRunId!.Value, exitCode: 1, stderr: "ERROR: simulated corpus failure");
        await WaitUntilAsync(async () => (await queue.GetSnapshotAsync()).Active?.SourceName == "chess-books");

        // Complete #3 and #4.
        var snap3 = await queue.GetSnapshotAsync();
        launcher.Complete(snap3.Active!.ProcessRunId!.Value, exitCode: 0);
        await WaitUntilAsync(async () => (await queue.GetSnapshotAsync()).Active?.SourceName == "prosocial-dialog");

        var snap4 = await queue.GetSnapshotAsync();
        launcher.Complete(snap4.Active!.ProcessRunId!.Value, exitCode: 0);
        await WaitUntilAsync(async () => (await queue.GetSnapshotAsync()).Active is null);

        Assert.Equal(1, launcher.MaxConcurrentActive);
        Assert.Equal(["fide", "fide-links", "chess-books", "prosocial-dialog"], launcher.StartedOrder);

        var finalSnap = await queue.GetSnapshotAsync();
        Assert.Empty(finalSnap.Pending);
        var failed = Assert.Single(finalSnap.Recent, x => x.SourceName == "fide-links");
        Assert.Equal("failed", failed.Status);
        Assert.Equal(1, failed.ExitCode);
        Assert.Contains("simulated corpus failure", failed.Error);
    }

    [Fact]
    public async Task EnqueueBatch_CanonicalOrderSortsDependenciesAndDeduplicates()
    {
        var launcher = new FakeLauncher();
        using var queue = CreateQueue(launcher);
        await queue.SetPausedAsync(true);

        var enq = await queue.EnqueueAsync(
        [
            new("source", "chess-books"),
            new("source", "fide-links"),
            new("source", "fide"),
            new("source", "fide-links"),
        ], canonicalOrder: true, allowDuplicate: false);

        Assert.Equal(3, enq.Items.Count);
        Assert.Single(enq.Deduplicated);
        Assert.Equal(["fide", "fide-links", "chess-books"], enq.Snapshot.Pending.Select(x => x.SourceName).ToArray());
    }

    [Fact]
    public async Task MovePauseResumeAndCancel_ManagePendingItemsDeterministically()
    {
        var launcher = new FakeLauncher();
        using var queue = CreateQueue(launcher);
        await queue.SetPausedAsync(true);

        var enq = await queue.EnqueueAsync(
        [
            new("source", "fide"),
            new("source", "fide-links"),
            new("source", "chess-books"),
        ], canonicalOrder: false, allowDuplicate: false);

        // Move chess-books to top -> [chess-books, fide, fide-links]
        var moved = await queue.MoveAsync(enq.Items[2].QueueId, "top");
        Assert.Equal(["chess-books", "fide", "fide-links"], moved.Pending.Select(x => x.SourceName).ToArray());

        // Cancel fide -> [chess-books, fide-links]
        var (cancelled, afterCancel) = await queue.CancelItemAsync(enq.Items[0].QueueId);
        Assert.NotNull(cancelled);
        Assert.Equal("cancelled", cancelled!.Status);
        Assert.Equal(["chess-books", "fide-links"], afterCancel.Pending.Select(x => x.SourceName).ToArray());

        // Resume -> chess-books launches immediately.
        var resumed = await queue.SetPausedAsync(false);
        Assert.Equal("chess-books", resumed.Active?.SourceName);
        Assert.Single(resumed.Pending);
        Assert.Equal("fide-links", resumed.Pending[0].SourceName);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await predicate()) return;
            await Task.Delay(15);
        }
        throw new TimeoutException("Timed out waiting for queue state transition.");
    }
}
