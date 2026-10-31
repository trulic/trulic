using System.Threading;
using System.Threading.Tasks;
using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The process-wide flag the emitted frame reads before it builds a call's
/// record (#1281, review N2): <see cref="VerificationContext.IsActive"/> is
/// true while some flow has a context set, and false once every flow that set
/// one cleared it. The flag is process-wide, so these tests run alone, after
/// the parallel ones.
/// </summary>
[Collection(VerificationContextActivityGroup.Name)]
public class VerificationContextActivityTests
{
    [Fact]
    public async Task IsActive_HoldsWhileAnyFlowHasAContext()
    {
        var parent = new Internal.CapturingRunContext(
            System.DateTimeOffset.UnixEpoch, System.Guid.Empty, seed: 0, CancellationToken.None);
        var other = new Internal.CapturingRunContext(
            System.DateTimeOffset.UnixEpoch, System.Guid.Empty, seed: 0, CancellationToken.None);
        Assert.False(VerificationContext.IsActive);

        VerificationContext.SetCurrent(parent);
        try
        {
            Assert.True(VerificationContext.IsActive);

            // A flow of its own (no inherited context) sets and clears one;
            // the parent's still counts.
            Task child;
            using (ExecutionContext.SuppressFlow())
            {
                child = Task.Run(() =>
                {
                    Assert.Null(VerificationContext.Current);
                    VerificationContext.SetCurrent(other);
                    VerificationContext.SetCurrent(null);
                });
            }
            await child;
            Assert.True(VerificationContext.IsActive);
            Assert.Same(parent, VerificationContext.Current);

            // Replacing a context with another counts the flow once.
            VerificationContext.SetCurrent(other);
            Assert.True(VerificationContext.IsActive);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        Assert.False(VerificationContext.IsActive);
        // With no flow verifying, a call records nothing.
        Assert.Equal(-1L, VerificationContext.EnterCall("M.F", 0, [1L]));
    }
}

/// <summary>Runs the <see cref="VerificationContext.IsActive"/> tests alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class VerificationContextActivityGroup
{
    public const string Name = "VerificationContext activity";
}
