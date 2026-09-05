using System.Text;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// The immutability contract of <see cref="TrulicBytes"/>. A Trulic
/// <c>Bytes</c> is a VALUE, so no host array a caller keeps can change one
/// after construction, and no value hands a writable array back.
/// </summary>
public class TrulicBytesTests
{
    [Fact]
    public void Default_IsTheEmptyValue()
    {
        var value = default(TrulicBytes);
        Assert.Equal(0, value.Length);
        Assert.Equal(TrulicBytes.Empty, value);
        Assert.Equal("", value.ToString());
    }

    [Fact]
    public void From_CopiesTheSourceArray()
    {
        var source = new byte[] { 1, 2, 3 };
        var value = TrulicBytes.From(source);

        source[0] = 0xFF;

        Assert.Equal(TrulicBytes.From(new byte[] { 1, 2, 3 }), value);
    }

    [Fact]
    public void From_ASpan_CopiesTheSource()
    {
        var source = new byte[] { 1, 2, 3 };
        var value = TrulicBytes.From(source.AsSpan());

        source[2] = 0xFF;

        Assert.Equal(TrulicBytes.From(new byte[] { 1, 2, 3 }), value);
    }

    [Fact]
    public void ToArray_ReturnsACopy()
    {
        var value = TrulicBytes.From(new byte[] { 1, 2, 3 });

        var first = value.ToArray();
        first[0] = 0xFF;

        Assert.Equal(new byte[] { 1, 2, 3 }, value.ToArray());
    }

    [Fact]
    public void Equality_ComparesContent()
    {
        var left = TrulicBytes.From(new byte[] { 1, 2, 3 });
        var right = TrulicBytes.From(new byte[] { 1, 2, 3 });

        Assert.True(left == right);
        Assert.False(left != right);
        Assert.True(left.Equals(right));
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void Equality_SeparatesDifferentContent()
    {
        var left = TrulicBytes.From(new byte[] { 1, 2, 3 });
        var right = TrulicBytes.From(new byte[] { 1, 2, 4 });

        Assert.False(left == right);
        Assert.True(left != right);
    }

    [Fact]
    public void Equality_SeparatesDifferentLengths() =>
        Assert.NotEqual(
            TrulicBytes.From(new byte[] { 1, 2 }),
            TrulicBytes.From(new byte[] { 1, 2, 0 }));

    [Fact]
    public void ToString_IsLowercaseHex() =>
        Assert.Equal("00ff1a", TrulicBytes.From(new byte[] { 0x00, 0xFF, 0x1A }).ToString());

    [Fact]
    public void FromHex_ReadsTheLiteral() =>
        Assert.Equal(
            TrulicBytes.From(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }),
            TrulicBytes.FromHex("DEADBEEF"));

    [Fact]
    public void FromHex_RoundTripsThroughToString() =>
        Assert.Equal("deadbeef", TrulicBytes.FromHex("deadbeef").ToString());

    [Fact]
    public void FromUtf8_EncodesTheText() =>
        Assert.Equal(
            TrulicBytes.From(Encoding.UTF8.GetBytes("abc")),
            TrulicBytes.FromUtf8("abc"));

    /// <summary>
    /// A string UTF-8 cannot represent is a defect, not a value. The shared
    /// lenient encoder answers `efbfbd` here — the encoding of a string the
    /// author did not write — and says nothing, which is silent corruption on
    /// a conversion that has no rejection channel.
    /// <para>
    /// One `Fact` rather than a theory: xUnit serialises a theory's arguments,
    /// and an unpaired surrogate does not survive that round trip — it arrives
    /// as U+FFFD, a valid string the strict encoder accepts, so every cell
    /// would pass over a value this test is not about.
    /// </para>
    /// </summary>
    [Fact]
    public void FromUtf8_AnUnpairedSurrogate_IsADefect()
    {
        var high = ((char)0xD800).ToString();
        var low = ((char)0xDC00).ToString();

        Assert.Equal("efbfbd", TrulicBytes.From(Encoding.UTF8.GetBytes(high)).ToString());

        Assert.Throws<EncoderFallbackException>(() => TrulicBytes.FromUtf8(high));
        Assert.Throws<EncoderFallbackException>(() => TrulicBytes.FromUtf8(low));
        Assert.Throws<EncoderFallbackException>(() => TrulicBytes.FromUtf8("a" + high + "b"));

        Assert.Equal("f0908080", TrulicBytes.FromUtf8(high + low).ToString());
    }

    [Fact]
    public void Indexer_ReadsTheByte()
    {
        var value = TrulicBytes.From(new byte[] { 10, 20, 30 });
        Assert.Equal(10, value[0]);
        Assert.Equal(30, value[2]);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(3L)]
    [InlineData(long.MaxValue)]
    public void Indexer_OutOfRange_IsADefect(long index)
    {
        var value = TrulicBytes.From(new byte[] { 10, 20, 30 });
        Assert.Throws<ArgumentOutOfRangeException>(() => value[index]);
    }

    [Fact]
    public void Get_InRange_ReturnsSome() =>
        Assert.Equal(
            Option.Some<byte>(20),
            TrulicBytes.From(new byte[] { 10, 20, 30 }).Get(1));

    [Theory]
    [InlineData(-1L)]
    [InlineData(3L)]
    [InlineData(long.MaxValue)]
    public void Get_OutOfRange_ReturnsNone(long index) =>
        Assert.True(TrulicBytes.From(new byte[] { 10, 20, 30 }).Get(index).IsNone);

    [Fact]
    public void AsSpan_ReadsTheContent()
    {
        var value = TrulicBytes.From(new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, value.AsSpan().ToArray());
    }

    [Fact]
    public void Memory_ReadsTheContent()
    {
        var value = TrulicBytes.From(new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, value.Memory.ToArray());
    }

    [Fact]
    public void Take_KeepsThePrefix() =>
        Assert.Equal(
            TrulicBytes.From(new byte[] { 1, 2 }),
            TrulicBytes.From(new byte[] { 1, 2, 3 }).Take(2));

    [Theory]
    [InlineData(-1L)]
    [InlineData(0L)]
    public void Take_ANonPositiveCount_IsEmpty(long count) =>
        Assert.Equal(TrulicBytes.Empty, TrulicBytes.From(new byte[] { 1, 2, 3 }).Take(count));

    [Fact]
    public void Take_MoreThanTheLength_IsTheWholeValue() =>
        Assert.Equal(
            TrulicBytes.From(new byte[] { 1, 2, 3 }),
            TrulicBytes.From(new byte[] { 1, 2, 3 }).Take(long.MaxValue));

    [Fact]
    public void Drop_RemovesThePrefix() =>
        Assert.Equal(
            TrulicBytes.From(new byte[] { 3 }),
            TrulicBytes.From(new byte[] { 1, 2, 3 }).Drop(2));

    [Theory]
    [InlineData(-1L)]
    [InlineData(0L)]
    public void Drop_ANonPositiveCount_KeepsEverything(long count) =>
        Assert.Equal(
            TrulicBytes.From(new byte[] { 1, 2, 3 }),
            TrulicBytes.From(new byte[] { 1, 2, 3 }).Drop(count));

    [Fact]
    public void Drop_MoreThanTheLength_IsEmpty() =>
        Assert.Equal(
            TrulicBytes.Empty,
            TrulicBytes.From(new byte[] { 1, 2, 3 }).Drop(long.MaxValue));

    [Fact]
    public void Reverse_ReversesTheContent() =>
        Assert.Equal(
            TrulicBytes.From(new byte[] { 3, 2, 1 }),
            TrulicBytes.From(new byte[] { 1, 2, 3 }).Reverse());

    [Fact]
    public void Contains_AnswersByContent()
    {
        var value = TrulicBytes.From(new byte[] { 1, 2, 3 });
        Assert.True(value.Contains(2));
        Assert.False(value.Contains(9));
    }

    /// <summary>
    /// The parameter is a Trulic <c>Integer</c>, so a number outside a byte
    /// reaches it — <c>d.contains(300)</c> compiles. It is in no byte string,
    /// so the answer is false rather than the value <c>300</c> narrows to.
    /// </summary>
    [Theory]
    [InlineData(-1L)]
    [InlineData(256L)]
    [InlineData(300L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void Contains_ANumberOutsideAByte_IsFalse(long value) =>
        Assert.False(TrulicBytes.From(new byte[] { 0x2C, 0x00, 0xFF }).Contains(value));

    [Fact]
    public void ToString_WithAFormat_IsTheSameHex() =>
        Assert.Equal(
            "00ff",
            TrulicBytes.From(new byte[] { 0x00, 0xFF })
                .ToString("G", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The type carries no conversion to or from <c>byte[]</c>: a conversion
    /// out would hand a caller a writable view of the value, and one in would
    /// make an aliasing construction implicit. Both directions close here.
    /// </summary>
    [Fact]
    public void TheType_DeclaresNoArrayConversion()
    {
        var conversions = typeof(TrulicBytes)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.Name is "op_Implicit" or "op_Explicit")
            .Where(m => m.ReturnType == typeof(byte[])
                || m.GetParameters().Any(p => p.ParameterType == typeof(byte[])))
            .ToList();

        Assert.Empty(conversions);
    }

    /// <summary>Bytes carries no ordering (TRULIC2117), so the type declares
    /// none the host could reach around the language for.</summary>
    [Fact]
    public void TheType_DeclaresNoOrdering()
    {
        Assert.DoesNotContain(
            typeof(TrulicBytes).GetInterfaces(),
            i => i == typeof(IComparable<TrulicBytes>) || i == typeof(IComparable));

        var orderingOperators = typeof(TrulicBytes)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.Name is "op_LessThan" or "op_GreaterThan"
                or "op_LessThanOrEqual" or "op_GreaterThanOrEqual")
            .ToList();

        Assert.Empty(orderingOperators);
    }
}
