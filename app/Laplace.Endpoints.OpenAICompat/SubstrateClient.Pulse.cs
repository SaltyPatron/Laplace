using Laplace.Api.Contracts;
using Laplace.Data;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class SubstrateClient
{
    // Witness readings have no modality dimension. Leave unmeasured totals unknown.
    public Task<ModalitiesResponse> ModalitiesAsync(CancellationToken ct) =>
        Task.FromResult(new ModalitiesResponse("modalities", null, null, null, null, null));

    public async Task<PulseResponse> PulseAsync(long nowUnix, CancellationToken ct)
    {
        var pulse = await NpgsqlSubstrateReads.SubstratePulseAsync(_dataSource, ct, TranslateSubstrateError);
        return new PulseResponse("pulse", nowUnix,
            pulse?.Entities, pulse?.Attestations, pulse?.Consensus, pulse?.Physicalities,
            null, null, null);
    }
}
