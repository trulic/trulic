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
/// blocks a <c>verify</c> (with or without <c>forall</c>) carries, an
/// <c>example</c> value on a shape AND on an entity, and a <c>@Tag(…)</c>
/// argument — with a distinct name each, so the exact-set assertion names the
/// position that dropped out.
/// </para>
/// <para>
/// Every value name is lowercase (#1241, D16); the declared fields stay
/// PascalCase.
/// </para>
/// <para>
/// <c>proofBinding</c> is deliberately untyped and names no parameter, so it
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
            Ev.Tick(tagArgBinder) => tagArgBinder
            Ev.Tock => 0
          })
          ShapeField: Integer

          example ShapeSample {
            ShapeField: match Ev.Tick(1) {
              Ev.Tick(shapeExampleBinder) => shapeExampleBinder
              Ev.Tock => 0
            }
          }
        }

        entity Thing {
          EntityField: Integer

          example EntitySample {
            EntityField: match Ev.Tick(1) {
              Ev.Tick(entityExampleBinder) => entityExampleBinder
              Ev.Tock => 0
            }
          }
        }

        type Refined: Integer
          check value > 0 rejects Ev.Tock

        pure Body(bodyParam: Integer): Integer {
          let letLocal = bodyParam;
          return [letLocal].map(lambdaParam => lambdaParam)[0];
        }

        pure Patterns(e: Ev): Integer {
          let armed = match e {
            Ev.Tick(armBinder) => armBinder
            Ev.Tock => 0
          };
          return table (e) {
            (Ev.Tick(rowBinder)) => rowBinder
            (_) => armed
          };
        }

        pure Specified(n: Integer): Integer
          verify "verify block" {
            (match Ev.Tick(1) {
              Ev.Tick(verifyArmBinder) => verifyArmBinder
              Ev.Tock => 0
            }) == 1
          }
          verify "proof block" forall (proofBinding) {
            (proofBinding) == proofBinding
          }
          verify "conjecture block" forall (conjectureBinding: Integer) {
            (conjectureBinding) == conjectureBinding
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
                "bodyParam", "e", "n", "value",
                // Declared fields, whether or not their owner lowers anything.
                "EntityField", "ShapeField",
                // Interior binders, from BoundSites' walk.
                "armBinder", "lambdaParam", "rowBinder", "armed", "letLocal",
                // The specification-block positions.
                "conjectureBinding", "proofBinding", "verifyArmBinder",
                // The other emitted-but-not-verified positions:
                // example values on both owners, and a tag argument.
                "entityExampleBinder", "shapeExampleBinder", "tagArgBinder",
            }.OrderBy(n => n, StringComparer.Ordinal),
            BoundNames.OfModule(module).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>
    /// The claim scope's reach into this consumer, measured rather than
    /// assumed. An <c>extern</c> declaration lowers no body, so its parameters
    /// reach the module's bound-name set through a claim scope or not at all.
    /// A forall claim's scope is every parameter, then its bindings: Z3
    /// introduces every unquantified parameter (<c>SmtEncoder.DischargeInternal</c>)
    /// and the sampler draws each one the claim reads (#922), so the claim
    /// binds <c>payload</c> here. (The claim is still an error on an extern,
    /// TRULIC2043; the parse is what this consumer reads.)
    /// </summary>
    [Fact]
    public void AnExternsParameter_IsBound_ThroughItsClaimScope()
    {
        var module = TrulicParser.Parse("""
            extern module Probe.Ext impl "Ext.impl.cs"

            public extern Widen(payload: Integer): Integer
              verify "widen" {
                (1) == 1
              }
              verify "widen is at or above its input" forall (k: Integer) {
                (k) >= k
              }
            """);

        Assert.Contains("payload", BoundNames.OfModule(module));
        Assert.Contains("k", BoundNames.OfModule(module));
    }

    private const string WrapLibrary = """
        module Probe.wrap

        shape Amount {
          Value: Integer
        }

        shape Wrap {
          Amount: Amount
        }

        union Ev {
          Captured(W: Wrap)
          Tick
        }
        """;

    private const string WrapLedger = """
        module Probe.Ledger

        import Probe.wrap

        shape Ledger {
          Total: Integer

          transitions {
            init { Total: 0 }
            Ev {
              Captured(wrap): _ => with { Total: wrap.Amount.Value }
              Tick: _ => unchanged
            }
          }
        }
        """;

    /// <summary>
    /// A name a fact's head binds over a union the module imports is a name
    /// the module binds (#744; Codex 4405054657's sweep): the head's binder
    /// is in the set, as it is over a union of the module's own. Its cost
    /// when missed: the import-qualifier registry
    /// (<c>ExpressionEmitter.BuildImportedTypesByQualifier</c>) registered
    /// <c>wrap</c>, the binder's name, as a qualifier of the imported module
    /// <c>Probe.wrap</c>, against its rule that a name the module binds is
    /// never registered; only the emitter's own local scope kept
    /// <c>wrap.Amount.Value</c> a member read.
    /// </summary>
    [Fact]
    public void AHeadsBinder_OverAnImportedUnion_IsBound()
    {
        var library = TrulicParser.Parse(WrapLibrary);
        var ledger = TrulicParser.Parse(WrapLedger);
        var lookup = new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Ast.ModuleDecl>
        {
            [library.Name] = library,
            [ledger.Name] = ledger,
        };

        Assert.Contains("wrap", BoundNames.OfModule(ledger, lookup.Values));
        var qualifiers = Trulic.Compiler.CodeGen.ExpressionEmitter.BuildImportedTypesByQualifier(ledger, lookup);
        Assert.DoesNotContain("wrap", qualifiers.Keys);
        Assert.Contains("Probe.wrap", qualifiers.Keys);
    }
}
