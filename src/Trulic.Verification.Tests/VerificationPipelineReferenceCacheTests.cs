using System.Linq;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// <c>VerificationPipeline.BuildReferences</c> reads every trusted platform
/// assembly from disk. Each run of <see cref="VerifyRunner"/>,
/// <see cref="IncrementalDriver"/> and the mutation runner asks for that set,
/// so a set built per run holds a second copy of the platform metadata for as
/// long as the run keeps it. The metadata is immutable, so one set serves
/// every caller.
/// </summary>
public class VerificationPipelineReferenceCacheTests
{
    [Fact]
    public void BuildReferences_ReusesTheMetadataAcrossCalls()
    {
        var first = VerificationPipeline.BuildReferences();
        var second = VerificationPipeline.BuildReferences();

        Assert.NotEmpty(first);
        Assert.Equal(first.Length, second.Length);

        var rebuilt = first.Where((reference, i) => !ReferenceEquals(reference, second[i])).ToArray();

        Assert.True(
            rebuilt.Length == 0,
            $"{rebuilt.Length} of {first.Length} references are a second instance over the same file");
    }

    /// <summary>
    /// The array is per caller, so a caller that writes into the one it holds
    /// cannot reach another caller. Asserted without a write: this test is red
    /// exactly when the copy is gone, and a write in that state would reach
    /// every later test in the host.
    /// </summary>
    [Fact]
    public void BuildReferences_GivesEachCallerItsOwnArray() =>
        Assert.NotSame(VerificationPipeline.BuildReferences(), VerificationPipeline.BuildReferences());
}
