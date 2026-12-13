using System.Text.Json;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class ContentPublicationTests
{
    private static readonly string FileId = new('a', 32);
    private static readonly string SourceId = new('b', 32);
    private static string FileEvent(string kind) =>
        JsonSerializer.Serialize(new { run_id = "run", @event = kind, file_id = FileId, file_bytes = 17 });
    private static string End(string run = "run") =>
        JsonSerializer.Serialize(new { run_id = run, @event = "complete", source_id = SourceId });

    [Theory]
    [InlineData("file-known")]
    [InlineData("file-composed")]
    public void UsesPublishedIdentities(string kind)
    {
        var ids = ContentAdmissions.Publication([FileEvent(kind), End()], 17);
        Assert.Equal(FileId, ids.File);
        Assert.Equal(SourceId, ids.Source);
    }

    [Fact]
    public void RejectsPartialConflictingOrMixedRuns()
    {
        var file = FileEvent("file-composed");
        Assert.Throws<InvalidOperationException>(() => ContentAdmissions.Publication([file], 17));
        Assert.Throws<InvalidOperationException>(() => ContentAdmissions.Publication([End()], 17));
        Assert.Throws<InvalidOperationException>(() => ContentAdmissions.Publication([file, End()], 18));
        Assert.Throws<InvalidOperationException>(() => ContentAdmissions.Publication([file, End("other")], 17));
        Assert.Throws<InvalidOperationException>(() => ContentAdmissions.Publication([file, file, End()], 17));
        Assert.Throws<InvalidOperationException>(() => ContentAdmissions.Publication([file, End(), file], 17));
    }
}
