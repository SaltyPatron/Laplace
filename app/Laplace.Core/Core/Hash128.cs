using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Laplace.Native;

namespace Laplace.Engine.Core;

[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 16)]
public readonly record struct Hash128(ulong Hi, ulong Lo)
{
    public static readonly Hash128 Zero = new(0, 0);

    /// <summary>Canonical Native UAX #29 tree identity over <c>tier0.bin</c> via <c>lp_text_id</c>.</summary>
    public static Hash128 Text(string text) => NativeTextIdentity.OfText(text);

    /// <summary>Tier-0 single codepoint identity via <c>lp_id_codepoint</c>.</summary>
    public static unsafe Hash128 Codepoint(uint codepoint)
    {
        lp_id id;
        LaplaceNative.lp_id_codepoint(codepoint, &id);
        return FromNative(id);
    }

    /// <summary>Flat codepoints composition identity for UTF-8 bytes via <c>lp_id_codepoints_utf8</c>.</summary>
    public static unsafe bool TryCodepointsUtf8(ReadOnlySpan<byte> utf8, out Hash128 id)
    {
        if (utf8.IsEmpty)
        {
            id = Zero;
            return false;
        }
        fixed (byte* p = utf8)
        {
            lp_id native;
            if (!LaplaceNative.lp_id_codepoints_utf8(p, (nuint)utf8.Length, &native))
            {
                id = Zero;
                return false;
            }
            id = FromNative(native);
            return true;
        }
    }

    /// <summary>Universal Merkle child-sequence identity via <c>lp_id_compose</c> (n==1 collapses to child[0]).</summary>
    public static unsafe Hash128 Merkle(byte tier, ReadOnlySpan<Hash128> children)
    {
        _ = tier; // Tier is never part of canonical content identity.
        if (children.IsEmpty)
            return Blake3(ReadOnlySpan<byte>.Empty);
        if (children.Length == 1)
            return children[0];

        lp_id result;
        fixed (Hash128* p = children)
        {
            LaplaceNative.lp_id_compose((lp_id*)p, (nuint)children.Length, &result);
        }
        return FromNative(result);
    }

    public unsafe lp_id ToNative()
    {
        lp_id id = default;
        WriteBytes(new Span<byte>(id.b, 16));
        return id;
    }

    public static unsafe Hash128 FromNative(in lp_id id)
    {
        lp_id copy = id;
        return FromBytes(new ReadOnlySpan<byte>(copy.b, 16));
    }

    /// <summary>
    /// BLAKE3-128 cryptographic digest for arbitrary byte payloads (cartridges, fingerprints, raw blobs).
    /// Text and Merkle composition MUST use <see cref="Text"/>, <see cref="Codepoint"/>, or <see cref="Merkle"/>.
    /// </summary>
    public static unsafe Hash128 Blake3(ReadOnlySpan<byte> data)
    {
        lp_id digest;
        fixed (byte* bytes = data)
        {
            if (!LaplaceNative.lp_blake3_128(bytes, (nuint)data.Length, &digest))
                throw new InvalidOperationException("Native BLAKE3-128 rejected the input.");
        }
        return FromNative(digest);
    }

    /// <summary>
    /// memcmp of the 16-byte host layout — same order as <c>lp_id_cmp</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareToBytewise(Hash128 other)
    {
        int c = BinaryPrimitives.ReverseEndianness(Hi)
            .CompareTo(BinaryPrimitives.ReverseEndianness(other.Hi));
        if (c != 0) return c;
        return BinaryPrimitives.ReverseEndianness(Lo)
            .CompareTo(BinaryPrimitives.ReverseEndianness(other.Lo));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool EqualsBytewise(Hash128 other) => Hi == other.Hi && Lo == other.Lo;

    public byte[] ToBytes()
    {
        var b = new byte[16];
        WriteBytes(b);
        return b;
    }

    public static Hash128 FromBytes(ReadOnlySpan<byte> src)
    {
        if (src.Length < 16) throw new ArgumentException("src must hold 16 bytes", nameof(src));
        return MemoryMarshal.Read<Hash128>(src);
    }

    public static bool TryParseHex(string? hex, out Hash128 id)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 32)
        {
            id = Zero;
            return false;
        }
        Span<byte> bytes = stackalloc byte[16];
        if (Convert.FromHexString(hex, bytes, out _, out _) != System.Buffers.OperationStatus.Done)
        {
            id = Zero;
            return false;
        }
        id = FromBytes(bytes);
        return true;
    }

    public static Hash128 ParseHex(string hex) =>
        TryParseHex(hex, out var id)
            ? id
            : throw new FormatException($"Expected 32-character hexadecimal BLAKE3-128 id, got '{hex}'.");

    public void WriteBytes(Span<byte> dest)
    {
        if (dest.Length < 16) throw new ArgumentException("dest must hold 16 bytes", nameof(dest));
        unsafe
        {
            Hash128 self = this;
            new ReadOnlySpan<byte>(&self, 16).CopyTo(dest);
        }
    }

    public string ToHex()
    {
        Span<byte> b = stackalloc byte[16];
        WriteBytes(b);
        return Convert.ToHexStringLower(b);
    }
}
