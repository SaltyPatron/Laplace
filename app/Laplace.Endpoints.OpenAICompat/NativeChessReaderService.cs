using System.Text.Json;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed class NativeChessReaderService(EngineRuntimeService engine)
{
    public Task<ChessDocument> ReadAsync(string operation, object body, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (engine.Runtime is not IChessDocumentReader reader)
                throw new SubstrateUnavailableException(engine.Unavailable ?? "Engine chess reads are unavailable.");
            try { return reader.ReadChess(operation, JsonSerializer.SerializeToUtf8Bytes(body), ct); }
            catch (IOException ex) { throw new SubstrateUnavailableException("Native chess read failed.", ex); }
        }, ct);
    }
}
