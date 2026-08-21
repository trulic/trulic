using System;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <see cref="BoundNames"/> answers "which names does this module BIND", and
/// its one consumer — the emitter's import-qualifier strip (#593) — has a
/// dangerous wrong answer in exactly one direction: a missed binder silently
/// re-binds a member path, while a spurious one only declines the strip.
/// <para>
/// Pinned as an EXACT set rather than by containment, so a binder that stops
/// being reported fails here even when no strip test happens to reach it. The
/// two axes that must both hold are the binder KIND (let, lambda parameter,
/// match-arm and table-row payload bindings, root scopes) and the POSITION.
/// The position axis is the one that kept regressing: <c>CodeRootEnumerator</c>
/// stops at executable code, so a binder in anything an emitter lowers but
/// verification does not generate an obligation for was invisible. The fixture
/// therefore carries one binder in EVERY such position — the specification
/// blocks a <c>verify</c> / <c>proof</c> / <c>conjecture</c> carries, an
/// <c>example</c> value on a shape AND on an entity, and a <c>@Tag(…)</c>
/// argument — with a distinct name each, so the exact-set assertion names the
/// position that dropped out.
/// </para>
/// <para>
/// <c>ProofBinding</c> is deliberately untyped and names no parameter, so it
/// inherits nothing. It is still a binder, and the exact set says so: the claim
/// scope records such a name against the empty string rather than leaving it
/// out, because this consumer asks which names are BOUND and a type it cannot
/// state is not an answer to that question.
/// </para>
/// </summary>
public class BoundNamesTests
{
    private const string Source = """
        module Probe.M

        union Ev {
          Tick(N: Integer)
          Tock
        }

        tag Owner {
          Team: Integer
        }

        shape Holder {
          @Owner(Team: match Ev.Tick(1) {
            Ev.Tick(TagArgBinder) => TagArgBinder
            Ev.Tock => 0
          })
          ShapeField: Integer

          example ShapeSample {
            ShapeField: match Ev.Tick(1) {
              Ev.Tick(ShapeExampleBinder) => ShapeExampleBinder
              Ev.Tock => 0
            }
          }
        }

        entity Thing {
          EntityField: Integer

          example EntitySample {
            EntityField: match Ev.Tick(1) {
              Ev.Tick(EntityExampleBinder) => EntityExampleBinder
              Ev.Tock => 0
            }
          }
        }

        type Refined: Integer
          check value > 0 rejects Ev.Tock

        pure Body(BodyParam: Integer): Integer {
          let letLocal = BodyParam;
          return [letLocal].map(LambdaParam => LambdaParam)[0];
        }

        pure Patterns(e: Ev): Integer {
          let armed = match e {
            Ev.Tick(ArmBinder) => ArmBinder
            Ev.Tock => 0
          };
          return table (e) {
            (Ev.Tick(RowBinder)) => RowBinder
            (_) => armed
          };
        }

        pure Specified(n: Integer): Integer
          verify "verify block" {
            (match Ev.Tick(1) {
              Ev.Tick(VerifyArmBinder) => VerifyArmBinder
              Ev.Tock => 0
            }) == 1
          }
          proof "proof block" forall (ProofBinding) {
            (ProofBinding) == ProofBinding
          }
          conjecture "conjecture block" forall (ConjectureBinding: Integer) {
            (ConjectureBinding) == ConjectureBinding
          }
        {
          return n;
        }
        """;

    [Fact]
    public void OfModule_ReportsEveryBinderKind_InEveryPosition()
    {
        var module = TrulicParser.Parse(Source);

        Assert.Equal(
            new[]
            {
                // Root scopes CodeRootEnumerator supplies.
                "BodyParam", "e", "n", "value",
                // Declared fields, whether or not their owner lowers anything.
                "EntityField", "ShapeField",
                // Interior binders, from BoundSites' walk.
                "ArmBinder", "LambdaParam", "RowBinder", "armed", "letLocal",
                // The specification-block positions (#616 review).
                "ConjectureBinding", "ProofBinding", "VerifyArmBinder",
                // The other emitted-but-not-verified positions (#616 review):
                // example values on both owners, and a tag argument.
                "EntityExampleBinder", "ShapeExampleBinder", "TagArgBinder",
            }.OrderBy(n => n, StringComparer.Ordinal),
            BoundNames.OfModule(module).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>
    /// The claim scope's reach into this consumer, measured rather than
    /// assumed. An <c>extern</c> declaration lowers no body, so its parameters
    /// reach the module's bound-name set through a claim scope or not at all —
    /// and the two claim tiers answer differently, because each scope is the
    /// one its own tier discharges in. A <c>proof</c> introduces every
    /// unquantified parameter (<c>SmtEncoder.DischargeInternal</c>) and a
    /// <c>conjecture</c> samples its bindings alone, so only the proof spelling
    /// binds <c>Payload</c> here.
    /// <para>
    /// Over-approximation is this consumer's safe direction (a name it holds is
    /// a qualifier strip it declines), so the narrower conjecture answer is
    /// stated here rather than left to be discovered: nothing an emitter lowers
    /// is in an extern's scope, so the name it drops cannot root a member path.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("proof", true)]
    [InlineData("conjecture", false)]
    public void AnExternsParameter_IsBound_ExactlyWhereItsClaimTierBindsIt(
        string keyword, bool bound)
    {
        var module = TrulicParser.Parse($$"""
            extern module Probe.Ext impl "Ext.impl.cs"

            public extern Widen(Payload: Integer): Integer
              verify "widen" {
                (1) == 1
              }
              {{keyword}} "widen is at or above its input" forall (k: Integer) {
                (k) >= k
              }
            """);

        Assert.Equal(bound, BoundNames.OfModule(module).Contains("Payload"));
        Assert.Contains("k", BoundNames.OfModule(module));
    }
}
