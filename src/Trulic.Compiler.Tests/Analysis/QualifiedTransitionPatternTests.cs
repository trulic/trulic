using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A state or a member written with a qualifier names the union the
/// qualifier resolves to (#744 with #1241, D16; Codex 4407730446). An arrow's
/// source and a fact's head are patterns of the <c>match</c> grammar, over
/// the block's state union and the group's union, and the qualifier was
/// stripped from them: where both unions declare <c>Off</c>,
/// <c>Go: Other.Off =&gt; On</c> in <c>State</c>'s block was read as
/// <c>State.Off</c>, so a foreign state became a transition of this machine
/// in silence, and a binding source over the foreign case was refused by
/// the host. Each is judged now as a <c>match</c> arm's pattern is: a
/// variant of another union is TRULIC2098, and a qualifier that names
/// nothing is TRULIC2157. The other positions a qualifier can be written in
/// already resolved it, and are pinned here.
/// </summary>
public class QualifiedTransitionPatternTests
{
    private static List<string> Errors(string source)
    {
        var (module, parsed) = TrulicParser.TryParse(source);
        var refused = parsed.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}").ToList();
        if (refused.Count > 0 || module is null)
            return refused;
        return [.. SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))
            .Select(d => $"{d.Code} {d.Message}")];
    }

    /// <summary>A union block whose own states and facts share every name
    /// with another union's, with <paramref name="go"/>, <paramref name="tick"/>
    /// and the rows in place.</summary>
    private static string Machine(
        string go = "Go: Off => On",
        string tick = "Tick: _ => unchanged",
        string goRow = "Go(Off) == On",
        string factRow = "[Ev.Tick] is Off",
        string init = "init Off",
        string never = "") => $$"""
        module Tc.Qualified

        union Other {
          Off
          On
          Held(N: Integer)
          Tick
        }

        union Ev {
          Tick
        }

        union State {
          Off
          On
          Held(N: Integer)

          transitions {
            {{init}}
            {{go}}
            Stop: On => Off
            Ev {
              {{tick}}
            }
            {{never}}

            verify "s" {
              {{goRow}}
              Stop(On) == Off
              {{factRow}}
            }
          }
        }
        """;

    /// <summary>A record whose governed field holds <c>Slot</c>, as a shape,
    /// an entity or a block that decorates <c>Slot</c>'s own graph.</summary>
    private static string Field(string kind, string close, string tick) => $$"""
        module Tc.Qualified

        union Other {
          Empty
          Closed
        }

        union Ev {
          Tick
        }

        union Slot {
          Empty
          Closed
        }

        {{kind}} Desk {
          {{(kind == "entity" ? "Id: Uuid\n  " : "")}}Spot: Slot

          transitions on Spot {
            init { {{(kind == "entity" ? "Id: Uuid(\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\"), " : "")}}Spot: Slot.Empty }
            Close: {{close}} => Slot.Closed
            Ev {
              {{tick}}
              Tick: _ => unchanged
            }

            verify "d" {
              Close(Desk { {{(kind == "entity" ? "Id: Uuid(\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\"), " : "")}}Spot: Slot.Empty }) is { Spot: Slot.Closed }
              [Ev.Tick] is { Spot: Slot.Closed }
            }
          }
        }
        """;

    private const string Decorated = """
        module Tc.Qualified

        union Other {
          Off
          On
        }

        union Ev {
          Tick
        }

        union State {
          Off
          On

          transitions {
            init Off
            Go: Off => On

            verify "s" {
              Go(Off) == On
            }
          }
        }

        shape Desk {
          Spot: State

          transitions on Spot {
            init { Spot: State.Off }
            Ev {
              Tick: SOURCE => unchanged
              Tick: _ => unchanged
            }

            verify "d" {
              [Ev.Tick] is { Spot: State.Off }
            }
          }
        }
        """;

    private static string Foreign(string variant, string union, string subject) =>
        $"{DiagnosticCodes.ForeignUnionVariantPattern} Pattern '{variant}' is a variant of '{union}', not of '{subject}'";

    /// <summary>
    /// A source or a head qualified with another union that declares the
    /// same name is TRULIC2098, whether or not it binds, alone, in a source
    /// list, by position, by field or whole.
    /// </summary>
    [Theory]
    [InlineData("Go: Other.Off => On", "Go(Off) == On", "Off")]
    [InlineData("Go: Other.Held(n) => On", "Go(Held(1)) == On", "Held")]
    [InlineData("Go: Other.Held { N: n } => On", "Go(Held(1)) == On", "Held")]
    [InlineData("Go: Other.Held h => On", "Go(Held(1)) == On", "Held")]
    [InlineData("Go: [Other.Off, Held] => On", "Go(Off) == On", "Off")]
    public void ASourceQualifiedWithAnotherUnion_IsTRULIC2098(string go, string row, string variant)
    {
        var error = Assert.Single(Errors(Machine(go: go, goRow: row)));

        Assert.StartsWith(Foreign(variant, "Other", "State"), error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFactsSourceQualifiedWithAnotherUnion_IsTRULIC2098()
    {
        var error = Assert.Single(Errors(Machine(
            tick: "Tick: Other.Off => On\n      Tick: _ => unchanged", factRow: "[Ev.Tick] is On")));

        Assert.StartsWith(Foreign("Off", "Other", "State"), error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFactsHeadQualifiedWithAnotherUnion_IsTRULIC2098()
    {
        var error = Assert.Single(Errors(Machine(tick: "Other.Tick: _ => unchanged")));

        Assert.StartsWith(Foreign("Tick", "Other", "Ev"), error, StringComparison.Ordinal);
    }

    /// <summary>The same on a field machine, an entity's and a block that
    /// decorates a union's graph.</summary>
    [Theory]
    [InlineData("shape", "Other.Empty", "Tick: Empty => Slot.Closed")]
    [InlineData("shape", "Empty", "Tick: Other.Empty => Slot.Closed")]
    [InlineData("entity", "Other.Empty", "Tick: Empty => Slot.Closed")]
    public void AFieldMachinesSourceQualifiedWithAnotherUnion_IsTRULIC2098(string kind, string close, string tick)
    {
        var error = Assert.Single(Errors(Field(kind, close, tick)));

        Assert.StartsWith(Foreign("Empty", "Other", "Slot"), error, StringComparison.Ordinal);
    }

    [Fact]
    public void ADecoratingBlocksSourceQualifiedWithAnotherUnion_IsTRULIC2098()
    {
        var error = Assert.Single(Errors(Decorated.Replace("SOURCE", "Other.Off", StringComparison.Ordinal)));

        Assert.StartsWith(Foreign("Off", "Other", "State"), error, StringComparison.Ordinal);
    }

    /// <summary>A qualifier that names nothing is TRULIC2157, as it is in a
    /// <c>match</c> arm, where it was read as the bare name.</summary>
    [Theory]
    [InlineData("Go: Nope.Off => On", "Tick: _ => unchanged", "`Nope.Off` names nothing here")]
    [InlineData("Go: Off => On", "Nope.Tick: _ => unchanged", "`Nope.Tick` names nothing here")]
    public void AQualifierThatNamesNothing_IsTRULIC2157(string go, string tick, string message)
    {
        var error = Assert.Single(Errors(Machine(go: go, tick: tick)));

        Assert.Equal($"{DiagnosticCodes.TypeNotInferred} {message}", error);
    }

    /// <summary>A qualifier that names the block's own union is the state
    /// itself, as a bare name is, at every position that takes one.</summary>
    [Fact]
    public void TheOwnUnionsQualifier_IsTheState()
    {
        Assert.Empty(Errors(Machine(
            go: "Go: State.Off => State.On",
            tick: "Ev.Tick: _ => unchanged",
            goRow: "Go(State.Off) == State.On",
            factRow: "[Ev.Tick] from State.Off is State.Off")));
        Assert.Empty(Errors(Machine(go: "Go: State.Held(n) => On", goRow: "Go(Held(1)) == On")));
        Assert.Empty(Errors(Field("shape", "Slot.Empty", "Tick: Slot.Empty => Slot.Closed")));
        Assert.Empty(Errors(Decorated.Replace("SOURCE", "State.Off", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The positions that resolved a foreign qualifier already: a target
    /// (TRULIC2006), a row's starting state, a row's expected value and a
    /// row's `from` (TRULIC2099); `init`, `never` and `never ever` take a
    /// bare name only (a parse error).
    /// </summary>
    [Theory]
    [InlineData("go", "Go: Off => Other.On", DiagnosticCodes.InvalidTransitionState)]
    [InlineData("goRow", "Go(Other.Off) == On", DiagnosticCodes.ForeignUnionVariantValue)]
    [InlineData("goRow", "Go(Off) == Other.On", DiagnosticCodes.ForeignUnionVariantValue)]
    [InlineData("factRow", "[Ev.Tick] is Other.Off", DiagnosticCodes.ForeignUnionVariantValue)]
    [InlineData("factRow", "[Ev.Tick] from Other.On is On", DiagnosticCodes.ForeignUnionVariantValue)]
    [InlineData("init", "init Other.Off", DiagnosticCodes.UnexpectedToken)]
    [InlineData("never", "never Other.Off => Held", DiagnosticCodes.UnexpectedToken)]
    [InlineData("never", "never Off => Other.Held", DiagnosticCodes.UnexpectedToken)]
    [InlineData("never", "never ever Other.Held => Off", DiagnosticCodes.UnexpectedToken)]
    public void EveryOtherQualifiedPosition_IsRefused(string position, string text, string code)
    {
        var source = position switch
        {
            "go" => Machine(go: text),
            "goRow" => Machine(goRow: text),
            "factRow" => Machine(factRow: text),
            "init" => Machine(init: text),
            _ => Machine(never: text),
        };

        Assert.Contains(Errors(source), error => error.StartsWith(code + " ", StringComparison.Ordinal));
    }
}
