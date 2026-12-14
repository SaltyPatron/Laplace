using Laplace.Api.Contracts;
using Laplace.Data;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Describes an installed operation from the catalog row, with the signature parse and
/// write/destructive policy <see cref="InstalledOpInvoker"/> itself applies.
/// </summary>
internal static class OpCatalogProjection
{
    internal static OpDescription Describe(NpgsqlSubstrateReads.ApiCatalogRow row)
    {
        if (string.IsNullOrEmpty(row.Name) || row.Args is null || row.Kind is null)
            throw new InvalidDataException("The installed operation catalog returned an incomplete signature.");
        return new OpDescription(row.Name, row.Args, row.Returns, row.Kind,
            InstalledOpInvoker.ParseSignature(row.Args)
                .Select(p => new OpParameterDescription(p.Name, p.Type, p.Optional)).ToArray(),
            InstalledOpInvoker.IsWritable(row.Name), InstalledOpInvoker.IsDestructive(row.Name));
    }
}
