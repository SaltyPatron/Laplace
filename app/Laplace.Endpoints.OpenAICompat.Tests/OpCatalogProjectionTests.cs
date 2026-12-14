using Laplace.Data;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class OpCatalogProjectionTests
{
    [Theory]
    [InlineData("ops.evict_source", true, true)]
    [InlineData("ops.cancel_backend", true, false)]
    [InlineData("ops.looks_like_reset", false, false)]
    public void UsesTheInvokerPolicyNotOperationNameHeuristics(string name, bool writable, bool destructive)
    {
        var description = OpCatalogProjection.Describe(Row(name, "p_id bytea, p_note text DEFAULT 'a,b'::text"));
        Assert.Equal(writable, description.Writable);
        Assert.Equal(destructive, description.Destructive);
        Assert.Collection(description.Parameters,
            p => { Assert.Equal("p_id", p.Name); Assert.Equal("bytea", p.Type); Assert.False(p.Optional); },
            p => { Assert.Equal("p_note", p.Name); Assert.Equal("text", p.Type); Assert.True(p.Optional); });
    }

    [Fact]
    public void KeepsTheExactSignatureAndEveryInvokerParameter()
    {
        const string signature = "p_names text[], p_limit bigint DEFAULT 9223372036854775807";
        var result = OpCatalogProjection.Describe(Row("ops.example", signature));
        Assert.Equal(signature, result.Args);
        Assert.Equal(InstalledOpInvoker.ParseSignature(signature).Select(p => (p.Name, p.Type, p.Optional)),
            result.Parameters.Select(p => (p.Name, p.Type, p.Optional)));
    }

    [Fact]
    public void MissingCatalogFieldsDoNotBecomeAUsableEmptySignature()
    {
        Assert.Throws<InvalidDataException>(() => OpCatalogProjection.Describe(new("ops.example", null, null, null)));
    }

    [Fact]
    public void ZeroParametersAndProcedureReturnMeaningRemainDistinct()
    {
        var row = Row("ops.analyze_substrate", "") with { Kind = "procedure", Returns = null };
        var result = OpCatalogProjection.Describe(row);
        Assert.Empty(result.Parameters); Assert.Null(result.Returns); Assert.Equal("procedure", result.Kind);
    }

    [Fact]
    public void UnnamedInputsHaveTypedOrdinalsIndependentOfOutputColumns()
    {
        var op = OpCatalogProjection.Describe(Row("laplace_edr4d", "geometry, geometry, double precision, OUT value bigint"));
        Assert.Equal(["$1::geometry", "$2::geometry", "$3::double precision"], op.Parameters.Select(p => p.Name));
        Assert.Equal("double precision", op.Parameters[2].Type);
        Assert.Equal("$1::blake3[]", Assert.Single(OpCatalogProjection.Describe(Row("laplace_path", "blake3[]")).Parameters).Name);
    }

    private static NpgsqlSubstrateReads.ApiCatalogRow Row(string name, string args) =>
        new(name, args, "TABLE(value text)", "function");
}
