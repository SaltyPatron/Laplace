using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FormInput
    {
        public int Offset, Length;
        public long Witnesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FormMatch
    {
        public int Ordinal, Edits;
        public long Witnesses;
        public double Frechet;
        public ulong HilbertGap;
        public int BreakEdits;
    }

    public static FormMatch[] RankForms(string reference, IReadOnlyList<(string Surface, long Witnesses)> candidates)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        if (candidates.Count == 0) return [];
        var rank = (delegate* unmanaged[Cdecl]<lp_coord*, uint*, int, FormInput*, int, FormMatch*, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_rank_forms");
        var inputs = new FormInput[checked(1 + candidates.Count)];
        int capacity = reference.Length;
        foreach (var candidate in candidates) capacity = checked(capacity + candidate.Surface.Length);
        var coords = new lp_coord[capacity];
        var flags = new uint[capacity];
        var result = new FormMatch[candidates.Count];
        int size = 0;
        lock (LaplaceCoreGate.Native)
        {
            CodepointPerfcache.RequireBreakProperties();
            for (int i = 0; i < inputs.Length; i++)
            {
                var surface = i == 0 ? reference : candidates[i-1].Surface;
                ArgumentException.ThrowIfNullOrEmpty(surface);
                int start = size;
                foreach (var rune in surface.EnumerateRunes())
                {
                    uint cp = (uint)rune.Value;
                    ref readonly var p = ref CodepointPerfcache.LookupScalar(cp);
                    lp_coord c = default;
                    c.m[0] = p.FixedX; c.m[1] = p.FixedY; c.m[2] = p.FixedZ; c.m[3] = p.FixedM;
                    coords[size] = c;
                    flags[size++] = CodepointPerfcache.GetFlagsWord(cp);
                }
                inputs[i] = new() { Offset = start, Length = size-start, Witnesses = i == 0 ? 0 : candidates[i-1].Witnesses };
            }
        }
        fixed (lp_coord* p = coords)
        fixed (uint* f = flags)
        fixed (FormInput* input = inputs)
        fixed (FormMatch* output = result)
        {
            int count = rank(p, f, size, input, inputs.Length, output);
            if ((uint)count > result.Length) throw new InvalidDataException("Invalid native form ranking.");
            return result[..count];
        }
    }
}
