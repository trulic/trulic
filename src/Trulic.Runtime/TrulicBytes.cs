using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Trulic.Runtime;

/// <summary>
/// A Trulic <c>Bytes</c> value: a small, immutable binary string — a digest, a
/// key, a salt, a signature, a token.
///
/// <para>The type closes aliasing in both directions. Every host array that
/// crosses in is COPIED (<see cref="From(byte[])"/>,
/// <see cref="From(ReadOnlySpan{byte})"/>), so a caller that keeps its array
/// and writes to it later cannot change a value already built. Every read
/// hands back either a read-only view (<see cref="AsSpan"/>,
/// <see cref="Memory"/>) or a fresh copy (<see cref="ToArray"/>). There is no
/// conversion to or from <c>byte[]</c>: a conversion out would defeat the
/// second half, and one in would make an aliasing construction implicit.</para>
///
/// <para>A read-only view is read-only against the TYPE SYSTEM.
/// <c>MemoryMarshal</c> and <c>Unsafe</c> reach the array behind either view,
/// and no runtime type can stop them. What stops them is the purity gate,
/// which bans both in the one host code a Trulic build compiles and checks —
/// an <c>extern</c> implementation. Host code outside that gate defeats the
/// guarantee deliberately, exactly as it defeats the generated nullable
/// annotations. ADR-0033 states the boundary.</para>
///
/// <para>Equality is by CONTENT, and there is no ordering — Trulic defines
/// none over <c>Bytes</c> (TRULIC2117). The value has no length cap; a domain
/// that needs one states it as an alias <c>check</c>.</para>
/// </summary>
public readonly struct TrulicBytes : IEquatable<TrulicBytes>, IFormattable
{
    private readonly ImmutableArray<byte> _bytes;

    // A `default(ImmutableArray<byte>)` throws on every member, so the empty
    // value is coalesced on read rather than depending on a constructor — the
    // same shape TrulicList uses for its backing list.
    private ImmutableArray<byte> Content => _bytes.IsDefault ? ImmutableArray<byte>.Empty : _bytes;

    private TrulicBytes(ImmutableArray<byte> bytes)
    {
        _bytes = bytes;
    }

    /// <summary>The empty byte string, which is also <c>default</c>.</summary>
    public static TrulicBytes Empty => default;

    /// <summary>
    /// The content of <paramref name="source"/> as a value. The array is
    /// copied, so a later write to it does not reach the value.
    /// </summary>
    public static TrulicBytes From(byte[] source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        return new(ImmutableArray.Create(source));
    }

    /// <summary>
    /// The content of <paramref name="source"/> as a value. The span is
    /// copied, so the memory behind it may change afterwards.
    /// </summary>
    public static TrulicBytes From(ReadOnlySpan<byte> source)
    {
        var builder = ImmutableArray.CreateBuilder<byte>(source.Length);
        for (var i = 0; i < source.Length; i++)
            builder.Add(source[i]);
        return new(builder.MoveToImmutable());
    }

    /// <summary>
    /// The bytes an even-length hexadecimal string spells. The compile target
    /// of <c>Bytes.FromHex("…")</c>, whose argument the analyzer has already
    /// checked (TRULIC2042).
    /// </summary>
    /// <exception cref="FormatException"><paramref name="hex"/> has an odd
    /// length or holds a character that is not a hexadecimal digit.</exception>
    public static TrulicBytes FromHex(string hex)
    {
        if (hex is null) throw new ArgumentNullException(nameof(hex));
        if (hex.Length % 2 != 0)
            throw new FormatException(
                $"A hexadecimal byte string has an even length; '{hex}' has {hex.Length} characters.");
        var builder = ImmutableArray.CreateBuilder<byte>(hex.Length / 2);
        for (var i = 0; i < hex.Length; i += 2)
            builder.Add((byte)((Nibble(hex, i) << 4) | Nibble(hex, i + 1)));
        return new(builder.MoveToImmutable());
    }

    /// <summary>
    /// The UTF-8 encoding of <paramref name="text"/>. The compile target of
    /// <c>Bytes.FromString("…")</c>.
    /// <para>
    /// The encoder is STRICT. The shared <see cref="Encoding.UTF8"/> replaces
    /// an unpaired surrogate with U+FFFD, which encodes a DIFFERENT string
    /// than the author wrote and reports nothing; the lexer accepts
    /// <c>"\uD800"</c>, so the source can reach here. This operation has no
    /// rejection channel (<c>String -> Bytes</c>), so a string UTF-8 cannot
    /// represent is a defect and throws, exactly as
    /// <c>Standard.Encoding.ToUtf8</c> decided for the same conversion.
    /// </para>
    /// </summary>
    /// <exception cref="EncoderFallbackException">
    /// <paramref name="text"/> holds an unpaired surrogate.
    /// </exception>
    public static TrulicBytes FromUtf8(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return From(StrictUtf8.GetBytes(text));
    }

    // Stateless and thread-safe, so one instance serves every call.
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The number of bytes the value holds.</summary>
    public int Length => Content.Length;

    /// <summary>
    /// Direct indexed access — the checked-throw path. Indices are Trulic
    /// <c>Integer</c> (64-bit); any index outside <c>[0, Length)</c> — beyond
    /// int range included — throws
    /// <see cref="ArgumentOutOfRangeException"/> (one failure, one exception
    /// type), matching <see cref="TrulicList{T}.this[long]"/>. An
    /// out-of-bounds index is a defect, never a domain outcome; use
    /// <see cref="Get"/> to handle the miss as a value.
    /// </summary>
    public byte this[long index] => Content[CheckIndex(index)];

    /// <summary>
    /// The byte at <paramref name="index"/> as a Trulic <c>Integer</c> in
    /// <c>[0, 255]</c>, or None when the index is outside <c>[0, Length)</c>.
    /// The same verb and the same failure mode as
    /// <see cref="TrulicList{T}.Get"/>.
    /// </summary>
    public Option<long> Get(long index) =>
        index >= 0 && index < Length
            ? Option.Some((long)Content[(int)index])
            : Option.None<long>();

    /// <summary>
    /// Whether the value holds <paramref name="value"/>. The parameter is a
    /// Trulic <c>Integer</c> so a byte and a wider count both bind at the one
    /// call the emitter writes; a number outside <c>[0, 255]</c> is in no byte
    /// string, so the answer is false rather than a defect.
    /// </summary>
    public bool Contains(long value) =>
        value >= 0 && value <= byte.MaxValue && Content.IndexOf((byte)value) >= 0;

    /// <summary>
    /// The first <paramref name="count"/> bytes. Total like the list
    /// intrinsic: a non-positive count gives the empty value, and a count past
    /// the length gives the whole value.
    /// </summary>
    public TrulicBytes Take(long count)
    {
        if (count <= 0) return Empty;
        if (count >= Length) return this;
        return new(ImmutableArray.Create(Content, 0, (int)count));
    }

    /// <summary>
    /// Everything after the first <paramref name="count"/> bytes. Total like
    /// the list intrinsic: a non-positive count keeps the whole value, and a
    /// count past the length gives the empty value.
    /// </summary>
    public TrulicBytes Drop(long count)
    {
        if (count <= 0) return this;
        if (count >= Length) return Empty;
        return new(ImmutableArray.Create(Content, (int)count, Length - (int)count));
    }

    /// <summary>The bytes in the opposite order.</summary>
    public TrulicBytes Reverse()
    {
        var content = Content;
        var builder = ImmutableArray.CreateBuilder<byte>(content.Length);
        for (var i = content.Length - 1; i >= 0; i--)
            builder.Add(content[i]);
        return new(builder.MoveToImmutable());
    }

    /// <summary>A read-only view of the content. It allocates nothing and
    /// grants no write.</summary>
    public ReadOnlySpan<byte> AsSpan() => Content.AsSpan();

    /// <summary>A read-only view of the content for an asynchronous host API,
    /// which cannot hold a <see cref="ReadOnlySpan{T}"/>.</summary>
    public ReadOnlyMemory<byte> Memory => Content.AsMemory();

    /// <summary>A fresh array holding the content. The caller owns it; a write
    /// to it does not reach the value.</summary>
    public byte[] ToArray() => Content.ToArray();

    public bool Equals(TrulicBytes other)
    {
        var left = Content;
        var right = other.Content;
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i]) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is TrulicBytes other && Equals(other);

    public override int GetHashCode()
    {
        var hash = 17;
        foreach (var b in Content)
            hash = (hash * 31) + b;
        return hash;
    }

    public static bool operator ==(TrulicBytes left, TrulicBytes right) => left.Equals(right);
    public static bool operator !=(TrulicBytes left, TrulicBytes right) => !left.Equals(right);

    /// <summary>
    /// The content as lowercase hexadecimal. A byte string that rendered as
    /// its type name made two different values read the same in a failing
    /// verify row, so every rendering of a <c>Bytes</c> reaches this.
    /// </summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, IFormatProvider? formatProvider) => Hex(Content);

    internal static string Hex(ImmutableArray<byte> bytes)
    {
        var chars = new char[bytes.Length * 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            chars[i * 2] = Digit(bytes[i] >> 4);
            chars[(i * 2) + 1] = Digit(bytes[i] & 0xF);
        }
        return new string(chars);
    }

    private static char Digit(int nibble) =>
        (char)(nibble < 10 ? '0' + nibble : 'a' + (nibble - 10));

    private int CheckIndex(long index)
    {
        if (index < 0 || index >= Length)
            throw new ArgumentOutOfRangeException(
                nameof(index),
                FormattableString.Invariant($"Index {index} is out of bounds for a byte string of length {Length}."));
        return (int)index;
    }

    private static int Nibble(string hex, int at)
    {
        var c = hex[at];
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        throw new FormatException(
            $"'{c}' at position {at} is not a hexadecimal digit.");
    }
}
