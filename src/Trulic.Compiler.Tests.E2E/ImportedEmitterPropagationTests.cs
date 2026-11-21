namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A call to an imported function that emits only through its own calls
/// makes the caller emit (§7.4, #1374). Emission propagated one level
/// across a module boundary: the importer saw an imported function as
/// emitting only when its body held an <c>emit</c>, so a caller of an
/// imported transitive emitter returned the bare value while the callee
/// returned <c>DomainOutcome&lt;T&gt;</c>, and the host refused it (CS1503).
/// Each cell compiles and runs its rows; the control imports a function that
/// emits nothing, and its caller stays unwrapped.
/// </summary>
public class ImportedEmitterPropagationTests
{
    private const string Library = """
        module Lib.Events

        /// An event.
        union Ev {
          Seen(N: Integer)
        }

        /// Emits one event.
        pure Child(n: Integer): Integer
          verify "child" {
            (1) == 1 emits [Ev.Seen(1)]
          }
        {
          emit Seen(n);
          return n;
        }

        /// Emits through its call.
        pure Parent(n: Integer): Integer
          verify "parent" {
            (1) == 1 emits [Ev.Seen(1)]
          }
        {
          return Child(n);
        }

        /// Returns its input.
        pure Echo(n: Integer): Integer
          verify "echo" {
            (1) == 1
          }
        {
          return n;
        }

        /// Emits nothing, through its call.
        pure Plain(n: Integer): Integer
          verify "plain" {
            (1) == 1
          }
        {
          return Echo(n);
        }
        """;

    [Theory]
    [InlineData("import Lib.Events", "return Parent(n);", "Ev.Seen(1)")]
    [InlineData("import Lib.Events { Parent, Ev }", "return Parent(n);", "Ev.Seen(1)")]
    [InlineData("import Lib.Events as L", "return L.Parent(n);", "L.Ev.Seen(1)")]
    public void ACallerOfAnImportedTransitiveEmitter_Emits(string import, string body, string expected)
    {
        var app = $$"""
            module App.Core

            {{import}}

            /// Calls an imported function that emits through its call.
            pure Caller(n: Integer): Integer
              verify "caller" {
                (1) == 1 emits [{{expected}}]
                (2) == 2 emits [{{expected.Replace("(1)", "(3)", StringComparison.Ordinal)}}]
              }
            {
              {{body}}
            }
            """;
        Assert.Equal(
            ["Caller_caller_Case1: Pass", "Caller_caller_Case2: Fail"],
            Rows(app, "Caller_"));
    }

    /// <summary>Three levels across two modules: the imported
    /// <c>Parent</c> emits through <c>Child</c>, and the importer's
    /// <c>Mid</c> and <c>Top</c> emit through it.</summary>
    [Fact]
    public void ThreeLevelsAcrossTwoModules_EachEmit()
    {
        var app = """
            module App.Core

            import Lib.Events

            /// Calls the imported transitive emitter.
            pure Mid(n: Integer): Integer
              verify "mid" {
                (1) == 1 emits [Ev.Seen(1)]
              }
            {
              return Parent(n);
            }

            /// Calls a local function that emits through an import.
            pure Top(n: Integer): Integer
              verify "top" {
                (1) == 1 emits [Ev.Seen(1)]
                (1) == 1 emits [Ev.Seen(2)]
              }
            {
              return Mid(n);
            }
            """;
        Assert.Equal(
            ["Mid_mid: Pass", "Top_top_Case1: Pass", "Top_top_Case2: Fail"],
            Rows(app, "Mid_", "Top_"));
    }

    /// <summary>The control: an imported function whose call emits nothing
    /// leaves its caller unwrapped, so a plain row compares the value.</summary>
    [Fact]
    public void ACallerOfAnImportedNonEmitter_DoesNotEmit()
    {
        var app = """
            module App.Core

            import Lib.Events

            /// Calls an imported function that emits nothing.
            pure Caller(n: Integer): Integer
              verify "caller" {
                (1) == 1
                (1) == 2
              }
            {
              return Plain(n);
            }
            """;
        Assert.Equal(
            ["Caller_caller_Case1: Pass", "Caller_caller_Case2: Fail"],
            Rows(app, "Caller_"));
    }

    private static List<string> Rows(string app, params string[] prefixes) =>
        ListSlotElementGridTests.RunRows([Library, app], withActual: false, fullNames: true)
            .Where(outcome => prefixes.Any(prefix => outcome.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();
}
