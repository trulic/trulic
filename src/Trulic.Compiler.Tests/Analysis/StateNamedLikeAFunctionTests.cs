using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A transition target whose head names a state of the block's union while a
/// function of the same name is in scope, local or imported (#744; Codex
/// 4408041126). The rewriter and the emitter build the state there
/// (<c>Go: Idle =&gt; Held(1)</c> is <c>State.Held(1)</c>), so every rule
/// that reads the head reads it so too: the payload is the state's, typed
/// against its fields, and only the payload's own calls are code. A call
/// through a module's qualifier (<c>Lib.Held(1)</c>) is the function's,
/// which builds no state: it is a value that enters a type case, or refused.
/// </summary>
public class StateNamedLikeAFunctionTests
{
    private static List<string> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(source => TrulicParser.Parse(source))]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}")];

    private const string Library = """
        module Tc.Lib

        error LibError {
          Bad
        }

        pure Held(n: Integer): Integer
          rejects LibError
          check n >= 0 rejects LibError.Bad
          verify "held" {
            (1) == 1
            (-1) rejects LibError.Bad
          }
        {
          return n;
        }
        """;

    private const string Rejecting = """
        error HoldError {
          Bad
        }

        pure Held(n: Integer): Integer
          rejects HoldError
          check n >= 0 rejects HoldError.Bad
          verify "held" {
            (1) == 1
            (-1) rejects HoldError.Bad
          }
        {
          return n;
        }
        """;

    private const string Stringy = """
        pure Held(s: String): Integer
          verify "held" {
            ("a") == 1
          }
        {
          return 1;
        }
        """;

    private const string Bounded = """
        error SmallError {
          TooBig
        }

        type Small: Integer
          check value <= 10 rejects SmallError.TooBig

        pure Held(n: Small): Integer
          verify "held" {
            (1) == 1
          }
        {
          return 1;
        }
        """;

    private const string Pure = """
        pure Held(n: Integer): Integer
          verify "held" {
            (1) == 2
          }
        {
          return n * 2;
        }
        """;

    private const string Contextual = """
        contextual Held(n: Integer): Integer
          using [Moment]
          verify "held" {
            (1) == 1
          }
        {
          return n;
        }
        """;

    /// <summary>A union's own block whose <c>Go</c> enters
    /// <paramref name="target"/>; the target sits at line
    /// <c>12 + lines of <paramref name="declarations"/></c>.</summary>
    private static string Machine(string target, string imports = "", string declarations = "", string cases = "") => $$"""
        module Tc.Clash

        {{imports}}

        {{declarations}}

        union State{{cases}} {
          Idle
          Held(N: Integer)
          Done

          transitions {
            init Idle
            Go: Idle => {{target}}
            Finish: Held => Done

            verify "s" {
              Finish(State.Held(1)) == Done
            }
          }
        }
        """;

    /// <summary>The line of <c>Go</c>'s target in <see cref="Machine"/>.</summary>
    private static int GoLine(string source) =>
        source.Split('\n').Select((line, index) => (line, index)).First(pair => pair.line.Contains("Go: Idle =>")).index + 1;

    /// <summary>
    /// A rejecting function of the state's name, local or imported, made the
    /// effect rule read the target's head as its call: TRULIC2141 on a target
    /// the emitter builds as the state, with no call at all.
    /// </summary>
    [Fact]
    public void AStateNamedLikeALocalRejectingFunction_IsBuilt_NotCalled()
    {
        Assert.Empty(Errors(Machine("Held(1)", declarations: Rejecting)));
    }

    [Fact]
    public void AStateNamedLikeAnImportedRejectingFunction_IsBuilt_NotCalled()
    {
        Assert.Empty(Errors(Library, Machine("Held(1)", imports: "import Tc.Lib { Held }")));
    }

    /// <summary>
    /// The payload is the state's: it was typed against the function's
    /// parameters, a <c>String</c> (TRULIC2115) or an alias whose check the
    /// literal fails (TRULIC2173), where the state's field is an
    /// <c>Integer</c>.
    /// </summary>
    [Theory]
    [InlineData(Stringy)]
    [InlineData(Bounded)]
    public void AStatesPayload_IsTypedAgainstTheStatesFields_NotTheFunctionsParameters(string declarations)
    {
        Assert.Empty(Errors(Machine("Held(300)", declarations: declarations)));
    }

    /// <summary>
    /// The payload fills the state's fields, so a constant past its
    /// <c>Integer</c> field is TRULIC2054 as it is for <c>State.Held(…)</c>:
    /// with a function of the name the parameter was judged instead
    /// (TRULIC2115), and with none no rule read a bare head's payload and the
    /// host refused the overflow.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(Stringy)]
    public void AStatesPayloadPastItsField_IsRefusedAsTheStatesPayload(string declarations)
    {
        var source = Machine("Held(99999999999999999999)", declarations: declarations);

        Assert.Equal([$"TRULIC2054 {GoLine(source)}:22"], Errors(source));
    }

    /// <summary>
    /// The payload's own calls are code: a call inside the state's payload is
    /// the function's (a value position, probe 763), refused once, at itself,
    /// and the head that builds the state is not.
    /// </summary>
    [Theory]
    [InlineData("Held(Held(1))", "", Rejecting)]
    [InlineData("Held(Lib.Held(1))", "import Tc.Lib as Lib", "")]
    public void ACallInsideTheStatesPayload_IsRefusedAtItselfOnly(string target, string import, string declarations)
    {
        var source = Machine(target, imports: import, declarations: declarations);

        Assert.Equal([$"{DiagnosticCodes.EffectfulCallInCheckClause} {GoLine(source)}:22"], Errors(Library, source));
    }

    /// <summary>A function needing a capability the block lacks is not called
    /// by a target that builds the state of its name (a pin: the capability
    /// rule already read the head so).</summary>
    [Fact]
    public void AStateNamedLikeAContextualFunction_TheBlockLacks_IsBuilt()
    {
        Assert.Empty(Errors(Machine("Held(1)", declarations: Contextual)));
    }

    /// <summary>The state qualified by its union is the state (a pin).</summary>
    [Fact]
    public void AStateQualifiedByItsUnion_IsBuilt()
    {
        Assert.Empty(Errors(Machine("State.Held(1)", declarations: Rejecting)));
    }

    /// <summary>
    /// A field machine's command and fact read their targets the same way:
    /// both build the state.
    /// </summary>
    [Fact]
    public void AFieldMachinesCommandAndFact_BuildTheStateNamedLikeAFunction()
    {
        const string source = $$"""
            module Tc.Clash

            {{Rejecting}}

            union State {
              Idle
              Held(N: Integer)
              Done
            }

            union Ev {
              Tick(N: Integer)
            }

            shape Desk {
              Spot: State

              transitions on Spot {
                init { Spot: State.Idle }
                Go: Idle => Held(1)
                Finish: Held => State.Done
                Ev {
                  Tick t: Idle => Held(t.N)
                  Tick: _ => unchanged
                }

                verify "facts" {
                  [Ev.Tick { N: 2 }] is { Spot: State.Held(2) }
                }
              }
            }
            """;

        Assert.Empty(Errors(source));
    }

    /// <summary>
    /// A call through a module's qualifier calls that module's function: on
    /// a union with no type case its value enters no state, which is refused
    /// (TRULIC2006) where the host refused the emitted state of that name
    /// under the module's namespace. Its last segment naming a state does not
    /// make it one.
    /// </summary>
    [Theory]
    [InlineData("import Tc.Lib as Lib", "", "Lib.Held(1)")]
    [InlineData("import Tc.Lib", "", "Tc.Lib.Held(1)")]
    [InlineData("", Pure, "Tc.Clash.Held(1)")]
    public void ACallThroughAModulesQualifier_OnAUnionWithNoTypeCase_IsRefused(string import, string declarations, string target)
    {
        var source = Machine(target, imports: import, declarations: declarations);

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification)
                && d.Code != DiagnosticCodes.EffectfulCallInCheckClause)
            .ToList();

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.InvalidTransitionState, error.Code);
        Assert.Equal((GoLine(source), 17), (error.Location.Line, error.Location.Column));
        Assert.Equal(
            $"Transition in union 'State' targets `{target}`, a call of function '{target[..target.IndexOf('(')]}', "
                + "which builds no state of union 'State' and enters none of its type cases",
            error.Message);
    }

    /// <summary>
    /// On a union whose type case holds the function's result, the call
    /// enters that case and is code: a rejecting one is TRULIC2141 (a pin
    /// through an import's qualifier; through the module's own name the
    /// effect rule did not resolve the call, and the host refused it).
    /// </summary>
    [Theory]
    [InlineData("import Tc.Lib as Lib", "", "Lib.Held(1)")]
    [InlineData("", Rejecting, "Tc.Clash.Held(1)")]
    public void ACallThroughAModulesQualifier_EnteringATypeCase_IsCalled(string import, string declarations, string target)
    {
        var source = Machine(target, imports: import, declarations: declarations, cases: "(Integer)");

        Assert.Equal([$"{DiagnosticCodes.EffectfulCallInCheckClause} {GoLine(source)}:17"], Errors(Library, source));
    }

    /// <summary>
    /// The effect rule did not resolve a call the module's own name
    /// qualifies (<c>Tc.Clash.Held(n)</c>), which the symbol table registers
    /// bare only, so a rejecting one in any value position, a target or a
    /// <c>check</c> clause, was handed to the host as a value (TRULIC0001,
    /// "Operator '&gt;' cannot be applied to operands of type
    /// 'Result&lt;long, HoldError&gt;'"). It is the local function.
    /// </summary>
    [Fact]
    public void ARejectingCallTheModulesOwnNameQualifies_InACheckClause_IsTRULIC2141()
    {
        const string source = $$"""
            module Tc.Clash

            {{Rejecting}}

            pure Uses(n: Integer): Integer
              check Tc.Clash.Held(n) > 0 rejects HoldError.Bad
              verify "uses" {
                (1) == 1
              }
            {
              return n;
            }
            """;

        Assert.Equal([$"{DiagnosticCodes.EffectfulCallInCheckClause} 19:9"], Errors(source));
    }
}
