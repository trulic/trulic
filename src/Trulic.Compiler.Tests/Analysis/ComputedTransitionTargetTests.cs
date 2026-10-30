using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A transition target that computes the value it enters (#744 with #1241,
/// D8): a call of a function, bare, qualified or through a receiver, an
/// <c>if</c> or a <c>match</c>, a name, an arithmetic, an index or a member
/// read. It is a value, as a <c>with</c> value is, so every rule a value
/// answers to reads it whole; only a state's own spelling (<c>Paid</c>,
/// <c>Cancelled(reason)</c>, <c>Status.Paid</c>) is a head whose payload
/// alone is code. Codex 4406570139 found the capability rule skipping the
/// outer call; the sweep of the class found the rest here.
/// </summary>
public class ComputedTransitionTargetTests
{
    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))];

    private const string Functions = """
        shape Card {
          Number: Integer
        }

        contextual Stamp(n: Integer): Card
          using [Moment]
          verify "stamp" {
            (2) == Card { Number: 2 }
          }
        {
          return Card { Number: n };
        }

        union Ev {
          Tick(N: Integer)
        }
        """;

    /// <summary>A union's own block whose command enters a type case through
    /// <paramref name="target"/>, holding <paramref name="capabilities"/>.</summary>
    private static string Seat(string target, string capabilities = "") => $$"""
        module Test.Computed

        {{Functions}}

        union Seat(Card, Instant) {
          Idle
          Done

          transitions {
            {{capabilities}}
            init Idle
            Go(n: Integer): Idle => {{target}}
            Finish: Card => Done
          }
        }
        """;

    /// <summary>A field machine whose fact enters a type case through
    /// <paramref name="target"/>, in a block holding <c>Moment</c>.</summary>
    private static string Desk(string target) => $$"""
        module Test.Computed

        {{Functions}}

        union Slot(Card, Instant) {
          Empty
          Closed
        }

        shape Desk {
          Spot: Slot

          transitions on Spot {
            using [Moment]
            init { Spot: Slot.Empty }
            Close: Card => Slot.Closed
            Ev {
              Tick t: Empty => {{target}}
              Tick: _ => unchanged
            }

            verify "facts" {
              [Ev.Tick { N: 2 }] is { Spot: Card { Number: 2 } }
            }
          }
        }
        """;

    /// <summary>
    /// The capability rule (TRULIC2119) read every target's outer call as a
    /// state's head and skipped it, so a command that lacks the capability
    /// and a fact, which holds none, called a contextual function at the
    /// target unrefused, and the host was handed a call without the
    /// capability's argument (Codex 4406570139). The outer call is a state's
    /// head only when it constructs one.
    /// </summary>
    [Theory]
    [InlineData("Stamp(n)")]
    [InlineData("n.Stamp()")]
    [InlineData("if (n > 0) { Stamp(n) } else { Stamp(0) }")]
    public void ACommandsTargetCallingAContextualFunction_TheBlockLacks_IsTRULIC2119(string target)
    {
        // Each call is refused at itself: an `if` holds two.
        var errors = Errors(Seat(target));

        Assert.Equal(target.Split("Stamp").Length - 1, errors.Count);
        Assert.All(errors, error =>
        {
            Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
            Assert.Equal(
                "Transitions on 'Seat' call contextual function 'Stamp', which requires capability 'Moment'. "
                    + "The block declares no capability.",
                error.Message);
        });
    }

    [Theory]
    [InlineData("Stamp(n)")]
    [InlineData("n.Stamp()")]
    public void ACommandsTargetCallingAContextualFunction_TheBlockHolds_IsClean(string target)
    {
        Assert.Empty(Errors(Seat(target, "using [Moment]")));
    }

    [Theory]
    [InlineData("Stamp(t.N)")]
    [InlineData("t.N.Stamp()")]
    public void AFactsTargetCallingAContextualFunction_IsTRULIC2119_EvenWhereTheBlockHoldsIt(string target)
    {
        var error = Assert.Single(Errors(Desk(target)));

        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.StartsWith(
            "Fact 'Tick' of shape 'Desk' calls contextual function 'Stamp', which requires capability 'Moment'. "
                + "A fact holds no capability",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A state that shares a contextual function's name is still the state:
    /// the target constructs it, the emitter qualifies it with the union, and
    /// no function is called.
    /// </summary>
    [Fact]
    public void AStateConstruction_SharingAContextualFunctionsName_IsSilent()
    {
        Assert.Empty(Errors("""
            module Test.Computed

            contextual Held(n: Integer): Integer
              using [Moment]
              verify "held" {
                (2) == 2
              }
            {
              return n;
            }

            union Seat {
              Idle
              Held(N: Integer)

              transitions {
                init Idle
                Go(n: Integer): Idle => Held(n)
              }
            }
            """));
    }

    /// <summary>
    /// A capability is a name in scope where the block holds it, and a fact
    /// holds none. A target that reads one, bare or inside an <c>if</c>, a
    /// <c>match</c> or an arithmetic, was not walked, so the host was handed
    /// a name it does not have (TRULIC0001), as a <c>with</c> value is not:
    /// TRULIC2002 refuses it there.
    /// </summary>
    [Theory]
    [InlineData("Moment")]
    [InlineData("if (Moment == Moment) { Card { Number: 1 } } else { Card { Number: 2 } }")]
    [InlineData("match Moment {\n      _ => Card { Number: 1 }\n    }")]
    public void ACommandsTargetReadingACapability_TheBlockLacks_IsTRULIC2002(string target)
    {
        var errors = Errors(Seat(target));

        Assert.NotEmpty(errors);
        Assert.All(errors, error =>
        {
            Assert.Equal(DiagnosticCodes.UndefinedSymbol, error.Code);
            Assert.Equal("Value 'Moment' is not defined", error.Message);
        });
    }

    [Theory]
    [InlineData("Moment")]
    [InlineData("if (Moment == Moment) { Card { Number: 1 } } else { Card { Number: 2 } }")]
    public void AFactsTargetReadingACapability_IsTRULIC2002_EvenWhereTheBlockHoldsIt(string target)
    {
        var errors = Errors(Desk(target).Replace(
            "[Ev.Tick { N: 2 }] is { Spot: Card { Number: 2 } }", "[Ev.Tick { N: 2 }] is { Spot: Slot.Empty }",
            StringComparison.Ordinal));

        Assert.NotEmpty(errors);
        Assert.All(errors, error =>
        {
            Assert.Equal(DiagnosticCodes.UndefinedSymbol, error.Code);
            Assert.Equal("Value 'Moment' is not defined", error.Message);
        });
    }

    /// <summary>
    /// A misspelled name in a computed target is one refusal, as it is in a
    /// <c>with</c> value: walking the target whole adds no second one.
    /// </summary>
    [Theory]
    [InlineData("if (zz > 0) { Card { Number: 1 } } else { Card { Number: 2 } }", 1)]
    [InlineData("Card { Number: zz }", 1)]
    public void AMisspelledNameInAComputedTarget_IsOneRefusal(string target, int count)
    {
        Assert.Equal(count, Errors(Seat(target)).Count);
    }

    /// <summary>
    /// A constant past an <c>Integer</c> is refused at the slot it fills
    /// (TRULIC2142). A target that enters an <c>Integer</c> type case fills
    /// that case, and the rule did not read it there, so the host refused
    /// the constant's overflow instead (TRULIC0001).
    /// </summary>
    [Theory]
    [InlineData("(9223372036854775807 + 1)")]
    [InlineData("if (n > 0) { 9223372036854775807 + 1 } else { 0 }")]
    public void AConstantPastTheIntegerCaseItEnters_IsTRULIC2142(string target)
    {
        var source = $$"""
            module Test.Computed

            union Count(Integer) {
              Empty
              Closed

              transitions {
                init Empty
                Go(n: Integer): Empty => {{target}}
                Close: Integer => Closed
              }
            }
            """;

        var error = Assert.Single(Errors(source));

        Assert.Equal(DiagnosticCodes.WholeNumberConstantOutsideSlotRange, error.Code);
        Assert.StartsWith("`9223372036854775807 + 1` (its value is 9223372036854775808) cannot fill the `Integer` slot",
            error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A call through a receiver at the target that rejects is a value
    /// position's refusal (TRULIC2141), as it is in a <c>with</c> value; the
    /// rule read the call only once the emitter's rewrite reached it.
    /// </summary>
    [Fact]
    public void ARejectingCallThroughAReceiverAtTheTarget_IsTRULIC2141()
    {
        var error = Assert.Single(Errors("""
            module Test.Computed

            shape Card {
              Number: Integer
            }

            error CardError {
              Bad
            }

            pure Risky(n: Integer): Card
              rejects CardError
              check n >= 0 rejects CardError.Bad
              verify "risky" {
                (2) == Card { Number: 2 }
                (-1) rejects CardError.Bad
              }
            {
              return Card { Number: n };
            }

            union Seat(Card) {
              Idle
              Done

              transitions {
                init Idle
                Go(n: Integer): Idle => n.Risky()
                Finish: Card => Done
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.EffectfulCallInCheckClause, error.Code);
        Assert.StartsWith("Transition 'Go' of union 'Seat' calls 'Risky' (which rejects 'CardError')", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The mutation step edits the code a computed target holds, as it edits
    /// a <c>with</c> value's, and swaps no target: the value is no state to
    /// step to the next one.
    /// </summary>
    [Fact]
    public void AComputedTarget_IsMutatedAsCode_AndNotSwappedAsAState()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Seat(
            "if (n > 0) { Card { Number: n + 1 } } else { Card { Number: 0 } }"))]);
        var variants = MutationVariantGenerator.Generate(analysis.Modules[0], analysis.Modules)
            .Where(v => v.TargetFqn == "Test.Computed.Seat")
            .Select(v => $"{v.Op} {v.Original} -> {v.Replacement}")
            .ToList();

        Assert.Contains("RelationalSwap > -> >=", variants);
        Assert.Contains("ArithmeticSwap + -> -", variants);
        Assert.DoesNotContain(variants, v => v.StartsWith(nameof(MutationOp.ArrowTargetSwap), StringComparison.Ordinal));
    }
}
