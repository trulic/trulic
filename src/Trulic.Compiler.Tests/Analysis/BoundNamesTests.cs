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
/// match-arm and table-row payload bindings, root scopes) and the POSITION —
/// executable code AND the specification blocks a <c>verify</c> / <c>proof</c>
/// / <c>conjecture</c> carries, which <see cref="CodeRootEnumerator"/>
/// deliberately excludes.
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

        shape Holder {
          ShapeField: Integer
        }

        entity Thing {
          EntityField: Integer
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
          proof "proof block" forall (ProofBinding: Integer) {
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
            }.OrderBy(n => n, StringComparer.Ordinal),
            BoundNames.OfModule(module).OrderBy(n => n, StringComparer.Ordinal));
    }
}
