using System.Text;
using Trulic.Compiler.Analysis;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Cross-checks <see cref="LogicHasher.XxHash64(byte[])"/> — hand-rolled in
/// <c>Trulic.Compiler</c> so the source-generator analyzer package needs no
/// native hashing dependency — against the canonical
/// <see cref="System.IO.Hashing.XxHash64"/>. This is the contract that the
/// source-generator-stamped Logic Hash and any runtime recomputation agree
/// with the standard algorithm bit-for-bit.
/// </summary>
public class LogicHasherCanonicalTests
{
    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("abc")]
    [InlineData("message digest")]
    [InlineData("the quick brown fox jumps over the lazy dog")]
    [InlineData("0123456789012345678901234567890123456789")]
    public void XxHash64_MatchesSystemIoHashing(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var expected = System.IO.Hashing.XxHash64.HashToUInt64(data);
        Assert.Equal(expected, LogicHasher.XxHash64(data));
    }

    [Fact]
    public void XxHash64_MatchesSystemIoHashing_AcrossAllResidueLengths()
    {
        // Exercise every tail path (8-byte, 4-byte, single-byte residues) and
        // the >= 32-byte main loop by sweeping lengths 0..80.
        for (int len = 0; len <= 80; len++)
        {
            var data = new byte[len];
            for (int i = 0; i < len; i++) data[i] = (byte)((i * 31 + 7) & 0xFF);
            var expected = System.IO.Hashing.XxHash64.HashToUInt64(data);
            Assert.Equal(expected, LogicHasher.XxHash64(data));
        }
    }
}
