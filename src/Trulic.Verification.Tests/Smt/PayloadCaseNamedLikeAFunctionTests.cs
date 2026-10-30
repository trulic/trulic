using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A call whose head names a case with a payload while a function of that
/// name is in scope (#744; Codex 4408706838). In a value position the
/// function wins (probe 763): the emitter calls it, so the proof tier, the
/// sampler and the transition claims call it too, and never build the case
/// its name spells. Reading the spelling alone built <c>Choice.Held(n)</c>
/// where the program returns what the function <c>Held</c> returns, and a
/// false claim was Verified.
/// </summary>
public class PayloadCaseNamedLikeAFunctionTests
{
    private static ProofConjectureDispatcher.Output Run(params string[] sources)
    {
        var modules = sources.Select(source => TrulicParser.Parse(source)).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "the fixture must analyse clean:\n" + string.Join("\n", errors));
        return ProofConjectureDispatcher.Run(modules, [.. sources.Select((_, i) => $"m{i}.trulic")]);
    }

    private static VerificationResult Claim(ProofConjectureDispatcher.Output output, string entry) =>
        Assert.Single(output.Results, r => r.EntryName == entry);

    /// <summary>A union whose case <c>Held</c> shares its name with a
    /// function returning the union's other case, and callers that build or
    /// call by each spelling.</summary>
    private const string Local = """
        module Test.Clash

        union Choice {
          Empty
          Held(N: Integer)
          Other(N: Integer)
        }

        pure Held(n: Integer): Choice
          verify "h" {
            (1) == Choice.Other(1)
          }
        {
          return Choice.Other(n);
        }

        pure Wrap(n: Integer): Choice
          verify "w" {
            (1) == Choice.Other(1)
          }
          verify "is held" forall (n: Integer) {
            (n) == Choice.Held(n)
          }
          verify "is other" forall (n: Integer) {
            (n) == Choice.Other(n)
          }
        {
          return Held(n);
        }

        pure Build(n: Integer): Choice
          verify "b" {
            (1) == Choice.Held(1)
          }
          verify "is held" forall (n: Integer) {
            (n) == Choice.Held(n)
          }
        {
          return Choice.Held(n);
        }

        pure Spell(n: Integer): Choice
          verify "s" {
            (1) == Choice.Held(1)
          }
          verify "is held" forall (n: Integer) {
            (n) == Choice.Held(n)
          }
        {
          return Held { N: n };
        }
        """;

    /// <summary>
    /// Z3: the bare call is the function's, inlined, so the claim that it is
    /// the case <c>Held</c> fails and the claim that it is <c>Other</c> is
    /// proven. It was encoded as <c>Choice.Held(n)</c> and the false claim
    /// was Verified.
    /// </summary>
    [Fact]
    public void ABareCallOfAFunctionNamedLikeACase_IsTheFunctionsValue_ForZ3()
    {
        var output = Run(Local);

        var held = Claim(output, "forall_Wrap_is_held");
        Assert.True(held.State == VerificationState.Failed, $"{held.State}: {held.Message}");
        var other = Claim(output, "forall_Wrap_is_other");
        Assert.True(other.State == VerificationState.Verified && other.SampledCases is null or 0, $"{other.State}: {other.Message}");
    }

    /// <summary>The case spelled through its union, or as a record literal
    /// (no function is spelled so), is the case (pins).</summary>
    [Theory]
    [InlineData("forall_Build_is_held")]
    [InlineData("forall_Spell_is_held")]
    public void TheCaseThroughItsUnionOrAsARecordLiteral_IsTheCase(string entry)
    {
        var claim = Claim(Run(Local), entry);

        Assert.True(claim.State == VerificationState.Verified && claim.SampledCases is null or 0, $"{claim.State}: {claim.Message}");
    }

    /// <summary>
    /// The sampler reads the call as the encoder does: it runs the function,
    /// so the false claim has a counterexample and the true one holds. It
    /// built the case and sampled the false claim as holding.
    /// </summary>
    [Fact]
    public void ABareCallOfAFunctionNamedLikeACase_IsTheFunctionsValue_ForTheSampler()
    {
        var module = TrulicParser.Parse(Local);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var lowered = UfcsRewriter.RewriteModule(module, calleeEmits: UfcsRewriter.BuildCalleeEmits([module]));
        var wrap = lowered.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single(f => f.Name == "Wrap");

        var held = ConjectureSampler.Sample(wrap.ForallBlocks[0], wrap, lowered, 0xC0FFEE, caseCount: 50);
        Assert.True(held.Outcome == ConjectureSampler.Outcome.Failed, $"{held.Outcome}: {held.Detail}");
        var other = ConjectureSampler.Sample(wrap.ForallBlocks[1], wrap, lowered, 0xC0FFEE, caseCount: 50);
        Assert.True(other.Outcome == ConjectureSampler.Outcome.Verified && other.CasesRun > 0, $"{other.Outcome}: {other.Detail}");
    }

    /// <summary>
    /// An imported function named like a case of the union it returns is a
    /// call out of the module, which the proof tier does not see through: the
    /// claim is refused, never Verified for the case its name spells. It passed the
    /// refusal gate as a case (no function, so nothing out of the module) and
    /// the false claim was Verified.
    /// </summary>
    [Fact]
    public void ABareCallOfAnImportedFunctionNamedLikeACase_IsNeverTheCase()
    {
        var output = Run("""
            module Tc.Lib

            union Choice {
              Empty
              Held(N: Integer)
              Other(N: Integer)
            }

            pure Held(n: Integer): Choice
              verify "h" {
                (1) == Choice.Other(1)
              }
            {
              return Choice.Other(n);
            }
            """, """
            module Tc.Use

            import Tc.Lib { Choice, Held }

            pure Wrap(n: Integer): Choice
              verify "w" {
                (1) == Choice.Other(1)
              }
              verify "is held" forall (n: Integer) {
                (n) == Choice.Held(n)
              }
            {
              return Held(n);
            }
            """);

        var held = Claim(output, "forall_Wrap_is_held");
        Assert.True(held.State == VerificationState.Refused, $"{held.State}: {held.Message}");
        Assert.Contains("call to `Held` reaches a function whose body is not visible in this module", held.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A transition claim's row compares with a call of a function named like
    /// a state: a value position, so the function's value (here
    /// <c>Room.Busy</c>), while the arrow's target of that spelling builds the
    /// state. The row was qualified into the state and the false claim was
    /// Verified.
    /// </summary>
    [Fact]
    public void ATransitionClaimsRow_CallingAFunctionNamedLikeAState_IsTheFunctionsValue()
    {
        var output = Run("""
            module Test.Claims

            pure Hold(n: Integer): Room
              verify "h" {
                (1) == Room.Busy
              }
            {
              return Room.Busy;
            }

            union Room {
              Free
              Hold(Until: Integer)
              Busy

              transitions {
                init Free
                Park(n: Integer): Free => Hold(n)
                Leave: [Hold, Busy] => Free

                verify "v" {
                  Park(Free, 2) == Room.Hold(2)
                  Leave(Room.Hold(2)) == Free
                }
                verify "parks into the call" forall (n: Integer) {
                  Park(Free, n) == Hold(n)
                }
                verify "parks into the state" forall (n: Integer) {
                  Park(Free, n) == Room.Hold(n)
                }
              }
            }
            """);

        var call = Claim(output, "forall_Room_parks_into_the_call");
        Assert.True(call.State == VerificationState.Failed, $"{call.State}: {call.Message}");
        var state = Claim(output, "forall_Room_parks_into_the_state");
        Assert.True(state.State == VerificationState.Verified, $"{state.State}: {state.Message}");
    }
}
