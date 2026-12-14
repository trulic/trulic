using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// No binder is named <c>self</c> (TRULIC2197). A binder another rule already refuses for the name keeps that one
/// report.
/// </summary>
public sealed class SelfBinderAnalyzerTests
{
    private static string[] Reports(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Message.Contains("`self`", System.StringComparison.Ordinal)
                || diagnostic.Code == DiagnosticCodes.ReservedTransitionReceiverParameter)
            .Select(diagnostic => $"{diagnostic.Code} {diagnostic.Location.Line}:{diagnostic.Location.Column}")];

    /// <summary>A creation transition takes no state, and its parameter named <c>self</c> is refused all the
    /// same.</summary>
    [Fact]
    public void ACreationTransitionsParameter_IsRefused()
    {
        Assert.Equal(["TRULIC2197 6:10"], Reports("""
            module Test.Self
            union State {
              Open
              Closed
              transitions {
                Make(self: Integer): init => Open
                Shut: Open => Closed
              }
            }
            """));
    }

    /// <summary>A transition that takes a state reserves <c>self</c> for it already (TRULIC2192), and only that is
    /// reported.</summary>
    [Fact]
    public void AStateTakingTransitionsParameter_KeepsItsOwnReport()
    {
        Assert.Equal(["TRULIC2192 6:10"], Reports("""
            module Test.Self
            union State {
              Open
              Closed
              transitions {
                Shut(self: Integer): Open => Closed
              }
            }
            """));
    }

    /// <summary>A source that binds <c>self</c> is refused as a name the transition takes (TRULIC2003), and only that
    /// is reported.</summary>
    [Fact]
    public void ASourceBinder_KeepsItsOwnReport()
    {
        Assert.Equal(["TRULIC2003 7:16"], Reports("""
            module Test.Self
            union State {
              Open(N: Integer)
              Closed
              transitions {
                init Closed
                Shut: Open(self) => Closed
              }
            }
            """));
    }
}
