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
            $"{rebuilt.Length} of {first.Length} references were read from disk a second time");
    }

    [Fact]
    public void BuildReferences_GivesEachCallerItsOwnArray()
    {
        var first = VerificationPipeline.BuildReferences();

        first[0] = null!;

        Assert.NotNull(VerificationPipeline.BuildReferences()[0]);
    }
}
