using Laplace.Ops;
using Xunit;

namespace Laplace.Chess.Service.Tests;

public sealed class FideWorkerFailureTests
{
    [Fact]
    public void FailureCleanupRetainsEveryDistinctWorkerCauseWithoutReplacingTheInitiatingFailure()
    {
        var primary = new InvalidDataException("fide-parser-primary-fixture");
        var first = new IOException("fide-worker-first-fixture", new IOException("fide-worker-inner-fixture"));
        var second = new InvalidOperationException("fide-worker-second-fixture");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        using var capture = LogCapture.Start();
        var returned = Assert.Throws<InvalidDataException>((Action)(() =>
        {
            try { throw primary; }
            catch
            {
                FideRatingList.DrainFailedWorkers([Task.FromException(first), Task.FromException(second),
                    Task.FromException(first), Task.FromCanceled(canceled.Token)]);
                throw;
            }
        }));
        Assert.Same(primary, returned);
        var failures = capture.Events
            .Where(e => e.Message.Contains("FIDE_WORKER_DRAIN_FAILED", StringComparison.Ordinal))
            .Select(e => e.Exception)
            .OfType<AggregateException>()
            .ToList();
        var aggregate = Assert.Single(failures);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.Contains(first, aggregate.InnerExceptions);
        Assert.Contains(second, aggregate.InnerExceptions);
    }

    [Fact]
    public void RequestedWorkerCancellationDoesNotProduceASpuriousSecondaryFailure()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        using var capture = LogCapture.Start();
        FideRatingList.DrainFailedWorkers([Task.FromCanceled(canceled.Token), Task.CompletedTask]);
        var failures = capture.Events
            .Where(e => e.Message.Contains("FIDE_WORKER_DRAIN_FAILED", StringComparison.Ordinal))
            .Select(e => e.Exception)
            .OfType<AggregateException>()
            .ToList();
        Assert.Empty(failures);
    }
}
