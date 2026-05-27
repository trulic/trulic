using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Smoke tests for <see cref="VerificationExecutor"/>. Detailed coverage
/// lives in <see cref="CapturingRunContextTests"/> (state mapping, trace
/// hashing, capability defaults) and <see cref="ManifestLoaderTests"/>
/// (assembly loading + end-to-end discover→execute).
/// </summary>
public class VerificationExecutorTests
{
    [Fact]
    public void Run_Returns_Empty_For_Empty_Input()
    {
        var results = VerificationExecutor.Run(System.Array.Empty<Trulic.Runtime.Verification.VerifyEntry>());

        Assert.Empty(results);
    }

    [Fact]
    public void Run_Preserves_Entry_Order_In_Results()
    {
        var entries = new[]
        {
            new Trulic.Runtime.Verification.VerifyEntry(
                "First", "f.trulic", 1, 1, "blk", 0UL, ctx => ctx.Pass()),
            new Trulic.Runtime.Verification.VerifyEntry(
                "Second", "f.trulic", 2, 1, "blk", 0UL, ctx => ctx.Pass()),
            new Trulic.Runtime.Verification.VerifyEntry(
                "Third", "f.trulic", 3, 1, "blk", 0UL, ctx => ctx.Pass()),
        };

        var results = VerificationExecutor.Run(entries);

        Assert.Equal(3, results.Count);
        Assert.Equal("First", results[0].EntryName);
        Assert.Equal("Second", results[1].EntryName);
        Assert.Equal("Third", results[2].EntryName);
    }
}
