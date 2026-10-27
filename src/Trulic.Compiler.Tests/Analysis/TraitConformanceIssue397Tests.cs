using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #397 — trait conformance across cross-cutting interactions. The ratified
/// decision keeps a trait a pure structural view: cross-trait conflicts and
/// alias shadowing get explicit diagnostics, while transitions and equality
/// stay owned by the implementing declaration.
/// </summary>
public class TraitConformanceIssue397Tests
{
    // Case 1 & 2 run through the type checker in isolation (matching the other
    // trait-conformance tests); case 3 & 4 run through the full analyzer so the
    // transition phase and the equality analyzer are wired exactly as shipped.
    private static IReadOnlyList<Diagnostic> TypeCheck(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return new TypeChecker(symbols).Check(module);
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze(new[] { TrulicParser.Parse(source) }).Diagnostics;

    // =====================================================================
    // Case 1 — cross-trait field conflict (TRULIC2080)
    // =====================================================================

    [Fact]
    public void CrossTrait_SameField_IncompatibleTypes_ProducesTRULIC2080_AtDeclaration()
    {
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Auditable {
              Recorded: Decimal
            }
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Auditable, Scheduled {
              Recorded: Decimal
            }
            """);

        var conflict = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.CrossTraitFieldConflict);
        Assert.Equal(DiagnosticSeverity.Error, conflict.Severity);
        Assert.Contains("'Auditable'", conflict.Message);
        Assert.Contains("'Scheduled'", conflict.Message);
        Assert.Contains("'Recorded'", conflict.Message);
        Assert.Contains("Decimal", conflict.Message);
        Assert.Contains("Integer", conflict.Message);
        Assert.Contains("implement", conflict.Message);
        // Located at the shape declaration (line 8), pointing at the composite.
        Assert.Equal(8, conflict.Location.Line);

        // The ping-pong per-trait TraitNotSatisfied is suppressed: the conflict
        // is the single, actionable diagnostic (no exit → one exit).
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        Assert.Single(diagnostics);
    }

    [Fact]
    public void CrossTrait_SameField_CompatibleTypes_NoConflict()
    {
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Auditable {
              Recorded: Integer
            }
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Auditable, Scheduled {
              Recorded: Integer
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.CrossTraitFieldConflict);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void CrossTrait_Conflict_ResolvedByImplementAlias_NoConflict()
    {
        // The resolution the conflict diagnostic points at: map one trait's
        // requirement onto a distinct field so the two no longer share a source.
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Auditable {
              Recorded: Decimal
            }
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Auditable, Scheduled {
              Recorded: Decimal
              ScheduledAt: Integer
              implement Scheduled {
                Recorded = ScheduledAt
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.CrossTraitFieldConflict);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        // Aliasing away a same-named field is the sanctioned fix but still a
        // shadow — flagged so it stays deliberate (case 2).
        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitAliasShadowsField);
    }

    // =====================================================================
    // Case 2 — implement alias vs real field (KEYSTONE)
    // =====================================================================

    [Fact]
    public void AliasShadowingSameNamedField_AliasWins_NoTraitNotSatisfied()
    {
        // The direct `Recorded` field (Decimal) does NOT match the trait's
        // Integer, but the explicit alias maps `Recorded` onto `ScheduledAt`
        // (Integer). Codegen emits the interface member from the alias, so the
        // checker must agree: the alias wins, no TraitNotSatisfied.
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Scheduled {
              Recorded: Decimal
              ScheduledAt: Integer
              implement Scheduled {
                Recorded = ScheduledAt
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);

        var shadow = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.TraitAliasShadowsField);
        Assert.Equal(DiagnosticSeverity.Warning, shadow.Severity);
        Assert.Contains("'Recorded'", shadow.Message);
        Assert.Contains("ScheduledAt", shadow.Message);
        Assert.Contains("'Scheduled'", shadow.Message);
        // Located at the mapping, not the declaration.
        Assert.Equal(9, shadow.Location.Line);
        Assert.Single(diagnostics);
    }

    [Fact]
    public void AliasShadowing_WithWrongAliasType_StillReportsBothTypeMismatchAndShadow()
    {
        // Alias precedence does not waive type checking: the mapped path's type
        // is still verified against the trait requirement (the full-path check),
        // and the shadow of the same-named field is still flagged.
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Scheduled {
              Recorded: Integer
              Other: Decimal
              implement Scheduled {
                Recorded = Other
              }
            }
            """);

        var mismatch = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        Assert.Contains("Other", mismatch.Message);
        Assert.Contains("Integer", mismatch.Message);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitAliasShadowsField);
    }

    [Fact]
    public void AliasIdentityMapping_OverSameNamedField_IsNotAShadow()
    {
        // `Recorded = Recorded` is a redundant identity mapping onto the very
        // field of the trait's name — nothing is shadowed, so no warning.
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Scheduled {
              Recorded: Integer
              implement Scheduled {
                Recorded = Recorded
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitAliasShadowsField);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    // =====================================================================
    // Case 3 — trait field as `transitions on` state field
    // Transitions are NOT part of the trait contract; a nonexistent target
    // field is a located diagnostic (already TRULIC2065 post-#463). Pinned so
    // the "read-only structural view" decision cannot silently regress.
    // =====================================================================

    [Fact]
    public void TransitionsOnNonexistentField_ProducesLocatedTRULIC2065()
    {
        var diagnostics = Analyze("""
            module Test.T
            union Status { Draft, Active }
            shape Order {
              Name: String
              transitions on State {
                Go {
                  Draft => Active
                }
              }
            }
            """);

        var diag = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("State", diag.Message);
        Assert.Contains("Order", diag.Message);
        Assert.Equal(5, diag.Location.Line);
    }

    // =====================================================================
    // Case 4 — entity + trait equality refused (TRULIC2079)
    // =====================================================================

    [Fact]
    public void EqualityOnTraitTypedParams_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure SameAudit(a: Auditable, b: Auditable): Boolean {
              return a == b;
            }
            """);

        var diag = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("==", diag.Message);
        Assert.Contains("Auditable", diag.Message);
        Assert.Equal(6, diag.Location.Line);
    }

    /// <summary>
    /// A payload binder takes its field's trait type in every arm spelling,
    /// a case followed by a name (#1241, D16) among them, so equality on it is
    /// refused there too.
    /// </summary>
    [Theory]
    [InlineData("Holds(a)")]
    [InlineData("Holds h(a)")]
    [InlineData("Holds h { Item: a }")]
    public void EqualityOnATraitTypedPayloadBinder_ProducesTRULIC2079(string pattern)
    {
        var diagnostics = Analyze($$"""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Box {
              Holds(Item: Auditable)
              Empty
            }
            pure SameAudit(x: Box, b: Auditable): Boolean {
              return match x {
                {{pattern}} => a == b
                Empty => false
              };
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    /// <summary>The error path: the name after a case is the whole value, a
    /// union, which equality takes, so it is not refused.</summary>
    [Fact]
    public void EqualityOnTheValueACaseBinds_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Box {
              Holds(Item: Auditable)
              Empty
            }
            pure Same(x: Box, y: Box): Boolean {
              return match x {
                Holds h => h == y
                Empty => false
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    /// <summary>The error path: a payload binder after a case and a name
    /// (#1241, D16) shadows an outer value of a trait type, so equality on
    /// it compares the payload's Integer and is not refused.</summary>
    [Theory]
    [InlineData("Holds h(a)")]
    [InlineData("Holds h { Count: a }")]
    public void APayloadBinderAfterACaseName_ShadowsAnOuterTraitValue_NotFlagged(string pattern)
    {
        var diagnostics = Analyze($$"""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Tally {
              Holds(Count: Integer)
              Empty
            }
            pure Counts(x: Tally, a: Auditable): Boolean {
              return match x {
                {{pattern}} => a == 1
                Empty => false
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void InequalityOnTraitTypedParams_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure DiffAudit(a: Auditable, b: Auditable): Boolean {
              return a != b;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void EqualityOnTraitTypedMemberAccess_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            shape Wrapper {
              View: Auditable
            }
            pure Cmp(x: Wrapper, y: Wrapper): Boolean {
              return x.View == y.View;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void EqualityOnNonTraitOperands_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            pure SameInt(a: Integer, b: Integer): Boolean {
              return a == b;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // Bug 1 (false negative): a transition arrow `check` condition is emitted
    // directly by TransitionEmitter, so trait `==`/`!=` there must be flagged
    // too — with the transition's parameter scope (params + the decl's fields).
    [Fact]
    public void EqualityInTransitionArrowCheck_OnTraitTypedParams_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq

            trait Auditable {
              Recorded: Integer
            }

            union Status {
              Draft
              Active
            }

            error FlowError {
              Bad
            }

            entity Order {
              Id: Uuid
              State: Status

              transitions on State {
                Go(a: Auditable, b: Auditable) {
                  Draft => Active
                    check a != b rejects FlowError.Bad
                }
              }
            }
            """);

        var diag = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Auditable", diag.Message);
        // Located at the arrow's `check a != b` condition.
        Assert.Equal(23, diag.Location.Line);
    }

    // Bug 2 (false positive): a lambda parameter shadows an outer binding of the
    // same name inside the lambda body. The lambda's `x` is untyped and not the
    // outer trait-typed `x`, so it must not be flagged.
    [Fact]
    public void EqualityInLambdaBody_ShadowingOuterTraitParam_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(x: Auditable, items: List<Integer>): Boolean {
              return items.any(x => x == 1);
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // The shadowing fix must not over-suppress: a genuine trait `==` in the
    // enclosing body (not shadowed by any lambda) is still flagged.
    [Fact]
    public void EqualityInEnclosingBody_AlongsideShadowingLambda_StillFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(a: Auditable, b: Auditable, items: List<Integer>): Boolean {
              return items.any(x => x == 1) && a == b;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // Verify/forall row equality (VerifyExpectation.ComparisonOp) is
    // not a BinaryExpr, so a `== value` row on a trait-returning function escaped
    // the walk and still degraded to interface reference equality. Now flagged at
    // the row when the function's success type is a trait.
    [Fact]
    public void EqualityInVerifyRow_OnTraitReturningFunction_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq

            trait Auditable {
              Recorded: Integer
            }

            shape Log : Auditable {
              Recorded: Integer
            }

            pure MakeAudit(n: Integer): Auditable
              verify "eq" {
                (5) == Log { Recorded: 5 }
              }
            {
              return Log { Recorded: n };
            }
            """);

        var diag = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Auditable", diag.Message);
        // Located at the verify row.
        Assert.Equal(13, diag.Location.Line);
    }

    [Fact]
    public void EqualityInVerifyRow_OnNonTraitReturningFunction_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            pure Clamp(v: Integer, lo: Integer, hi: Integer): Integer
              verify "eq" {
                (5, 0, 100) == 5
              }
            {
              return v;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // Member access whose receiver is itself trait-typed: `a.View` where `a` is a
    // trait and `View` is a trait-typed field on that trait. Field resolution must
    // look through TraitDecl fields, or the comparison is missed.
    [Fact]
    public void EqualityOnTraitFieldAccessedOffTraitValue_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Inner {
              Recorded: Integer
            }
            trait Outer {
              View: Inner
            }
            pure Cmp(a: Outer, b: Outer): Boolean {
              return a.View == b.View;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void EqualityOnNonTraitFieldAccessedOffTraitValue_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Outer {
              Count: Integer
            }
            pure Cmp(a: Outer, b: Outer): Boolean {
              return a.Count == b.Count;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A match-arm pattern binding shadows an outer trait-typed name of the same
    // name inside that arm; the binding is a local, not the outer trait, so it
    // must not be flagged (same treatment as lambda parameters).
    [Fact]
    public void EqualityInMatchArm_ShadowingOuterTraitBinding_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Inner {
              Recorded: Integer
            }
            union Maybe {
              Nothing
              Just(Value: Integer)
            }
            pure F(x: Inner, opt: Maybe): Boolean {
              return match opt {
                Maybe.Just(x) => x == 1
                Maybe.Nothing => false
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // The arm-binding fix must not over-suppress: a genuine trait `==` in an arm
    // whose binding does NOT shadow the operands is still flagged.
    [Fact]
    public void EqualityInMatchArm_NotShadowed_StillFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Inner {
              Recorded: Integer
            }
            union Maybe {
              Nothing
              Just(Value: Integer)
            }
            pure F(a: Inner, b: Inner, opt: Maybe): Boolean {
              return match opt {
                Maybe.Just(a) => a == 1
                Maybe.Nothing => a == b
              };
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A trait value copied through an unannotated local still degrades to
    // reference equality, so the alias type must be propagated through the let.
    [Fact]
    public void EqualityThroughUnannotatedLetAliasOfTrait_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(a: Auditable, b: Auditable): Boolean {
              let left = a;
              let right = b;
              return left == right;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void EqualityThroughUnannotatedLetAliasOfNonTrait_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            pure F(): Boolean {
              let x = 1;
              return x == 2;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A call whose declared return type is a trait: `GetAudit(a) == GetAudit(b)`
    // compares two trait-typed results — flagged.
    [Fact]
    public void EqualityOnTraitReturningCallResults_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            shape Log : Auditable {
              Recorded: Integer
            }
            pure GetAudit(n: Integer): Auditable {
              return Log { Recorded: n };
            }
            pure Cmp(a: Integer, b: Integer): Boolean {
              return GetAudit(a) == GetAudit(b);
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void EqualityOnNonTraitReturningCallResults_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            pure GetInt(n: Integer): Integer {
              return n;
            }
            pure Cmp(a: Integer, b: Integer): Boolean {
              return GetInt(a) == GetInt(b);
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // Projection init/when bodies are emitted via ExpressionEmitter too, so a
    // trait `==` comparing two trait-typed state fields there must be flagged.
    [Fact]
    public void EqualityInAFactsGuard_OnTraitTypedFields_ProducesTRULIC2079()
    {
        // Re-expressed from a projection handler's `let` (#744, D5): the
        // equality is a fact's guard over the shape's own fields.
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            shape Log : Auditable {
              Recorded: Integer
            }
            union Ev {
              Bumped(N: Integer)
            }
            shape Dash {
              Left: Auditable
              Right: Auditable
              transitions {
                init {
                  Left: Log { Recorded: 0 },
                  Right: Log { Recorded: 0 }
                }
                Ev {
                  Bumped(evt): _ => unchanged when Left == Right
                  Bumped(evt): _ => unchanged
                }
              }
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A match-arm payload binding of a trait-typed variant field must still be
    // flagged (dropping the binding to avoid shadowing must not discard its real
    // payload type).
    [Fact]
    public void EqualityOnTraitTypedMatchPayloadBinding_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Box {
              Empty
              Holds(Value: Auditable)
            }
            pure F(box: Box): Boolean {
              return match box {
                Box.Holds(x) => x == x
                Box.Empty => false
              };
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Fact]
    public void EqualityOnNonTraitMatchPayloadBinding_NotFlagged()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            union Box {
              Empty
              Holds(Value: Integer)
            }
            pure F(box: Box): Boolean {
              return match box {
                Box.Holds(x) => x == x
                Box.Empty => false
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A decision-table row binds its payload names exactly as a match arm does
    // (BoundSites threads both), and the emitter lowers both through one case.
    // So a trait-typed row binding is flagged, and a row binding of another
    // type shadows an outer trait-typed name of the same spelling.
    [Fact]
    public void EqualityOnTraitTypedTableRowBinding_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Box {
              Empty
              Holds(Value: Auditable)
            }
            pure F(box: Box): Boolean {
              return table (box) {
                (Box.Holds(x)) => x == x
                (_) => false
              };
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(11, diag.Location.Line);
    }

    // A row's pattern cells are evaluated in the enclosing scope, so a trait
    // comparison in a cell is still flagged.
    [Fact]
    public void EqualityOnTraitTypedOperand_InATableRowPatternCell_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(flag: Boolean, a: Auditable): Integer {
              return table (flag) {
                (a == a) => 1
                (_) => 2
              };
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(7, diag.Location.Line);
    }

    // The control: a match arm pattern is not walked. A comparison in a
    // pattern is a non-constant pattern, which #880 owns.
    [Fact]
    public void EqualityOnTraitTypedOperand_InAMatchArmPattern_IsNotWalked()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(flag: Boolean, a: Auditable): Integer {
              return match flag {
                a == a => 1
                _ => 2
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // `Some(x)` binds `x` as every other payload pattern does, so it shadows an
    // outer trait-typed `x` in a row and in an arm.
    [Theory]
    [InlineData("table (o) {\n    (Some(x)) => x == x\n    (_) => false\n  }")]
    [InlineData("match o {\n    Some(x) => x == x\n    _ => false\n  }")]
    public void EqualityOnSomeBinding_ShadowingATraitTypedName_NotFlagged(string body)
    {
        var diagnostics = Analyze($$"""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(o: Option<Integer>, x: Auditable): Boolean {
              return {{body}};
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    /// <summary>
    /// #1121: the rule reads each operand's type from the typed table, so a
    /// trait-typed `Some(x)` binder in an arm or a row, and a lambda parameter
    /// over a list of a trait, are each refused, as a trait-typed parameter is.
    /// </summary>
    [Theory]
    [InlineData("o: Option<Auditable>", "match o {\n    Some(x) => x == x\n    _ => false\n  }")]
    [InlineData("o: Option<Auditable>", "table (o) {\n    (Some(x)) => x != x\n    (_) => false\n  }")]
    [InlineData("xs: List<Auditable>", "xs.any(x => x == x)")]
    public void EqualityOnATraitTypedBinder_IsRefusedWhereverItIsBound(string parameter, string body)
    {
        var diagnostics = Analyze($$"""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F({{parameter}}): Boolean {
              return {{body}};
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    /// <summary>#1121: a binder of a scalar payload is no trait, whatever an
    /// outer name of the same spelling is.</summary>
    [Fact]
    public void EqualityOnAScalarSomeBinder_ShadowingATraitTypedName_IsNotRefused()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            pure F(o: Option<Integer>, x: Auditable): Boolean {
              return match o {
                Some(x) => x == x
                _ => false
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    [Theory]
    [InlineData("Holds(Value: Integer)", "x: Auditable")]
    [InlineData("Holds(Value: Integer)", "y: Integer")]
    public void EqualityOnNonTraitTableRowBinding_NotFlagged(string variant, string parameter)
    {
        var diagnostics = Analyze($$"""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Box {
              Empty
              {{variant}}
            }
            pure F(box: Box, {{parameter}}): Boolean {
              return table (box) {
                (Box.Holds(x)) => x == x
                (_) => false
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A `check`'s rejection payload is emitted by FunctionEmitter, so trait `==`
    // in the rejects expression (not just the condition) must be flagged.
    [Fact]
    public void EqualityInCheckRejectsPayload_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            error CmpError {
              Bad(Flag: Boolean)
            }
            pure F(a: Auditable, b: Auditable, n: Integer): Integer
              rejects CmpError
              check n > 0 rejects CmpError.Bad { Flag: a == b }
            {
              return 0;
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A transition arrow's `with`-update value is emitted via ExpressionEmitter,
    // so trait `==` computed into a with-update must be flagged.
    [Fact]
    public void EqualityInTransitionWithUpdate_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Status {
              Draft
              Active
            }
            entity Order {
              Id: Uuid
              State: Status
              Flag: Boolean
              transitions on State {
                Go(a: Auditable, b: Auditable) {
                  Draft => Active
                    with { Flag: a == b }
                }
              }
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A transition arrow's target-variant payload is emitted via ExpressionEmitter
    // too, so trait `==` computed into a target payload must be flagged.
    [Fact]
    public void EqualityInTransitionTargetPayload_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            union Status {
              Draft
              Done(Flag: Boolean)
            }
            entity Order {
              Id: Uuid
              State: Status
              transitions on State {
                Go(a: Auditable, b: Auditable) {
                  Draft => Done(a == b)
                }
              }
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // A constrained type alias's `check` is emitted as validation; trait `==`
    // there (here via trait-returning calls) must be flagged too.
    [Fact]
    public void EqualityInTypeAliasCheck_ProducesTRULIC2079()
    {
        var diagnostics = Analyze("""
            module Test.Eq
            trait Auditable {
              Recorded: Integer
            }
            shape Log : Auditable {
              Recorded: Integer
            }
            error GateError {
              Bad(Reason: String)
            }
            pure GetA(): Auditable {
              return Log { Recorded: 0 };
            }
            type Gate: Boolean
              check GetA() == GetA() rejects GateError.Bad { Reason: "bad" }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // Locks the #397 case-1 decision: two traits requiring the same field at
    // incompatible types is
    // unsatisfiable whether or not the field is declared, so with NO such field
    // and NO `implement` mapping the correct output is one actionable TRULIC2080
    // (naming both traits and both types) — never a per-trait missing/mismatch
    // ping-pong. Gating on existence would reintroduce exactly that ping-pong.
    [Fact]
    public void CrossTraitConflict_FieldAbsentAndIncompatible_ReportsSingleConflict_NotPingPong()
    {
        var diagnostics = TypeCheck("""
            module Test.Traits
            trait Auditable {
              Recorded: Decimal
            }
            trait Scheduled {
              Recorded: Integer
            }
            shape Event : Auditable, Scheduled {
              Name: String
            }
            """);

        var conflict = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.CrossTraitFieldConflict);
        Assert.Contains("'Auditable'", conflict.Message);
        Assert.Contains("'Scheduled'", conflict.Message);
        Assert.Contains("'Recorded'", conflict.Message);
        Assert.Contains("Decimal", conflict.Message);
        Assert.Contains("Integer", conflict.Message);

        // No per-trait ping-pong: the conflict is the only diagnostic for the
        // shared field — the missing-field TraitNotSatisfied is suppressed.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        Assert.Single(diagnostics);
    }

    // A match over a rejecting call is the handling form (language reference
    // §4.2): a bare binding takes the success value and a kind's payload
    // binding takes its field. Each is typed as the non-handling arms are, so
    // a trait-typed one still refuses `==`.
    private const string HandlingFormLibrary = """
        module Test.Eq
        trait Auditable {
          Recorded: Integer
        }
        error Fault {
          Bad(Value: Auditable)
        }
        pure Keep(a: Auditable): Auditable
          rejects Fault
          check a.Recorded > 0 rejects Fault.Bad(a)
        {
          return a;
        }
        pure Count(a: Auditable): Integer
          rejects Fault
          check a.Recorded > 0 rejects Fault.Bad(a)
        {
          return a.Recorded;
        }
        """;

    [Fact]
    public void EqualityOnTraitTypedSuccessBinding_OverTheHandlingForm_ProducesTRULIC2079()
    {
        var diagnostics = Analyze(HandlingFormLibrary + """

            pure F(a: Auditable): Boolean {
              return match Keep(a) {
                Bad(_) => false
                v => v == v
              };
            }
            """);

        var d = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(23, d.Location.Line);
    }

    [Theory]
    [InlineData("Bad(v) => v == v")]
    [InlineData("Bad { Value: v } => v == v")]
    [InlineData("Fault.Bad(v) => v == v")]
    public void EqualityOnTraitTypedKindPayloadBinding_OverTheHandlingForm_ProducesTRULIC2079(string arm)
    {
        var diagnostics = Analyze(HandlingFormLibrary + $$"""

            pure F(a: Auditable): Boolean {
              return match Count(a) {
                {{arm}}
                n => n > 0
              };
            }
            """);

        var d = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(22, d.Location.Line);
    }

    [Fact]
    public void EqualityOnANonTraitSuccessBinding_OverTheHandlingForm_NotFlagged()
    {
        var diagnostics = Analyze(HandlingFormLibrary + """

            pure F(a: Auditable): Boolean {
              return match Count(a) {
                Bad(_) => false
                n => n == 3
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
    }

    // The kind arms' error union is the one the callee declares, read in its
    // module. The consumer below does not import it, and in the second cell
    // declares a union of the same name whose `Bad` carries an Integer.
    [Theory]
    [InlineData("", "Bad(v) => v == v", 8)]
    [InlineData("error Fault {\n  Bad(Value: Integer)\n}\n", "Test.Eq.Fault.Bad(v) => v == v", 11)]
    public void EqualityOnTraitTypedKindPayloadBinding_OverAnUnimportedErrorUnion_ProducesTRULIC2079(
        string local, string arm, int line)
    {
        var consumer = $$"""
            module Test.App

            import Test.Eq { Count, Auditable }

            {{local}}
            pure F(a: Auditable): Boolean {
              return match Count(a) {
                {{arm}}
                n => n > 0
              };
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(HandlingFormLibrary), TrulicParser.Parse(consumer)]).Diagnostics;

        var d = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(line, d.Location.Line);
    }

    // The success binding takes the callee's success type as it is bound in
    // the callee's module: a consumer that does not import the trait, or
    // declares a shape of the same name, still compares a trait.
    private const string TraitReturningLibrary = """
        module Test.Found
        trait Auditable {
          Recorded: Integer
        }
        shape Log : Auditable {
          Recorded: Integer
        }
        error Fault {
          Bad
        }
        pure Find(n: Integer): Auditable
          rejects Fault
          check n > 0 rejects Fault.Bad
        {
          return Log { Recorded: n };
        }
        """;

    [Theory]
    [InlineData("", 9)]
    [InlineData("shape Auditable {\n  Recorded: Integer\n}\n", 12)]
    public void EqualityOnATraitTypedSuccessBinding_OfAnUnimportedTrait_ProducesTRULIC2079(string local, int line)
    {
        var consumer = $$"""
            module Test.App

            import Test.Found { Find }

            {{local}}
            pure F(n: Integer): Boolean {
              return match Find(n) {
                Bad => false
                v => v == v
              };
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(TraitReturningLibrary), TrulicParser.Parse(consumer)]).Diagnostics;

        var d = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(line, d.Location.Line);
    }
}
