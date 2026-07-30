using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #612: a variant of one union used as a VALUE where another union's type is
/// required — a <c>with</c>-update field, a <c>return</c>, a construction
/// field, a call argument against a union-typed parameter, a variant payload
/// field. Analysis used to accept it and the author saw only a raw Roslyn
/// CS0029/CS1503 over generated C#. TRULIC2099 turns that into one located
/// compile-time error naming the variant, its owning union, and the required
/// union.
/// </summary>
public class ForeignVariantValueTests
{
    /// <summary>Runs the checker directly over the PARSED (un-rewritten) AST.</summary>
    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return new TypeChecker(symbols).Check(module).ToList();
    }

    private static List<Diagnostic> Foreign(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue).ToList();

    /// <summary>
    /// Runs the full semantic pipeline, so the checker sees the REWRITTEN AST.
    /// Both forms must diagnose identically.
    /// </summary>
    private static List<Diagnostic> ForeignViaSemanticAnalyzer(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue)
            .ToList();
    }

    private const string Preamble = """
        module Test.ForeignValue
        union Other {
          Draft
          Active
          Nix
        }
        union Status {
          Draft
          Active
        }
        shape Doc {
          S: Status
        }
        """;

    // -----------------------------------------------------------------------
    // The issue repro: `with`-update and `return`
    // -----------------------------------------------------------------------

    [Fact]
    public void ReturnPosition_ForeignVariant_ProducesDiagnostic_NamingAllThreeSymbols()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            """));

        Assert.Equal("TRULIC2099", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The variant, the union it really belongs to, and the required union.
        Assert.Contains("'Draft'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Status'", diag.Message, StringComparison.Ordinal);
        // …plus the position, so the site is findable.
        Assert.Contains("'Make'", diag.Message, StringComparison.Ordinal);
        // Located at the offending value, not the statement head.
        Assert.Equal(15, diag.Location.Line);
        Assert.Equal(10, diag.Location.Column);
    }

    [Fact]
    public void ReturnMessage_IsPinnedWhole()
    {
        // The message is the check's whole output surface: pin every character.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            """));
        Assert.Equal(
            "Value 'Draft' is a variant of 'Other', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
    }

    [Fact]
    public void WithUpdateMessage_IsPinnedWhole()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
        Assert.True(diag.Location.Column > 0, "column must be populated");
    }

    [Fact]
    public void ConstructField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Doc {
              return Doc { S: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
    }

    [Fact]
    public void CallArgument_AgainstUnionTypedParameter_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Weight(s: Status): Integer {
              return 1;
            }
            pure Use(flag: Boolean): Integer {
              return Weight(Other.Nix);
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Weight'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(18, diag.Location.Line);
    }

    [Fact]
    public void PositionalPayloadField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Status)
            }
            pure Make(flag: Boolean): Wrap {
              return Wrap.Boxed(Other.Nix);
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of payload field "
            + "'Inner' of variant 'Wrap.Boxed'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
    }

    [Fact]
    public void NamedRecordPayloadField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Status)
            }
            pure Make(flag: Boolean): Wrap {
              return Wrap.Boxed { Inner: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of payload field "
            + "'Inner' of variant 'Wrap.Boxed'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
    }

    [Fact]
    public void ErrorUnionVariant_InPlainUnionPosition_IsTheSameRefusal()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            error Rej {
              Nope
            }
            pure Make(flag: Boolean): Status {
              return Rej.Nope;
            }
            """));
        Assert.Equal(
            "Value 'Nope' is a variant of 'Rej', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
    }

    [Fact]
    public void EveryOffendingSite_IsReported_NotJustTheFirst()
    {
        // The full #612 probe shape: a `with` update AND a `return`, plus a
        // construction field — one diagnostic per bad site, exact counts.
        var diags = Foreign(Preamble + """

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            pure Build(flag: Boolean): Doc {
              return Doc { S: Other.Nix };
            }
            """);

        Assert.Equal(3, diags.Count);
        Assert.Equal([15, 18, 21], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, d.Code));
        Assert.All(diags, d => Assert.True(d.Location.Column > 0, "column must be populated"));
    }

    [Fact]
    public void SurfacedBySemanticAnalyzer_OverRewrittenAst()
    {
        var diags = ForeignViaSemanticAnalyzer(Preamble + """

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal([15, 18], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());
    }

    // -----------------------------------------------------------------------
    // Non-overridable severity (band 2 by numeric range)
    // -----------------------------------------------------------------------

    [Fact]
    public void ForeignUnionVariantValue_IsNonOverridable()
    {
        // Band membership is by numeric RANGE, not an explicit code list: only
        // the three deliberately-overridable band-2 codes are named in the
        // dogfooded ConfigSeverityPolicy, and everything else in band 2 falls
        // through its `(2, _) => false` row. Pinned through the policy function
        // itself because a renumber is exactly the edit that can silently move
        // a code out of its band — and a severity knob here would ship
        // uncompilable host code.
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.ForeignUnionVariantValue));

        // The band the code actually sits in, so the two cannot drift apart.
        Assert.StartsWith("TRULIC2", DiagnosticCodes.ForeignUnionVariantValue, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Silence: same-union values in every position
    // -----------------------------------------------------------------------

    [Fact]
    public void SameUnionValues_InEveryPosition_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Status)
            }
            pure Weight(s: Status): Integer {
              return 1;
            }
            pure Bump(d: Doc): Doc {
              return d with { S: Status.Active };
            }
            pure Make(flag: Boolean): Status {
              return Status.Draft;
            }
            pure Build(flag: Boolean): Doc {
              return Doc { S: Status.Active };
            }
            pure Use(flag: Boolean): Integer {
              return Weight(Status.Draft);
            }
            pure Box(flag: Boolean): Wrap {
              return Wrap.Boxed(Status.Draft);
            }
            pure BoxNamed(flag: Boolean): Wrap {
              return Wrap.Boxed { Inner: Status.Active };
            }
            """));
    }

    [Fact]
    public void ErrorUnionVariant_InItsOwnErrorPosition_StaysSilent()
    {
        // A reject payload names the declared error union's own variant — the
        // payload-field walk over the reject's construction must stay silent.
        Assert.Empty(Foreign("""
            module Test.ForeignValue
            error Rej {
              Deep(Code: Integer)
            }
            pure Guarded(n: Integer): Integer
              rejects Rej
            {
              if (n == 0) {
                reject Rej.Deep(7);
              }
              return n;
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Honest declines — determine positively, or stay silent
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasTypedTarget_Declines()
    {
        // The alias resolves to the ALIAS name, which is not a union entry —
        // same decline as the pattern analyzer's (TRULIC2098). The gap is
        // deliberate and documented; this pin keeps it a decision, not drift.
        Assert.Empty(Foreign(Preamble + """

            type StatusAlias: Status

            pure Make(flag: Boolean): StatusAlias {
              return Other.Draft;
            }
            """));
    }

    [Fact]
    public void ValuePath_RootedAtAnInScopeBinding_IsNotAVariantReference()
    {
        // `d.S` is a member path on the parameter, not a variant reference —
        // even though a union field is being read. Nothing may fire.
        Assert.Empty(Foreign(Preamble + """

            pure Copy(d: Doc): Doc {
              return d with { S: d.S };
            }
            """));
    }

    [Fact]
    public void BindingNamedLikeAUnion_ShadowsTheUnionQualifier()
    {
        // An (unusual but legal) binding named `Other` makes `Other.S` a member
        // path on the binding, not a variant reference of the union `Other`.
        Assert.Empty(Foreign(Preamble + """

            pure Pick(Other: Doc): Status {
              return Other.S;
            }
            """));
    }

    [Fact]
    public void VariantTheNamedUnionDoesNotDeclare_Declines_LeftTo592()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Other.Ghost;
            }
            """));
    }

    [Fact]
    public void BareVariantName_Declines()
    {
        // An unqualified name has no positively-attributable owner; the value
        // check never scans visible unions for it (the bare spelling is
        // resolved — or refused — by name resolution, not by this rule).
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Nix;
            }
            """));
    }

    [Fact]
    public void CallResultValue_Declines_NeverGuessesTheUnion()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Pick(flag: Boolean): Other {
              return Other.Draft;
            }
            pure Make(flag: Boolean): Status {
              return Pick(flag);
            }
            """));
    }

    [Fact]
    public void ShapeQualifiedPath_IsNotAVariantReference()
    {
        Assert.Empty(Foreign(Preamble + """

            shape Box {
              Width: Integer
            }
            pure Make(flag: Boolean): Status {
              return Box.Width;
            }
            """));
    }

    [Fact]
    public void NonUnionRequiredType_Declines()
    {
        // The required side is an Integer — no union domain, nothing to judge,
        // even though the value IS a union variant (that mismatch is not this
        // rule's claim).
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Integer {
              return Other.Draft;
            }
            """));
    }

    [Fact]
    public void ValueFlowingThroughAMatchExpression_Declines()
    {
        // The arm bodies are not direct variant references of the return — the
        // check judges only directly-placed values. The foreign variant inside
        // still reaches codegen (documented residual); what is pinned here is
        // that no FALSE diagnostic fires on the legal same-union arms.
        Assert.Empty(Foreign(Preamble + """

            pure Make(s: Status): Status {
              return match s {
                Status.Draft => Status.Active
                _ => Status.Draft
              };
            }
            """));
    }

    [Fact]
    public void DataOnlyModule_LowersNoCodeRoot_AndYieldsNothing()
    {
        Assert.Empty(Foreign(Preamble));
    }

    // -----------------------------------------------------------------------
    // Let-shadowing: the binder's threaded scope, not the root scope
    // -----------------------------------------------------------------------

    [Fact]
    public void LetShadowedBase_UsesTheInnerBinding_NotTheParameter()
    {
        // `d` is rebound by a `let` to a shape with an `Other`-typed field, so
        // the update is correct and must not be flagged against `Doc`.
        Assert.Empty(Foreign(Preamble + """

            shape OtherDoc {
              S: Other
            }
            pure Bump(d: Doc, o: OtherDoc): OtherDoc {
              let d = o;
              return d with { S: Other.Active };
            }
            """));
    }

    [Fact]
    public void ImportedUnion_ResolvesAcrossModules()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib

            union Status {
              Draft
              Active
            }

            shape Doc {
              S: Status
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Lib { Status, Doc }

            union Other {
              Active
            }

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            """);
        var result = SemanticAnalyzer.Analyze([lib, consumer]);
        var diag = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Contains("'Active'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Status'", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Transition-arrow with-updates (PR #624 review, finding 1)
    // -----------------------------------------------------------------------

    private const string TransitionPreamble = """
        module Test.ForeignValue
        union Other {
          Nix
        }
        union Ev {
          Reset
          Bump
        }
        union Lvl {
          Low
          High
        }
        """;

    [Fact]
    public void TransitionArrowWithUpdate_ForeignVariant_IsDiagnosed()
    {
        // The arrow's `with { Level: Other.Nix }` writes a DIFFERENT union's
        // variant into the Lvl-typed field; TransitionEmitter splices it
        // verbatim into `self with { Level = … }`, so without this check the
        // author saw a raw CS0029 over the generated transition method.
        var diag = Assert.Single(Foreign(TransitionPreamble + """

            shape Doc {
              State: Ev
              Level: Lvl

              transitions on State {
                Go() {
                  Reset => Bump
                    with { Level: Other.Nix }
                }
              }
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Lvl' — the declared union of field 'Level' "
            + "of 'Doc'. The value can never be a 'Lvl'; use a variant of 'Lvl'.",
            diag.Message);
        Assert.Equal(20, diag.Location.Line);
        Assert.True(diag.Location.Column > 0, "column must be populated");
    }

    [Fact]
    public void TransitionArrowWithUpdate_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(TransitionPreamble + """

            shape Doc {
              State: Ev
              Level: Lvl

              transitions on State {
                Go(next: Lvl) {
                  Reset => Bump
                    with { Level: Lvl.High }
                  Bump => Bump
                    with { Level: next }
                }
              }
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Verify-row inputs (PR #624 review, finding 2)
    // -----------------------------------------------------------------------

    [Fact]
    public void VerifyRowInput_ForeignVariant_AgainstUnionTypedParameter_IsDiagnosed()
    {
        // A verify row's inputs are the subject application's arguments; the
        // manifest emitter splices them verbatim into `Weight(Other.Nix)`, so
        // without this check the mismatch surfaced as a raw CS1503 over the
        // generated verify manifest.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Weight(s: Status): Integer
              verify "smoke" {
                (Other.Nix) is 1
              }
            {
              return 1;
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Weight'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void VerifyRowInput_NestedConstructionField_ForeignVariant_IsDiagnosed()
    {
        // The foreign variant sits INSIDE a construction in the input, not at
        // the argument's top level — the same construction-field rule applies
        // within verify inputs.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Bump(d: Doc): Doc
              verify "smoke" {
                (Doc { S: Other.Active }) is { S: Status.Active }
              }
            {
              return d with { S: Status.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void VerifyRowInputs_SameUnion_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Weight(s: Status): Integer
              verify "smoke" {
                (Status.Draft) is 1
                (Status.Active) is 1
              }
            {
              return 1;
            }
            pure Bump(d: Doc): Doc
              verify "smoke" {
                (Doc { S: Status.Draft }) is { S: Status.Active }
              }
            {
              return d with { S: Status.Active };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Code roots beyond a function body
    // -----------------------------------------------------------------------

    [Fact]
    public void ForeignVariantValue_InAProjectionHandler_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign("""
            module Test.ForeignValue
            union Other {
              Nix
            }
            union Ev {
              Reset
              Bump
            }
            shape Counter {
              Latest: Ev
            }
            projection Counter handles Ev {
              init {
                Latest: Ev.Reset,
              }

              when Bump(e) {
                return state with { Latest: Other.Nix };
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, diag.Code);
        Assert.Contains("'Nix'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Ev'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(18, diag.Location.Line);
    }
}
