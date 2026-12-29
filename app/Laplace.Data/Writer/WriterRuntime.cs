using Npgsql;
using Laplace.Engine.Core;
namespace Laplace.Data.Writer;

// Scope is supplied by the host after resolving the principal, never by the manuscript.
public sealed record WriterRuntime(Func<CancellationToken, ValueTask<NpgsqlConnection>> Open,
    string? Engine, string? Recipes, string? Manifest, string? IsoNames, string? ConnInfo)
{
    public string? Scope { get; set; }
    public Func<IEditionReader>? Editions { get; init; }
    public Func<IClaimSubjectReader>? Subjects { get; init; }
}
