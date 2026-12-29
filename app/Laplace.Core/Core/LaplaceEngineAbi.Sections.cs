using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

public enum EntitySection
{
    EntityFacetsDetail = 1,
    EvidenceCount = 2,
    EntityPhysicalities = 3,
    ConsensusOutLabeled = 4,
    ConsensusInLabeled = 5,
    Trajectory = 6,
    EvidenceSeriesReceipt = 7,
    ClaimSpidersByClaims = 8,
    SalientFacts = 9,
    LexiconRelations = 10,
    LexiconReadings = 11,
    LexiconDescriptions = 12,
    MeshPosition = 13,
    EntityRecord = 14,
    Contrast = 15,
    GraphWalk = 16,
    GraphWalkFiltered = 17,
    GraphPoints = 18,
    PreviewLabels = 19,
    ResolveRefs = 20,
    DisplayLabels = 21,
    WitnessInventory = 22,
    Leaderboard = 23,
    WalkBranches = 24,
}

public sealed record RankedStanding(string IdHex, string Label, short Tier, double Confidence, double Rating,
    double Deviation, long Matches, string PartsJson);
public sealed record WalkBranch(int Depth, string Path, decimal EffMu, decimal PathMu, long Witnesses);

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SectionQuery
    {
        public lp_id* ids;
        public nint* terms;
        public byte* language;
        public long witnesses;
        public int section, nids, nterms, limit, fanout, nodes, minimum, maximum;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SectionData
    {
        public byte** values;
        public int* lengths;
        public int columns;
        public nint owner;
    }

    // A span-backed row cannot escape the native result's lifetime.
    public readonly ref struct SectionRow
    {
        private readonly SectionData _row;
        internal SectionRow(SectionData row) => _row = row;
        private int Size(int i) => (uint)i < _row.columns ? _row.lengths[i] :
            throw new InvalidDataException($"Missing section column {i}.");
        public bool IsDBNull(int i) => Size(i) < 0;
        private ReadOnlySpan<byte> Value(int i, int? width = null)
        {
            int size = Size(i);
            if (size < 0 || (width.HasValue && size != width.Value))
                throw new InvalidDataException($"Unexpected field width {size} at section column {i}.");
            return new(_row.values[i], size);
        }

        public short GetInt16(int i) => BinaryPrimitives.ReadInt16BigEndian(Value(i, 2));
        public int GetInt32(int i) => BinaryPrimitives.ReadInt32BigEndian(Value(i, 4));
        public long GetInt64(int i) => BinaryPrimitives.ReadInt64BigEndian(Value(i, 8));
        public bool GetBoolean(int i) => Value(i, 1)[0] != 0;
        public double GetDouble(int i) => BinaryPrimitives.ReadDoubleBigEndian(Value(i, 8));
        public decimal GetDecimal(int i) => (decimal)GetDouble(i);
        public string GetString(int i) => Encoding.UTF8.GetString(Value(i));
        public string? Text(int i) => IsDBNull(i) ? null : GetString(i);
        public string Hex(int i) => Convert.ToHexStringLower(Value(i, 16));
        public byte[] Id(int i) => Value(i, 16).ToArray();
    }

    public delegate T SectionMap<T>(SectionRow row);

    // Only valid on the stack of VisitSnapshot. Never pool a raw connection
    // or issue a nested lease for any of these readers.
    public sealed class EntitySnapshot
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly string _snapshot;
        private readonly CancellationToken _ct;
        private nint _handle;
        public Hash128 Generation { get; }

        internal EntitySnapshot(nint handle, string snapshot, Hash128 generation, CancellationToken ct)
        {
            _handle = handle;
            _snapshot = snapshot;
            Generation = generation;
            _ct = ct;
        }

        internal void End() => _handle = 0;
        private nint Active()
        {
            if (_thread != Environment.CurrentManagedThreadId || _handle == 0)
                throw new InvalidOperationException("Projection outside its native read scope.");
            _ct.ThrowIfCancellationRequested();
            return _handle;
        }

        public LexicalSense[] Senses(Hash128 term) =>
            LexicalSenses(Active(), term, int.MaxValue, false, _snapshot, _ct);
        public FieldEvidence[] SharedTargets(Hash128[] seeds, int? keep, string? language) =>
            ReadField(Active(), seeds, keep, 1, 0, language, _snapshot, _ct, shared: true);
        public FieldEvidence[] Field(Hash128[] seeds, int? keep, int rounds, int nearest, string? language) =>
            ReadField(Active(), seeds, keep, rounds, nearest, language, _snapshot, _ct);
        public EntityPath[] Paths(Hash128[] ids) => ReadPaths(Active(), ids, _snapshot, _ct);
        public NamedLeader[] Leaders(int[] bands, int perBand, string? language) =>
            BandLeaders(Active(), bands, perBand, language, _snapshot, _ct);
        public RankedStanding[] Leaderboard(int offset, int limit, bool byMatches, short? tier, string? language) =>
            Read(EntitySection.Leaderboard, [], static row =>
            {
                string id = row.Hex(2);
                return new RankedStanding(id, row.Text(6) ?? id, row.GetInt16(7), row.GetDouble(4),
                    row.GetDouble(8), row.GetDouble(9), row.GetInt64(10), row.Text(3) ?? "[]");
            }, limit: limit, fanout: offset, nodes: byMatches ? 1 : 0, minimum: tier, language: language);
        public WalkBranch[] WalkBranches(string? prompt, string? entity, string? relation, int depth, int breadth, int limit) =>
            Read(EntitySection.WalkBranches, [], static row => new WalkBranch(row.GetInt32(0), row.GetString(1),
                row.GetDecimal(2), row.GetDecimal(3), row.GetInt64(4)), limit: limit, fanout: breadth,
                nodes: depth, terms: [prompt, entity, relation]);
        public EntityProjection? Entity(EntityQuery query) => ExploreEntity(Active(), query, _snapshot, _ct);
        public EngineWitnessShare[] Attribution(Hash128[] claims) => WitnessAttributionBp(Active(), claims, _snapshot, _ct);
        public Dictionary<string, string> WitnessLabels()
        {
            var sources = Read(EntitySection.WitnessInventory, [], static r =>
                (Id: r.Hex(0), Root: r.IsDBNull(2) ? null : r.Hex(2), Name: r.Text(5)));
            var labels = sources.ToDictionary(r => r.Id,
                r => string.IsNullOrEmpty(r.Name) ? r.Id : r.Name, StringComparer.OrdinalIgnoreCase);
            // Unrestricted attribution awards one share per dependence root.
            // A root need not itself be a registered witness. Its label names
            // the registered family, without splitting or duplicating credit.
            foreach (var group in sources.Where(s => s.Root != null).GroupBy(s => s.Root!))
                labels.TryAdd(group.Key, string.Join(" / ", group.Select(s => labels[s.Id])
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
            return labels;
        }

        public T[] Read<T>(EntitySection section, IReadOnlyList<byte[]> keys, SectionMap<T> map,
            int limit = -1, int fanout = 0, int nodes = 0, IReadOnlyList<string?>? terms = null,
            string? language = null, short? minimum = null, short? maximum = null, long witnesses = 0)
        {
            nint h = Active();
            if (keys.Count == 0 && section is not (EntitySection.WitnessInventory or EntitySection.Leaderboard
                or EntitySection.WalkBranches)) return [];
            var strings = new nint[terms?.Count ?? 0];
            try
            {
                for (int i = 0; i < strings.Length; i++)
                {
                    string? value = terms![i];
                    if (value?.Contains('\0') == true) throw new ArgumentException("Embedded NUL in section criteria.");
                    strings[i] = Marshal.StringToCoTaskMemUTF8(value);
                }
                fixed (nint* criteria = strings)
                fixed (lp_id* ids = keys.Select(k => Hash128.FromBytes(k).ToNative()).ToArray())
                fixed (byte* lang = NativeStringArgument(language))
                {
                    SectionQuery request = new()
                    {
                        ids = ids, nids = keys.Count, terms = criteria, nterms = strings.Length, language = lang,
                        section = (int)section, limit = limit, fanout = fanout, nodes = nodes, witnesses = witnesses,
                        minimum = minimum.HasValue ? minimum.Value : int.MinValue,
                        maximum = maximum.HasValue ? maximum.Value : int.MinValue
                    };
                    return ReadProjection<SectionData, T>(h, "lp_engine_entity_section", "lp_engine_section_free",
                        &request, _snapshot, _ct, r => map(new SectionRow(r)));
                }
            }
            finally { foreach (nint p in strings) Marshal.FreeCoTaskMem(p); }
        }
    }

    private sealed class SnapshotConsumer(Action<string, Hash128> visit)
    {
        public ExceptionDispatchInfo? Failure;
        public void Run(string snapshot, Hash128 generation) => visit(snapshot, generation);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSnapshot(nint context, byte* snapshot, lp_id* generation)
    {
        var consumer = (SnapshotConsumer)GCHandle.FromIntPtr(context).Target!;
        try
        {
            consumer.Run(Marshal.PtrToStringUTF8((nint)snapshot) ??
                throw new InvalidDataException("Missing snapshot."), Hash128.FromNative(*generation));
            return 0;
        }
        catch (Exception ex) { consumer.Failure = ExceptionDispatchInfo.Capture(ex); return 1; }
    }

    internal static T VisitSnapshot<T>(nint handle, Func<EntitySnapshot, T> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        T result = default!;
        var consumer = new SnapshotConsumer((snapshot, generation) =>
        {
            var session = new EntitySnapshot(handle, snapshot, generation, ct);
            try { result = read(session); }
            finally { session.End(); }
        });
        var visit = (delegate* unmanaged[Cdecl]<nint, LpEngineAuthorityScope*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, delegate* unmanaged[Cdecl]<nint, byte*, lp_id*, int>,
            nint, byte*, nuint, int>)NativeLibrary.GetExport(Handle.Value, "lp_engine_visit_snapshot");
        byte* error = stackalloc byte[512];
        error[0] = 0;
        var token = GCHandle.Alloc(ct);
        var user = GCHandle.Alloc(consumer);
        try
        {
            int rc = visit(handle, null, &IsCancelled, GCHandle.ToIntPtr(token), &OnSnapshot,
                GCHandle.ToIntPtr(user), error, 512);
            ct.ThrowIfCancellationRequested();
            consumer.Failure?.Throw();
            if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            return result;
        }
        finally { user.Free(); token.Free(); }
    }
}
