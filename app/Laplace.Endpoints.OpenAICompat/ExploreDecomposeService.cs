using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

// The geometric anchor of a surface, computed in-process by TextDecomposer and
// HashComposer over the T0 perfcache with no database read. Content determines the
// id, coordinate, and realized curve, so an id that was never witnessed still has
// them; structural.explore_anchor_neighbors takes them as bound parameters.
internal sealed record ExploreAnchor(
    string WordIdHex,
    double Cx, double Cy, double Cz, double Cm,
    string? TrajectoryWkt,
    IReadOnlyList<DecomposeNodeRow> Decomposition);

// A candidate surface whose content id exists in the substrate.
internal sealed record WitnessedWord(string Surface, string IdHex, long Witnesses);

internal sealed record GeometricTrace(
    Hash128 RootId,
    string RootIdHex,
    double X,
    double Y,
    double Z,
    double M,
    double Radius,
    double[] Trajectory,
    HashSet<Hash128> WordIds,
    double WordWeightSum,
    int Constituents);

internal sealed class ExploreDecomposeService
{
    private readonly object _unicodeCloudGate = new();
    private string? _unicodeCloudReceipt;
    private byte[]? _unicodeCloudPositions;

    public DecomposeResponse Decompose(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        EnsurePerfcache();

        using var tree = TextDecomposer.Run(text);
        unsafe { HashComposer.Run(tree, &PerfcacheResolver); }

        var utf8 = Encoding.UTF8.GetBytes(text);
        var root = tree.GetNode(tree.NaturalUnitIndex());
        var nodes = EmittedDecomposition(tree, utf8);

        return new DecomposeResponse(
            Text: text,
            RootIdHex: Convert.ToHexStringLower(root.Id.ToBytes()),
            NaturalUnitOrdinal: tree.NaturalUnitIndex(),
            Nodes: nodes);
    }

    public (IReadOnlyList<string> VariantRootIdsHex, IReadOnlyList<string> MemberIdsHex) ExpandBrowseVariants(string query)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        var lower = query.ToLowerInvariant();
        var upper = query.ToUpperInvariant();
        var title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(lower);

        List<string> roots = new();
        List<string> members = new();
        HashSet<string> seenText = new(StringComparer.Ordinal) { query };
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenMembers = new(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in new[] { lower, upper, title })
        {
            if (string.IsNullOrWhiteSpace(candidate) || !seenText.Add(candidate))
                continue;

            var decomposed = Decompose(candidate);
            if (seenRoots.Add(decomposed.RootIdHex))
                roots.Add(decomposed.RootIdHex);

            foreach (var node in decomposed.Nodes)
            {
                if (node.Tier >= 1 && seenMembers.Add(node.IdHex))
                    members.Add(node.IdHex);
            }
        }

        return (roots, members);
    }

    public UnicodeCloudResponse UnicodeCloud()
    {
        EnsurePerfcache();
        int count = CodepointPerfcache.Count;
        return new UnicodeCloudResponse(
            count,
            CodepointPerfcache.ReceiptHex,
            "laplace.t0-unicode-cloud/f32xyz-two-lanes/v2",
            checked(count * 3 * sizeof(float) * 2));
    }

    public byte[] UnicodeCloudPositions()
    {
        EnsurePerfcache();
        string receipt = CodepointPerfcache.ReceiptHex;
        lock (_unicodeCloudGate)
        {
            if (_unicodeCloudPositions is not null
                && string.Equals(_unicodeCloudReceipt, receipt, StringComparison.Ordinal))
                return _unicodeCloudPositions;

            var records = CodepointPerfcache.Records;
            var payload = new byte[checked(records.Length * 3 * sizeof(float) * 2)];
            Span<float> values = MemoryMarshal.Cast<byte, float>(payload.AsSpan());
            const ulong Mask43 = (1UL << 43) - 1, Mask42 = (1UL << 42) - 1;
            const double Scale43 = 2.0 / (1UL << 43), Scale42 = 2.0 / (1UL << 42);
            for (var i = 0; i < records.Length; i++)
            {
                ref readonly var r = ref records[i];
                int p = i * 3;
                values[p] = (float)r.CoordX;
                values[p+1] = (float)r.CoordY;
                values[p+2] = (float)r.CoordZ;

                // Canonical lp_id_to_xyz bit-packing: 128-bit little-endian BLAKE3 ID
                // split into 43-bit X, 43-bit Y, and 42-bit Z mantissa slices.
                ulong low64 = r.Hash.Hi, high64 = r.Hash.Lo;
                ulong part0 = low64 & Mask43;
                ulong part1 = ((low64 >> 43) | (high64 << 21)) & Mask43;
                ulong part2 = (high64 >> 22) & Mask42;
                int h = records.Length * 3 + p;
                values[h] = (float)(part0 * Scale43 - 1.0);
                values[h+1] = (float)(part1 * Scale43 - 1.0);
                values[h+2] = (float)(part2 * Scale42 - 1.0);
            }

            _unicodeCloudReceipt = receipt;
            _unicodeCloudPositions = payload;
            return payload;
        }
    }

    public UnicodePointResponse UnicodePoint(uint codepoint)
    {
        EnsurePerfcache();
        ref readonly var r = ref CodepointPerfcache.LookupCodepoint(codepoint);
        string display = Rune.IsValid((int)codepoint) ? new Rune((int)codepoint).ToString() : string.Empty;
        double radius = Math.Sqrt(r.CoordX*r.CoordX+r.CoordY*r.CoordY+r.CoordZ*r.CoordZ+r.CoordM*r.CoordM);
        var flags = NativeTextDecomposition.InspectCodepointFlags(codepoint);
        return new UnicodePointResponse(codepoint, display, Convert.ToHexStringLower(r.Hash.ToBytes()),
            r.UcaOrder, r.CoordX, r.CoordY, r.CoordZ, r.CoordM, radius,
            Convert.ToHexStringLower(r.Hilbert.ToByteArray()), r.Flags,
            flags.GeneralCategory, flags.Script, flags.FlagsHex);
    }

    /// <summary>
    /// Storage proof for a text surface, computed without the database by the same
    /// TextDecomposer and HashComposer kernels that compute identity, 4-D placement, and
    /// Hilbert locality, and the same flagged-RLE builder that emits the 212-bit-per-vertex
    /// GeometryZM carrier Content witnessing writes.
    ///
    /// Packed vertices carry child identity, not position. Realized vertices are the
    /// immediate children's 4-D coordinates.
    /// </summary>
    public StorageProofResponse StorageProof(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        EnsurePerfcache();

        using var tree = TextDecomposer.Run(text);
        unsafe { HashComposer.Run(tree, &PerfcacheResolver); }

        var utf8 = Encoding.UTF8.GetBytes(text);
        var naturalUnit = tree.NaturalUnitIndex();
        var root = tree.GetNode(naturalUnit);

        var emitted = new List<uint>(tree.NodeCount);
        var emittedSet = new HashSet<uint>();
        for (uint i = 0; i < tree.NodeCount; i++)
        {
            var node = tree.GetNode(i);
            if (node.Tier != 0 && !tree.ShouldEmitCompositional(i)) continue;
            emitted.Add(i);
            emittedSet.Add(i);
        }

        string Label(TierNodeView node) =>
            Encoding.UTF8.GetString(utf8, (int)node.TextRangeOff, (int)node.TextRangeLen);

        uint? EmittedParent(TierNodeView node)
        {
            var parent = node.ParentIdx;
            while (parent != TierTree.Invalid)
            {
                if (emittedSet.Contains(parent)) return parent;
                parent = tree.GetNode(parent).ParentIdx;
            }
            return null;
        }

        var rows = new List<StorageProofNodeRow>(emitted.Count);
        foreach (var index in emitted)
        {
            var node = tree.GetNode(index);
            double x, y, z, m;
            unsafe
            {
                x = node.Coord[0];
                y = node.Coord[1];
                z = node.Coord[2];
                m = node.Coord[3];
            }

            var packed = new List<StorageProofPackedVertexRow>();
            var realized = new List<StorageProofRealizedVertexRow>();

            if (node.Tier != 0 && node.ChildCount > 0)
            {
                var children = new List<(TierNodeView Node, string Label)>((int)node.ChildCount);
                for (uint ci = 0; ci < node.ChildCount; ci++)
                {
                    var childIndex = tree.CollapseIndex(node.FirstChildIdx + ci);
                    var child = tree.GetNode(childIndex);
                    var childLabel = Label(child);
                    children.Add((child, childLabel));

                    double cx, cy, cz, cm;
                    unsafe
                    {
                        cx = child.Coord[0];
                        cy = child.Coord[1];
                        cz = child.Coord[2];
                        cm = child.Coord[3];
                    }
                    realized.Add(new StorageProofRealizedVertexRow(
                        Ordinal: checked((int)ci + 1),
                        ChildIdHex: Convert.ToHexStringLower(child.Id.ToBytes()),
                        ChildLabel: childLabel,
                        ChildTier: child.Tier,
                        X: cx, Y: cy, Z: cz, M: cm,
                        Radius: Math.Sqrt(cx * cx + cy * cy + cz * cz + cm * cm)));
                }

                packed.AddRange(NativePackedVertices(children));
            }

            uint? ducetRank = null;
            if (node.Tier == 0)
            {
                if (!CodepointPerfcache.TryLookupCodepoint(node.Atom, out var atom))
                    throw new InvalidOperationException(
                        $"Tier-0 atom U+{node.Atom:X} is outside the published perfcache ROM.");
                if (node.Id != atom.Hash
                    || x != atom.CoordX || y != atom.CoordY
                    || z != atom.CoordZ || m != atom.CoordM
                    || node.Hilbert.CompareToBytewise(atom.Hilbert) != 0)
                    throw new InvalidOperationException(
                        $"Tier-0 node U+{node.Atom:X} diverged from the published perfcache ROM.");

                ducetRank = atom.UcaOrder;
            }

            rows.Add(new StorageProofNodeRow(
                Ordinal: index,
                ParentOrdinal: EmittedParent(node),
                IdHex: Convert.ToHexStringLower(node.Id.ToBytes()),
                Label: Label(node),
                Tier: node.Tier,
                Atom: node.Tier == 0 ? node.Atom : null,
                DucetRank: ducetRank,
                TextOffset: checked((int)node.TextRangeOff),
                TextLength: checked((int)node.TextRangeLen),
                X: x, Y: y, Z: z, M: m,
                Radius: Math.Sqrt(x * x + y * y + z * z + m * m),
                HilbertHex: Convert.ToHexStringLower(node.Hilbert.ToByteArray()),
                PackedVertices: packed,
                RealizedVertices: realized));
        }

        var invariantRows = new List<StorageProofInvariantRow>();
        var maxRadius = rows.Count == 0 ? 0.0 : rows.Max(static row => row.Radius);
        var tier0Rows = rows.Where(static row => row.Tier == 0).ToArray();
        var maxTier0RadiusError = tier0Rows.Length == 0
            ? 0.0
            : tier0Rows.Max(static row => Math.Abs(row.Radius - 1.0));

        bool trajectoryRoundTrip = true;
        int packedVertexCount = 0;
        int realizedVertexCount = 0;
        foreach (var row in rows)
        {
            packedVertexCount += row.PackedVertices.Count;
            realizedVertexCount += row.RealizedVertices.Count;
            if (row.PackedVertices.Count == 0) continue;

            var expanded = new List<string>();
            foreach (var vertex in row.PackedVertices)
                for (var repeat = 0; repeat < vertex.RunLength; repeat++)
                    expanded.Add(vertex.ChildIdHex);

            var realizedIds = row.RealizedVertices.Select(static vertex => vertex.ChildIdHex).ToArray();
            if (!expanded.SequenceEqual(realizedIds, StringComparer.Ordinal))
            {
                trajectoryRoundTrip = false;
                break;
            }
        }

        bool merkleRecomposition = true;
        int recomposedNodes = 0;
        Span<double> recomposedCoord = stackalloc double[4];
        foreach (var row in rows)
        {
            if (row.RealizedVertices.Count == 0) continue;
            var childIds = new Hash128[row.RealizedVertices.Count];
            var childCoords = new double[row.RealizedVertices.Count * 4];
            for (var i = 0; i < row.RealizedVertices.Count; i++)
            {
                var vertex = row.RealizedVertices[i];
                childIds[i] = Hash128.FromBytes(Convert.FromHexString(vertex.ChildIdHex));
                childCoords[i * 4] = vertex.X;
                childCoords[i * 4 + 1] = vertex.Y;
                childCoords[i * 4 + 2] = vertex.Z;
                childCoords[i * 4 + 3] = vertex.M;
            }

            var recomposed = HashComposer.ComposeNode(row.Tier, childIds, childCoords, recomposedCoord);
            recomposedNodes++;
            if (!Convert.ToHexStringLower(recomposed.Id.ToBytes()).Equals(row.IdHex, StringComparison.Ordinal)
                || recomposedCoord[0] != row.X || recomposedCoord[1] != row.Y
                || recomposedCoord[2] != row.Z || recomposedCoord[3] != row.M
                || !Convert.ToHexStringLower(recomposed.Hilbert.ToByteArray()).Equals(row.HilbertHex, StringComparison.Ordinal))
            {
                merkleRecomposition = false;
                break;
            }
        }

        invariantRows.Add(new StorageProofInvariantRow(
            "bounded_closure", "All emitted physicalities remain in the closed unit 4-ball",
            maxRadius <= 1.0 + 1e-12, $"max r4 = {maxRadius:R}"));
        invariantRows.Add(new StorageProofInvariantRow(
            "tier0_shell", "Observed Tier-0 atoms are on the S3 boundary",
            maxTier0RadiusError <= 1e-12,
            $"{tier0Rows.Length} leaves; max |r4-1| = {maxTier0RadiusError:R}"));
        invariantRows.Add(new StorageProofInvariantRow(
            "tier0_rom", "Observed Tier-0 identity, coordinate and Hilbert state equals the published ROM",
            true, $"{tier0Rows.Length} leaves checked byte/value-exact during proof construction"));
        invariantRows.Add(new StorageProofInvariantRow(
            "merkle_recomposition", "Ordered children deterministically recompose the emitted identity, centroid and Hilbert address",
            merkleRecomposition, $"{recomposedNodes} compositional nodes recomposed through HashComposer"));
        invariantRows.Add(new StorageProofInvariantRow(
            "trajectory_roundtrip", "Packed RLE constituent manifest expands to the realized child identity sequence",
            trajectoryRoundTrip,
            $"{packedVertexCount} packed vertices -> {realizedVertexCount} realized ordered vertices"));

        return new StorageProofResponse(
            Text: text,
            RootIdHex: Convert.ToHexStringLower(root.Id.ToBytes()),
            NaturalUnitOrdinal: naturalUnit,
            AtomWindow: UnicodeSeed.CodepointCount,
            PerfcacheReceiptHex: CodepointPerfcache.ReceiptHex,
            DatabasePerfcacheReceiptHex: null,
            DatabasePerfcacheError: null,
            PerfcacheAligned: null,
            Invariants: invariantRows,
            Nodes: rows);
    }

        // The anchor: the natural unit's centroid coordinate, the realized curve as
        // LINESTRING ZM over tier-1 child coordinates (tier 0 when tier 1 has fewer than
        // two points), and the emitted decomposition. The curve is the Fréchet operand,
        // not the packed trajectory manifest; it is null below two points, leaving only
        // the geodesic arm.
        public ExploreAnchor ComputeAnchor(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        EnsurePerfcache();

        using var tree = TextDecomposer.Run(text);
        unsafe { HashComposer.Run(tree, &PerfcacheResolver); }

        var utf8 = Encoding.UTF8.GetBytes(text);
        var unitIdx = tree.NaturalUnitIndex();
        var unit = tree.GetNode(unitIdx);

        double cx, cy, cz, cm;
        unsafe { cx = unit.Coord[0]; cy = unit.Coord[1]; cz = unit.Coord[2]; cm = unit.Coord[3]; }

        var decomposition = EmittedDecomposition(tree, utf8);

        var wkt = BuildTrajectoryWkt(tree, tier: 1) ?? BuildTrajectoryWkt(tree, tier: 0);

        return new ExploreAnchor(
            WordIdHex: Convert.ToHexStringLower(unit.Id.ToBytes()),
            Cx: cx, Cy: cy, Cz: cz, Cm: cm,
            TrajectoryWkt: wkt,
            Decomposition: decomposition);
    }

    public GeometricTrace ComputeTrace(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        EnsurePerfcache();

        var t = NativeTextDecomposition.ComputeTrace(text);
        return new GeometricTrace(
            RootId: t.RootId,
            RootIdHex: t.RootIdHex,
            X: t.Cx, Y: t.Cy, Z: t.Cz, M: t.Cm,
            Radius: t.Radius,
            Trajectory: t.Trajectory,
            WordIds: t.WordIds.ToHashSet(),
            WordWeightSum: t.WordCounts.Values.Sum(),
            Constituents: Math.Max(1, t.Trajectory.Length / 4));
    }

    private static IReadOnlyList<DecomposeNodeRow> EmittedDecomposition(
        TierTree tree, byte[] utf8)
    {
        var rows = new List<DecomposeNodeRow>(tree.NodeCount);
        for (uint i = 0; i < tree.NodeCount; i++)
        {
            var n = tree.GetNode(i);
            // A one-child composition is its child, so only nodes the content spine
            // emits as compositions are listed.
            if (n.Tier != 0 && !tree.ShouldEmitCompositional(i)) continue;
            rows.Add(new DecomposeNodeRow(
                Ordinal: i,
                IdHex: Convert.ToHexStringLower(n.Id.ToBytes()),
                Label: Encoding.UTF8.GetString(utf8, (int)n.TextRangeOff, (int)n.TextRangeLen),
                Tier: n.Tier,
                TextOffset: (int)n.TextRangeOff,
                TextLength: (int)n.TextRangeLen));
        }
        return rows;
    }

    private static string? BuildTrajectoryWkt(TierTree tree, byte tier)
    {
        var pts = new List<(uint Off, double X, double Y, double Z, double W)>();
        for (uint i = 0; i < tree.NodeCount; i++)
        {
            var n = tree.GetNode(i);
            if (n.Tier != tier) continue;
            double x, y, z, w;
            unsafe { x = n.Coord[0]; y = n.Coord[1]; z = n.Coord[2]; w = n.Coord[3]; }
            pts.Add((n.TextRangeOff, x, y, z, w));
        }
        if (pts.Count < 2) return null;
        pts.Sort((a, b) => a.Off.CompareTo(b.Off));

        var sb = new StringBuilder("LINESTRING ZM (");
        for (var i = 0; i < pts.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            var p = pts[i];
            sb.Append(p.X.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
              .Append(p.Y.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
              .Append(p.Z.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
              .Append(p.W.ToString("R", CultureInfo.InvariantCulture));
        }
        sb.Append(')');
        return sb.ToString();
    }

    private static void EnsurePerfcache()
    {
        // The shared process-wide load: it waits for publication and reuses one
        // mapping with every other reader in the process.
        CodepointPerfcache.LoadDefault();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int PerfcacheResolver(
        uint atom, IntPtr userData, Hash128* outId, double* outCoord, Hilbert128* outHb)
    {
        if (!CodepointPerfcache.TryLookupCodepoint(atom, out var r)) return -1;
        *outId = r.Hash;
        outCoord[0] = r.CoordX;
        outCoord[1] = r.CoordY;
        outCoord[2] = r.CoordZ;
        outCoord[3] = r.CoordM;
        *outHb = r.Hilbert;
        return 0;
    }

    /// <summary>
    /// The node's constituent path exactly as ingestion stores it: Laplace-Native writes the EWKB (lp_ewkb_path) and
    /// reads its vertices back (lp_path_vertices), so every carrier double and every M field shown is the canonical
    /// layout (ID in the X/Y/Z mantissas, M = run30 | said3 | outcome2 | position18), never a managed re-packing.
    /// </summary>
    private static unsafe List<StorageProofPackedVertexRow> NativePackedVertices(
        IReadOnlyList<(TierNodeView Node, string Label)> children)
    {
        var ids = new Laplace.Native.lp_id[children.Count];
        for (int i = 0; i < children.Count; i++) ids[i] = children[i].Node.Id.ToNative();
        var labels = new Dictionary<Hash128, (string Label, byte Tier)>();
        foreach (var child in children) labels.TryAdd(child.Node.Id, (child.Label, child.Node.Tier));

        fixed (Laplace.Native.lp_id* idp = ids)
        {
            nuint need = Laplace.Native.LaplaceNative.lp_ewkb_path(idp, (nuint)ids.Length, null, 0);
            if (need == 0) throw new InvalidOperationException("Laplace-Native wrote no path for the node's constituents.");
            var ewkb = new byte[(int)need];
            fixed (byte* ep = ewkb)
            {
                if (Laplace.Native.LaplaceNative.lp_ewkb_path(idp, (nuint)ids.Length, ep, need) != need)
                    throw new InvalidOperationException("Laplace-Native path size changed between sizing and writing.");
                byte* raw;
                nuint nv = Laplace.Native.LaplaceNative.lp_ewkb_vertices(ep, need, &raw);
                if (nv == 0) throw new InvalidOperationException("Laplace-Native could not read back the path it wrote.");
                var vertices = new Laplace.Native.lp_vertex[(int)nv];
                fixed (Laplace.Native.lp_vertex* vp = vertices)
                {
                    if (Laplace.Native.LaplaceNative.lp_path_vertices(ep, need, vp, nv) != nv)
                        throw new InvalidOperationException("Laplace-Native vertex decode disagrees with the path's vertex count.");
                }

                var rows = new List<StorageProofPackedVertexRow>((int)nv);
                int ordinal = 1;
                for (int v = 0; v < (int)nv; v++)
                {
                    double* xyzm = (double*)(raw + v * 32);
                    var vertex = vertices[v];
                    var id = Hash128.FromNative(vertex.id);
                    if (!labels.TryGetValue(id, out var child))
                        throw new InvalidOperationException("Laplace-Native path holds a vertex that is no constituent of the node.");
                    rows.Add(new StorageProofPackedVertexRow(
                        Vertex: v + 1,
                        LogicalOrdinal: ordinal,
                        X: xyzm[0], Y: xyzm[1], Z: xyzm[2], M: xyzm[3],
                        ChildIdHex: Convert.ToHexStringLower(id.ToBytes()),
                        ChildLabel: child.Label,
                        ChildTier: child.Tier,
                        RunLength: checked((int)vertex.run),
                        Said: (int)vertex.said,
                        Outcome: (int)vertex.outcome,
                        Position: (int)vertex.position,
                        Spare: vertex.spare));
                    ordinal += checked((int)vertex.run);
                }
                if (ordinal - 1 != children.Count)
                    throw new InvalidOperationException("Laplace-Native path runs do not expand to the node's constituents.");
                return rows;
            }
        }
    }
}
