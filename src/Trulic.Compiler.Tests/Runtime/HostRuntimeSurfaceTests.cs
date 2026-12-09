using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Host code that imports only <c>Trulic.Runtime</c>. This file compiling is half
/// the assertion: every type a host-facing signature names must be in reach
/// without <c>Trulic.Runtime.Internal</c>.
/// </summary>
public class HostRuntimeSurfaceTests
{
    [Fact]
    public void RationalRound_TakesAHostFacingRoundingMode() =>
        Assert.Equal(new Rational(2), new Rational(3, 2).Round(new Rational(1), TrulicRounding.HalfEven));
}
