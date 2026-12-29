using Laplace.Native;
using System.Runtime.InteropServices;

namespace Laplace.Engine.Core;

public sealed record WriterEdition(Guid Project, Hash128 Lineage, Hash128 Witness, Hash128 Root,
    EvidenceLabel Title, double Trust);

public interface IEditionReader : IRecordReader, ILexicalReader
{
    WriterEdition[] WriterEditionRead(string lineage, Guid? project, Hash128? witness,
        string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeEditionQuery
    {
        public byte* lineage, project;
        public lp_id* witness;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeEdition
    {
        public lp_id lineage, witness, root;
        public NativeLabel title;
        public double trust;
        public fixed byte project[33];
    }

    internal static WriterEdition[] WriterEditionRead(nint handle, string lineage, Guid? project,
        Hash128? witness, string? snapshot, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(lineage);
        lp_id selected = witness.GetValueOrDefault().ToNative();
        fixed (byte* name = NativeStringArgument(lineage), scope = NativeStringArgument(project?.ToString("N")))
        {
            NativeEditionQuery request = new() { lineage = name, project = scope, witness = witness.HasValue ? &selected : null };
            return ReadProjection<NativeEdition, WriterEdition>(handle, "lp_engine_writer_edition_read",
                "lp_engine_editions_free", &request, snapshot, ct, static x => new(
                    Guid.ParseExact(ReadFixedUtf8(x.project, 33), "N"), Hash128.FromNative(x.lineage),
                    Hash128.FromNative(x.witness), Hash128.FromNative(x.root),
                    x.title.Read() ?? throw new InvalidDataException("Missing edition title."), x.trust));
        }
    }
}
