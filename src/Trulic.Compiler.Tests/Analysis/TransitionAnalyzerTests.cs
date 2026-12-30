using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Analysis;

public class TransitionAnalyzerTests
{
    private static string History(string step) => $$"""
        module Test.Steps
        union Light {
          Off
          On
          transitions {
            using [Moment]
            Make: init => Off
            Switch: Off => On
            verify "steps" {
              Make(Moment: "2026-01-01T00:00:00Z") == Off
              {{step}}
            }
          }
        }
        contextual Now(): Instant using [Moment] {
          return Moment
          verify "time" { (Moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z" }
        }
        """;

    [Theory]
    [InlineData("then Make(Moment: \"2026-01-01T00:00:00Z\") == Off", "TRULIC2128",
        "A creation command cannot take the state from a previous step.")]
    [InlineData("and Now(Moment: \"2026-01-01T00:00:00Z\") == \"2026-01-01T00:00:00Z\"", "TRULIC2002",
        "Use a pure or contextual query that takes 'Light' first after `and`. Check 'Now'.")]
    public void CarriedStateCannotSupplyACapability(string step, string code, string message)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(History(step))]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, 11, 7, message), (error.Code, error.Location.Line, error.Location.Column, error.Message));
    }

    [Theory]
    [InlineData("Switch", "On", false)]
    [InlineData("Make", "Off", true)]
    public void AStepLabelsOnlyTheWrittenCapability(string command, string expected, bool creation)
    {
        var source = History($"""then {command}("2026-01-01T00:00:00Z") == {expected}""");
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(creation ? ["TRULIC2128", "TRULIC2217"] : new[] { "TRULIC2217" }, errors.Select(d => d.Code).Order());
        var result = Assert.Single(VerifyRowLabelRewriter.Rewrite([source]));
        Assert.Equal(1, result.Applied);
        Assert.Equal(History($"""then {command}(Moment: "2026-01-01T00:00:00Z") == {expected}"""), result.Output);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(result.Output)]);
        Assert.Equal(creation ? ["TRULIC2128"] : Array.Empty<string>(),
            analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
    }

    [Theory]
    [InlineData("and IsDraft(1) == 12")]
    [InlineData("and IsDraft(\"text\") == true")]
    [InlineData("and IsDraft() == true")]
    [InlineData("and Unknown() == true")]
    [InlineData("then Pay(1) == Order.Paid")]
    [InlineData("then Missing == Order.Paid")]
    public void InvalidStepsFailAtTheSource(string step)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Shop
            union Order {
              Draft
              Paid
              transitions {
                init Draft
                Pay: Draft => Paid
                verify "history" {
                  Pay(Order.Draft) == Order.Paid
                  {{step}}
                }
              }
            }
            pure IsDraft(order: Order, n: Integer): Boolean {
              return order == Order.Draft
              verify "draft" { (Order.Draft, 1) == true }
            }
            """)]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, d => Assert.Equal(10, d.Location.Line));
    }

    [Fact]
    public void ConditionalRejection_BareCaseNeedsItsOwner()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Clause
            error E { Bad, Worse }
            union Light {
              Off
              On
              transitions {
                Go(x: Integer): Off => On check x > 0 rejects x == 0 ? Bad : E.Worse
              }
            }
            """)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2095", 7, 60), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("transition 'Go' rejects 'Bad', which names no error type; "
            + "a member of a declared error is written with its type", error.Message);
        Assert.Equal("write `E.Bad`", error.Help);
    }

    [Theory]
    [InlineData("Pick(x)", null, 0, null)]
    [InlineData("x < -5 ? E.Bad : Pick(x)", null, 0, null)]
    [InlineData("Picked(E.Bad)", null, 0, null)]
    [InlineData("Count(x)", "TRULIC2103", 0, "Rejection 'Count' in transition 'Go' reads a value of type 'Integer', "
        + "which is not a declared error; a transition rejects with a declared error.")]
    [InlineData("Oops(1)", "TRULIC2095", 0, "transition 'Go' rejects 'Oops', which names no error type; "
        + "a member of a declared error is written with its type")]
    [InlineData("x == 0 ? Oops(1) : Pick(x)", "TRULIC2095", 9, "transition 'Go' rejects 'Oops', which names no error type; "
        + "a member of a declared error is written with its type")]
    [InlineData("Light(x)", "TRULIC2095", 0, "transition 'Go' rejects 'Light', which names no error type; "
        + "a member of a declared error is written with its type")]
    [InlineData("Risky(x)", "TRULIC2141", 0, "Transition 'Go' of union 'Light' calls 'Risky' (which rejects 'F') in its rejection, "
        + "which is lowered as a value and cannot carry the call's effect; call a function that neither rejects nor emits")]
    public void TransitionRejection_ReadsACallToADeclaredFunctionAsAValue(
        string rejection, string? code, int offset, string? message)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Clause
            error E { Bad, Worse, Oops(Code: Integer) }
            pure Pick(x: Integer): E { return x == 0 ? E.Bad : E.Worse }
            pure Count(x: Integer): Integer { return x }
            type Picked: E
            error F { Far }
            pure Risky(x: Integer): E
              rejects F
              check x > -10 rejects F.Far
            {
              return E.Bad

              verify "far" {
                (0) == E.Bad
                (-10) rejects F.Far
              }
            }
            union Light {
              Off
              On
              transitions {
                Go(x: Integer): Off => On check x > 0 rejects {{rejection}}
              }
            }
            """)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        if (code is null)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal((code, 22, 51 + offset), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("Other.Awful", "Other", "TRULIC2056")]
    [InlineData("1", "Integer", "TRULIC2103")]
    public void ConditionalRejection_ReportsIncompatibleBranches(string alternative, string type, string code)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Clause
            error E { Bad }
            error Other { Awful }
            union Light {
              Off
              On
              transitions {
                Go(x: Integer): Off => On check x > 0 rejects x == 0 ? E.Bad : {{alternative}}
              }
            }
            """)]);
        var error = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, 8, 68), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal($"The branches of the rejection in transition 'Go' give 'E' and '{type}'. "
            + "Each branch must give a member of the same declared error.", error.Message);
    }

    private static string GenericBox(string row) => $$"""
        module Test.GenericUnion

        union Box<T> {
          Empty
          Full(V: T)

          transitions {
            Make: init => Empty
            Fill(v: T): Empty => Full(v)
            Reset: Full => Empty

            verify "rows" {
              {{row}}
            }
          }
        }
        """;

    [Theory]
    [InlineData("Fill(Empty, 1) == Full(1)")]
    [InlineData("Fill(Box.Empty, 1) == Box.Full(1)")]
    [InlineData("Fill(Full(2), 1) rejects NotAllowed")]
    public void GenericUnionBlock_ARowWhoseValuesPinT_AnalysesClean(string row)
    {
        // #744 C5 (option A): `1` at the slot `v: T` pins `T = Integer`, so
        // the row runs `Box<Integer>` and the state and the expected value
        // are read at that instance (#1241 D2 inference).
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericBox(row))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("Make() == Box.Empty")]
    [InlineData("Make() == Empty")]
    [InlineData("Make() rejects NotAllowed")]
    // The expectation alone does not pin the row: it is read at the
    // instantiation the inputs name (review C5 N4).
    [InlineData("Make() == Full(1)")]
    // A receiver whose variant carries no `T` pins nothing either, and the
    // refusal is the row's, not the receiver's (review C5 N1).
    [InlineData("Reset(Empty) rejects NotAllowed")]
    [InlineData("Reset(Empty) == Empty")]
    public void GenericUnionBlock_ARowNothingPins_KeepsALocatedRefusal(string row)
    {
        // Nothing in the row fixes `T`: the row stays refused, once, at the
        // row, and the message says what would fix it.
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericBox(row))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentsNotSpelled, hit.Code);
        Assert.Contains("pins `T`", hit.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(13, 7), hit.Location);
    }

    private static string GenericPair(string row) => $$"""
        module Test.GenericPair

        union Pair<A, B> {
          Empty
          Left(X: A)
          Right(Y: B)

          transitions {
            SetL(a: A): Empty => Left(a)
            Set(a: A, b: B): Empty => Right(b)
            Back: Left => Empty

            verify "rows" {
              {{row}}
            }
          }
        }
        """;

    [Fact]
    public void GenericUnionBlock_TwoParameters_PinnedByTheArguments_AnalyseClean()
    {
        // Review C5 N4: each parameter is pinned by the argument at its slot.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericPair("Set(Empty, 1, \"x\") == Right(\"x\")"))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void GenericUnionBlock_APartialPin_NamesOnlyTheParameterStillUnpinned()
    {
        // Review C5 N1: `1` at `a: A` pins `A`; only `B` is left to name.
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericPair("SetL(Empty, 1) == Left(1)"))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentsNotSpelled, hit.Code);
        Assert.Equal(
            "A verify row of union 'Pair<A, B>' cannot name the instantiation it runs: nothing in `SetL(Empty, 1)` pins `B`; "
            + "pass a value of `B` to a parameter typed by it, or start from a state whose payload holds one",
            hit.Message);
        Assert.Equal(new SourceLocation(14, 7), hit.Location);
    }

    [Theory]
    [InlineData("Reset(Full { V: 2 }) == Empty")]
    [InlineData("Reset(Box.Full { V: 2 }) == Empty")]
    [InlineData("Fill(Empty, 1) == Full { V: 1 }")]
    public void GenericUnionBlock_ABraceWrittenState_PinsT(string row)
    {
        // Review C5 N3, with #1241 D2 (75b67080): a brace-form variant infers
        // its type arguments by field name, so `Full { V: 2 }` pins
        // `T = Integer` as `Full(2)` does.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericBox(row))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("Fill(Full(\"x\"), 1) rejects NotAllowed")]
    [InlineData("Fill(Full(2), \"x\") rejects NotAllowed")]
    [InlineData("Fill(Empty, 1) == Full(\"x\")")]
    public void GenericUnionBlock_APayloadTheInstanceDoesNotHold_IsTRULIC2115(string row)
    {
        // Review C5 B2, with #1241 D2 (75b67080): the argument pins the
        // instance, and a payload of another scalar is refused against it
        // rather than reaching the host compiler (CS1503 before).
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericBox(row))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, hit.Code);
        Assert.Equal(13, hit.Location.Line);
    }

    [Fact]
    public void GenericUnionBlock_AListOfT_PinsT()
    {
        // Review C5 N2: `[1]` at `xs: List<T>` pins `T = Integer`.
        var module = TrulicParser.Parse("""
            module Test.GenericList

            union Bag<T> {
              Empty
              Items(Xs: List<T>)

              transitions {
                Put(xs: List<T>): Empty => Items(xs)

                verify "rows" {
                  Put(Empty, [1]) == Items([1])
                }
              }
            }
            """);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void GenericUnionBlock_ARowNothingPins_IsTRULIC2145_WhenNoValueInItIsUnpinned()
    {
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(GenericBox("Make() rejects NotAllowed"))]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentsNotSpelled, hit.Code);
        Assert.Equal(
            "A verify row of union 'Box<T>' cannot name the instantiation it runs: nothing in `Make()` pins `T`; "
            + "pass a value of `T` to a parameter typed by it",
            hit.Message);
        Assert.Equal(new SourceLocation(13, 7), hit.Location);
    }

    [Fact]
    public void AnErrorMemberNamedNotAllowed_InTheBlocksChannel_Produces_TRULIC2003()
    {
        // #744: a row's bare `rejects NotAllowed` is the block's refusal; a
        // member of that name would be shadowed in every row.
        var module = TrulicParser.Parse("""
            module Test.Reserved

            error OrderError {
              NotAllowed
              Late
            }

            union Status {
              Draft
              Shipped

              transitions {
                init Draft
                Ship(onTime: Boolean): Draft => Shipped
                  check onTime rejects OrderError.NotAllowed
              }
            }
            """);
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Equal(
            "Error 'OrderError' declares a member 'NotAllowed', and the transitions in union 'Status' "
            + "reject with 'OrderError'; `NotAllowed` is the block's own refusal, so the name is taken twice",
            hit.Message);
    }

    [Fact]
    public void AnErrorMemberNamedNotAllowed_OutsideAnyBlocksChannel_IsSilent()
    {
        var module = TrulicParser.Parse("""
            module Test.Reserved

            error OrderError {
              NotAllowed
            }

            union Status {
              Draft
              Shipped

              transitions {
                init Draft
                Ship: Draft => Shipped
              }
            }
            """);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void UnionBlock_WithClause_Produces_TRULIC2010()
    {
        // #744: a union's own block moves the union value; a `with` has no
        // field to set, and the emitter would drop it.
        var module = TrulicParser.Parse("""
            module Test.UnionWith

            union Status {
              Draft
              Shipped

              transitions {
                init Draft
                Ship: Draft => Shipped
                  with { Note: "sent" }
              }
            }
            """);
        var hit = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.InvalidFieldAccess);
        Assert.Equal(
            "Transition 'Ship' in union 'Status' sets 'Note' with `with`, but a union's own transitions "
            + "have no fields to set: the state is the union value",
            hit.Message);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(10, hit.Location.Line);
    }

    [Fact]
    public void ModeledConditionalDecline_DoesNotReviveAnArmNameUnionGuess()
    {
        var module = TrulicParser.Parse("""
            module Test.ModeledDecline

            union Alpha { X, Y, Z }

            pure Owned(flag: Boolean, left: Alpha, right: Alpha): String
            {
              let selected = flag ? left : right
              return match selected {
                X => "x"
                Y => "y"
              }

              verify "sample" { (true, Alpha.X, Alpha.Y) == "x" }
            }

            pure Mismatch(flag: Boolean): String
            {
              let mixed = flag ? 1 : "s"
              return match mixed {
                X => "x"
                Y => "y"
              }

              verify "sample" { (true) == "x" }
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("Match on 'Alpha' does not cover variant 'Z'", diagnostic.Message);
        Assert.Equal(new SourceLocation(8, 10), diagnostic.Location);
    }

    [Fact]
    public void ModeledConditionalDecline_SurvivesAliasCaptureAndLaterShadowing()
    {
        var module = TrulicParser.Parse("""
            module Test.ShadowedProvenance

            union Alpha { X, Y, Z }

            pure ThroughAliasThenShadow(flag: Boolean): String {
              let source = flag ? 1 : "s"
              let selected = source
              let source = 1
              return match selected { X => "x", Y => "y" }
            }
            pure Known(value: Alpha): String {
              let source = value
              let selected = source
              let source = 1
              return match selected { X => "x", Y => "y" }
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("Match on 'Alpha' does not cover variant 'Z'", diagnostic.Message);
        Assert.Equal(new SourceLocation(15, 10), diagnostic.Location);
    }

    private static (ShapeDeclarationSyntax Shape, SymbolTable Symbols) ParseShapeWithUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Transitions is not null);
        return (shape, symbols);
    }

    [Fact]
    public void Exhaustive_NoWarnings()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Draft
              Active
            }
            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                Deactivate {
                  Active => Draft
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.Empty(diags);
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void StateWithoutOutgoingArrows_IsTerminal_NoDiagnostic(string declarationKind)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Trans
            union Status {
              Draft
              Active
              Archived
            }
            {{declarationKind}} Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var diags = module.Declarations[^1] switch
        {
            ShapeDeclarationSyntax shape => TransitionAnalyzer.CheckExhaustiveness(shape, symbols),
            EntityDeclarationSyntax entity => TransitionAnalyzer.CheckExhaustiveness(entity, symbols),
            _ => throw new InvalidOperationException()
        };
        Assert.Empty(diags);
    }

    [Fact]
    public void BracketedMultiSource_CoversAll_NoWarnings()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Draft
              Active
            }
            shape Order {
              Status: Status
              transitions on Status {
                Reset {
                  [Draft, Active] => Draft
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.Empty(diags);
    }

    // =========================================================================
    // v0.3 — Decision table exhaustiveness analysis
    // =========================================================================

    [Fact]
    public void Table_BooleanDomain_AllCovered_NoWarnings()
    {
        var module = TrulicParser.Parse("""
            module Test.Tables

            pure Classify(active: Boolean, premium: Boolean): String {
              return match (active, premium) {
                (true,  true)  => "VIP"
                (true,  false) => "Regular"
                (false, true)  => "Dormant VIP"
                (false, false) => "Inactive"
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveTable);
    }

    [Fact]
    public void Table_BooleanDomain_MissingCase_ProducesTRULIC2014()
    {
        var module = TrulicParser.Parse("""
            module Test.Tables

            pure Classify(active: Boolean, premium: Boolean): String {
              return match (active, premium) {
                (true,  true)  => "VIP"
                (true,  false) => "Regular"
                (false, true)  => "Dormant VIP"
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveTable);
    }

    [Fact]
    public void Match_OnExternResultError_MustCoverInjectedUnexpected()
    {
        var module = TrulicParser.Parse("""
            extern module Test.Ext impl "M.impl.cs"

            error DecodeError {
              Bad(Position: Integer)
            }

            public extern FromHex(text: String): Result<Bytes, DecodeError>

            pure Describe(err: DecodeError): String {
              return match err {
                DecodeError.Bad(_) => "bad"
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Contains(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.NonExhaustiveVariantMatch
            && d.Message.Contains("DecodeError")
            && d.Message.Contains("Unexpected"));
    }

    [Fact]
    public void Table_ShadowedRow_ProducesTRULIC2013()
    {
        var module = TrulicParser.Parse("""
            module Test.Tables

            pure Classify(amount: Decimal): String {
              return match (amount, amount) {
                (_, _)        => "default"
                (> 100.00, _) => "high"
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnreachableTableRow);
    }







    // =========================================================================
    // Match expression exhaustiveness — variant coverage (TRULIC2077)
    // =========================================================================

    private static (FunctionDeclarationSyntax Func, SymbolTable Symbols) ParseFunctionWithSymbols(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return (module.Declarations.OfType<FunctionDeclarationSyntax>().First(), symbols);
    }

    [Fact]
    public void Match_AllVariantsCovered_BareIdentifiers_NoWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_MissingVariant_BareIdentifiers_ProducesTRULIC2077()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Equal(DiagnosticSeverity.Error, warning.Severity);
        Assert.Contains("Archived", warning.Message);
    }

    [Fact]
    public void Match_MissingVariant_UsesVariantCode_NotPredicateCode()
    {
        // #396 split lock: a *variant* match missing a union case is decidable,
        // so it emits the dedicated TRULIC2077 (band-2, non-overridable) — NOT
        // the predicate TRULIC2030 that #396 makes escalatable. Pins the exact
        // code, severity, message (naming the union and the uncovered variant),
        // location, and count so escalating TRULIC2030 can never silence this.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);

        // Exactly one non-exhaustiveness diagnostic, and it is the variant code.
        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Equal("TRULIC2077", warning.Code);
        Assert.Equal(DiagnosticSeverity.Error, warning.Severity);
        Assert.Contains("Status", warning.Message);
        Assert.Contains("Archived", warning.Message);
        Assert.True(warning.Location.Line > 0 && warning.Location.Column > 0,
            "TRULIC2077 must carry a populated source location.");

        // The predicate code (TRULIC2030) must NOT fire for a variant match.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveMatch);
    }

    [Fact]
    public void Match_WildcardArm_SuppressesWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s {
                Draft => "draft"
                _     => "other"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_AllVariantsGuarded_DoesNotSuppressWarning()
    {
        // Every variant is syntactically present but each arm is guarded.
        // A guarded arm doesn't satisfy the cover, so TRULIC2077 surfaces
        // the inputs that may fall through when every guard is false;
        // counting guarded arms as covered would leave the under-guards VC
        // blind for union subjects (it only fires on Integer / Decimal).
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status, flag: Boolean): String {
              return match s {
                Draft  when flag => "draft"
                Active when flag => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warnings = diags.Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch).ToList();
        Assert.Contains(warnings, w => w.Message.Contains("Draft"));
        Assert.Contains(warnings, w => w.Message.Contains("Active"));
    }

    [Fact]
    public void Match_GuardedWildcardArm_DoesNotSuppressWarning()
    {
        // A guarded `_` can fail to fire when the guard is false, so it
        // does not cover the union's full domain. Missing variants must
        // still surface as TRULIC2077.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status, flag: Boolean): String {
              return match s {
                Draft       => "draft"
                _ when flag => "other"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Active", warning.Message);
        Assert.Contains("Archived", diags.Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch).Select(d => d.Message).Aggregate("", (a, b) => a + b));
    }

    [Fact]
    public void Match_NonUnionSubject_NoWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                1.00 => "one"
                2.00 => "two"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_MissingVariant_SurfacedBySemanticAnalyzer()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_MultipleMissingVariants_OneErrorEach()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived, Cancelled }
            pure Describe(s: Status): String {
              return match s {
                Draft => "draft"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warnings = diags.Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch).ToList();
        Assert.Equal(3, warnings.Count);
    }

    [Fact]
    public void Match_QualifiedPatterns_AllCovered_NoWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status): String {
              return match s {
                Status.Draft  => "draft"
                Status.Active => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_QualifiedPatterns_MissingVariant_ProducesTRULIC2077()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s {
                Status.Draft  => "draft"
                Status.Active => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Archived", warning.Message);
    }

    [Fact]
    public void Match_Strategy3_AmbiguousUnion_NoFalseWarning()
    {
        // #470: when the subject's declared type can't be resolved and the arm
        // names are a subset of more than one union, the analyzer must not guess
        // the lexicographically smallest superset — that produces a spurious
        // TRULIC2077 against a union the author never named. Here the subject is
        // an Integer (a + b), which is not either union, so no warning is right.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Beta { X, Y, Z }
            union Alpha { X, Y, Z }
            pure Pick(a: Integer, b: Integer): String {
              return match a + b {
                X => "x"
                Y => "y"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_Strategy3_SingleCandidateUnion_StillWarns()
    {
        // The un-guessed strategy-3 path is still useful when exactly one union
        // is a superset of the arm names — the subject type is unresolvable but
        // the union is unambiguous, so a missing variant is a real gap.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Alpha { X, Y, Z }
            pure Pick(a: Integer, b: Integer): String {
              return match a + b {
                X => "x"
                Y => "y"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Alpha", warning.Message);
        Assert.Contains("Z", warning.Message);
    }

    [Fact]
    public void Match_FieldSubject_ResolvesDeclaredUnion_ExhaustiveNoWarning()
    {
        // #470 repro: two unions where one (Alpha) is a strict superset of the
        // other (Beta). Matching a field declared as Beta and covering both of
        // Beta's variants is exhaustive; the analyzer must resolve S's declared
        // type (Beta) instead of guessing the superset Alpha (which would report
        // 'Pending' uncovered).
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Alpha { Active, Closed, Pending }
            union Beta { Active, Closed }
            shape Holder { S: Beta }
            pure Describe(h: Holder): String {
              return match h.S {
                Active => "a"
                Closed => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_FieldSubject_ResolvesDeclaredUnion_NonExhaustiveWarnsOnDeclaredUnion()
    {
        // The mirror of the exhaustive case: a field declared as Alpha whose
        // match omits 'Pending' must warn against Alpha (the declared type),
        // never against the coincidental superset/subset Beta.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Alpha { Active, Closed, Pending }
            union Beta { Active, Closed }
            shape Holder { S: Alpha }
            pure Describe(h: Holder): String {
              return match h.S {
                Active => "a"
                Closed => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Alpha", warning.Message);
        Assert.Contains("Pending", warning.Message);
    }

    [Fact]
    public void Match_FieldSubject_NonUnionField_NoWarning()
    {
        // A field access resolving to a known non-union type must short-circuit
        // (like the bare-parameter strategy-1 guard) rather than falling through
        // to the bare-name superset search and inventing a union.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Alpha { Active, Closed }
            shape Holder { Count: Integer }
            pure Describe(h: Holder): String {
              return match h.Count {
                Active => "a"
                Closed => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_NestedInIfElse_StillChecked()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Check(s: Status, flag: Boolean): String {
              if (flag) {
                return match s { Draft => "d", Active => "a" }
              }
              return "other"
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Archived", warning.Message);
    }

    [Fact]
    public void Match_NestedInLetBinding_StillChecked()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              let label = match s {
                Draft  => "draft"
                Active => "active"
              }
              return label
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Archived", warning.Message);
    }

    [Fact]
    public void Match_NestedInBinaryExpr_StillChecked()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s { Draft => "a", Active => "b" } + "!"
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Archived", warning.Message);
    }

    [Fact]
    public void Match_NestedInMatchArm_StillChecked()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String {
              return match s {
                Draft => match s {
                  Draft  => "d"
                  Active => "a"
                }
                Active   => "active"
                Archived => "archived"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        // Outer match is exhaustive, inner match is missing Archived
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("Archived", warning.Message);
    }

    [Fact]
    public void Match_NestedInCallArgument_StillChecked()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Upper(s: String): String {
              return s
            }
            pure Describe(s: Status): String {
              return Upper(match s { Draft => "d", Active => "a" })
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Last();
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_NestedInWithExpr_StillChecked()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            shape Order { Label: String }
            pure Update(s: Status, o: Order): Order {
              return o with { Label: match s { Draft => "d", Active => "a" } }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().First();
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_NestedInConstructExpr_StillChecked()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            shape Order { Label: String }
            pure Create(s: Status): Order {
              return Order { Label: match s { Draft => "d", Active => "a" } }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().First();
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_NestedInListExpr_StillChecked()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Labels(s: Status): List<String> {
              return [match s { Draft => "d", Active => "a" }]
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().First();
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_NestedInSomeExpr_StillChecked()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure MaybeLabel(s: Status): Option<String> {
              return Some(match s { Draft => "d", Active => "a" })
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().First();
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_NestedInTableResult_StillChecked()
    {
        var module = TrulicParser.Parse("""
            module Test.Match
            union Status { Draft, Active, Archived }
            pure Classify(s: Status, flag: Boolean): String {
              return match (flag, flag) {
                (true, _)  => match s { Draft => "d", Active => "a" }
                (false, _) => "none"
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().First();
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_CallExprPattern_VariantWithFields_Covered()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union OrderError {
              NotFound
              InvalidPayment(Reason: String)
            }
            pure Describe(e: OrderError): String {
              return match e {
                NotFound             => "not found"
                InvalidPayment(r)    => r
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void Match_CallExprPattern_MissingVariant_ProducesTRULIC2077()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union OrderError {
              NotFound
              InvalidPayment(Reason: String)
              OutOfStock
            }
            pure Describe(e: OrderError): String {
              return match e {
                NotFound             => "not found"
                InvalidPayment(r)    => r
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.NotNull(warning);
        Assert.Contains("OutOfStock", warning.Message);
    }

    // -----------------------------------------------------------------------
    // #289 — comparison-predicate patterns in match (non-variant positions)
    // -----------------------------------------------------------------------

    [Fact]
    public void Match_ComparisonPatterns_WithWildcard_NoWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                > 100.00 => "high"
                > 10.00  => "medium"
                _        => "low"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveMatch);
    }

    [Fact]
    public void Match_ComparisonPatterns_NoWildcard_ProducesTRULIC2030()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                > 100.00 => "high"
                <= 100.00 => "low"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveMatch);
        Assert.NotNull(warning);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("wildcard", warning.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The code a comparison-pattern match answers does not depend on the
    /// operand's shape. <c>ComparisonPatterns.IsLeadingOperatorPattern</c> reads
    /// the arm's node kind, so an operand that changes that kind changes which
    /// rule reaches the match.
    /// </summary>
    [Theory]
    [InlineData("100.00")]
    [InlineData("limits.Heavy")]
    [InlineData("cap(1)")]
    [InlineData("rows[0]")]
    public void Match_ComparisonPatterns_AnswerTheSameCode_WhateverTheOperand(string operand)
    {
        var (func, symbols) = ParseFunctionWithSymbols($$"""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                > {{operand}} => "high"
                <= {{operand}} => "low"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.NonExhaustiveMatch);
        Assert.NotNull(warning);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("wildcard", warning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Match_ComparisonPatterns_GuardedWildcard_DoesNotSuppressWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                > 100.00 => "high"
                _ when amount > 0.00 => "positive"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.NonExhaustiveMatch);
    }

    [Fact]
    public void Match_VariantPatternsOnly_NoComparison_NoCatchAllWarning()
    {
        // A variant-only match (no comparison predicate) is the pre-existing
        // union shape; it must not trip the new comparison-pattern catch-all
        // rule.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonExhaustiveMatch);
    }

    [Fact]
    public void Match_ArmAfterUnguardedWildcard_ProducesTRULIC2049()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                _        => "low"
                > 100.00 => "high"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.UnreachableMatchArm);
        Assert.NotNull(warning);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
    }

    [Fact]
    public void Match_WildcardAsLastArm_NoUnreachableWarning()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                > 100.00 => "high"
                _        => "low"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }

    [Fact]
    public void Match_GuardedWildcardArm_DoesNotShadowLaterArms()
    {
        // A guarded `_ when c` can fail to fire, so arms after it stay
        // reachable — only an UNGUARDED wildcard shadows.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                _ when amount > 100.00 => "high"
                > 10.00 => "medium"
                _       => "low"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }

    // -----------------------------------------------------------------
    // #415: a transition block must reject a single error union so its
    // helpers share one typed Result<Shape, U> error channel.
    // -----------------------------------------------------------------

    [Fact]
    public void TransitionBlock_RejectingTwoUnions_ProducesError()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            error PayError { Bad }
            error ShipError { Late }
            union Status {
              Confirmed
              Paid
              Shipped
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects PayError.Bad
                }
                Ship(amount: Decimal) {
                  Paid => Shipped
                    check amount == Total rejects ShipError.Late
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var hit = Assert.Single(diags, d => d.Code == DiagnosticCodes.MixedTransitionRejectionUnions);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("PayError", hit.Message);
        Assert.Contains("ShipError", hit.Message);
    }

    [Fact]
    public void TransitionBlock_RejectingSingleUnion_NoMixedError()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            error OrderError { Bad }
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.Bad
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.MixedTransitionRejectionUnions);
    }

    [Fact]
    public void TransitionRejectingBuiltInErrorType_ProducesTRULIC2059()
    {
        // The members a block's channel carries beside NotAllowed come from one
        // declared `error` (#744); a built-in error type (ExternFault) is not
        // one. Reject it at analysis time.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects ExternFault.Unexpected("boom")
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var hit = Assert.Single(diags, d => d.Code == DiagnosticCodes.BuiltInTransitionRejectionType);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("ExternFault", hit.Message);
    }

    // -----------------------------------------------------------------
    // TRULIC2103: the author's half of the rejection channel must be a
    // declared `error`. The emitter writes
    // `Result<Self, TransitionRejection<State, U>>` (#744).
    // -----------------------------------------------------------------

    /// <summary>
    /// What a rejection target can RESOLVE to, with the emitted break each
    /// kind produces without this rule. Only <c>error</c> is a legal channel.
    /// A generic <c>union</c> breaks
    /// on a NON-generic host, which is why the host is not an axis here.
    /// </summary>
    public static TheoryData<string, string> NonErrorRejectionTargets()
    {
        var data = new TheoryData<string, string>();
        data.Add("union", "union Bad {\n  Nope(Detail: String)\n  Other\n}");
        data.Add("generic union", "union Bad<E> {\n  Nope(Detail: E)\n  Other\n}");
        data.Add("shape", "shape Bad {\n  Other: String\n}");
        data.Add("entity", "entity Bad {\n  Id: String\n  Other: String\n}");
        return data;
    }

    [Theory]
    [MemberData(nameof(NonErrorRejectionTargets))]
    public void TransitionRejectingANonErrorDeclaration_ProducesTRULIC2103(
        string kind, string declaration)
    {
        Assert.NotEmpty(kind);
        var (shape, symbols) = ParseShapeWithUnion($$"""
            module Test.Trans
            {{declaration}}
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects Bad.Other
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var hit = Assert.Single(diags, d => d.Code == DiagnosticCodes.NonErrorTransitionRejectionType);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Bad", hit.Message, StringComparison.Ordinal);
        Assert.Contains("Order", hit.Message, StringComparison.Ordinal);
        Assert.True(hit.Location.Line > 0 && hit.Location.Column > 0);
    }

    [Fact]
    public void TransitionRejectingAGenericUnion_OnAGenericHost_ProducesTRULIC2103()
    {
        // The host's own type parameters do not bind the union's, so a generic
        // host does not close `Bad<E>` either. The rule reads the REJECTED
        // declaration, never the host.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Bad<E> {
              Nope(Detail: E)
              Other
            }
            union Status {
              Confirmed
              Paid
            }
            shape Order<T> {
              Payload: T
              Status: Status
              transitions on Status {
                Pay(amount: Integer) {
                  Confirmed => Paid
                    check amount >= 0 rejects Bad.Other
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var hit = Assert.Single(diags, d => d.Code == DiagnosticCodes.NonErrorTransitionRejectionType);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Bad", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TransitionRejectingADeclaredError_NoTRULIC2103()
    {
        // The silence half: the only legal channel must stay quiet.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            error OrderError { Bad }
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.Bad
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonErrorTransitionRejectionType);
    }

    [Fact]
    public void GenericUnionOutsideTheRejectionChannel_NoTRULIC2103()
    {
        // The second silence half: the module DECLARES a generic union and a
        // field carries it, while the transition rejects an error. The rule
        // must read the rejection channel, not the module.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Bad<E> {
              Nope(Detail: E)
              Other
            }
            error OrderError { Bad }
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Note: Bad<String>
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.Bad
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonErrorTransitionRejectionType);
    }

    [Fact]
    public void TransitionRejectingAnUnresolvedName_NoTRULIC2103()
    {
        // The decline: an unresolved target reports nothing here. The symbol
        // table is not guaranteed to see every import, so a positive claim
        // would fire on legal cross-module code. The emitted break for a name
        // that truly does not exist is tracked separately.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects Absent.Other
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.NonErrorTransitionRejectionType);
    }

    // -----------------------------------------------------------------
    // TRULIC2104: the entry method spells the state union
    // and the rejection channel in MEMBER position, so a same-named type
    // parameter captures them. A same-named entry parameter is PascalCase,
    // which TRULIC2165 refuses (#1241, D16).
    // -----------------------------------------------------------------

    [Fact]
    public void TypeParamNamedLikeTheStateUnion_ProducesTRULIC2104()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order<Status> {
              Payload: Status
              Total: Decimal
              transitions on Total {
                Pay(n: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);

        // The capture is against the STATE UNION, which is the target field's
        // declared type name — here `Decimal`, so nothing is captured. The
        // fixture below moves the block onto the shadowed name.
        var (captured, capturedSymbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order<Status> {
              Total: Decimal
              Stage: Status
              transitions on Stage {
                Pay(n: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var hit = Assert.Single(
            TransitionAnalyzer.CheckExhaustiveness(captured, capturedSymbols),
            d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
        Assert.Contains("Type parameter 'Status'", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TypeParamNamedLikeTheChannel_NoTRULIC2104()
    {
        // The block's channel is spelled `global::Trulic.Runtime.…` (#744),
        // so a type parameter sharing the name of NoRejection captures nothing.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order<NoRejection> {
              Payload: NoRejection
              Status: Status
              transitions on Status {
                Pay(n: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        Assert.DoesNotContain(
            TransitionAnalyzer.CheckExhaustiveness(shape, symbols),
            d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    /// <summary>
    /// An entry parameter could capture a name the emitted entry method
    /// spells (the state union, the rejection channel) only by a PascalCase
    /// name, which a value name no longer is (#1241, D16). TRULIC2165 refuses
    /// it once, at the parameter, and TRULIC2104 says nothing more about it;
    /// the remedies it offered (the Color Color declaration, a rename) are the
    /// rename TRULIC2165 names. The sources are the ones TRULIC2104 reported.
    /// </summary>
    [Theory]
    [InlineData("the state union", 10, "module Test.Trans\nunion Status {\n  Confirmed\n  Paid\n}\nshape Order {\n  Total: Decimal\n  Status: Status\n  transitions on Status {\n    Pay(Status: Integer) {\n      Confirmed => Paid\n    }\n  }\n}")]
    [InlineData("the rejection channel", 11, "module Test.Trans\nerror OrderError { BadPay }\nunion Status {\n  Confirmed\n  Paid\n}\nshape Order {\n  Total: Decimal\n  Status: Status\n  transitions on Status {\n    Pay(OrderError: Integer) {\n      Confirmed => Paid\n        check OrderError >= 0 rejects OrderError.BadPay\n    }\n  }\n}")]
    [InlineData("an alias of its own type", 11, "module Test.Trans\nunion Status {\n  Confirmed\n  Paid\n}\ntype Handle: Status\nshape Order {\n  Total: Decimal\n  Status: Status\n  transitions on Status {\n    Pay(Status: Handle) {\n      Confirmed => Paid\n    }\n  }\n}")]
    [InlineData("a type parameter the emitter re-spells", 10, "module Test.Trans\nunion Status {\n  Confirmed\n  Paid\n}\nshape Order<Status> {\n  Total: Decimal\n  Stage: Status\n  transitions on Stage {\n    Pay(Status: Integer) {\n      Confirmed => Paid\n    }\n  }\n}")]
    public void AnEntryParamThatWouldCaptureAName_IsRefusedOnce_ByTheValueNameRule(
        string capture, int line, string source)
    {
        var (shape, symbols) = ParseShapeWithUnion(source);
        Assert.DoesNotContain(
            TransitionAnalyzer.CheckExhaustiveness(shape, symbols),
            d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var refusal = Assert.Single(errors, d => d.Code == DiagnosticCodes.PascalCaseValueName);
        Assert.True(line == refusal.Location.Line, capture);
        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    [Fact]
    public void EntryParamNamedLikeTheDeclaringType_NoTRULIC2104()
    {
        // The boundary. The declaring type is spelled only as a type argument
        // and a parameter type, where a same-named local does not capture it.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(Order: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    [Fact]
    public void EntryParamDeclaredWithItsOwnType_NoTRULIC2104()
    {
        // C# §12.8.7.1, the "Color Color" rule: a parameter may share its own
        // type's name, and `Status.Variants.Confirmed` still resolves against
        // the type. Measured Roslyn-clean, so the rule must stay quiet.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(Status: Status) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    [Fact]
    public void MissingTargetField_ReportsOnlyTheMissingField()
    {
        // The capture scan names the field the block reads its state name
        // from. Running it before the target field is validated reported
        // "field 'Status' is declared 'Status'" beside a diagnostic saying
        // that field does not exist — two errors contradicting each other on
        // one program. The scan runs after the missing-field return, and
        // reads the RESOLVED field rather than the block's spelling of it.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              transitions on Status {
                Pay(Status: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    [Fact]
    public void MissingTargetField_WithATypeParamClaimant_ReportsOnlyTheMissingField()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order<Status> {
              Total: Decimal
              transitions on Status {
                Pay(n: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    [Fact]
    public void CaptureMessages_NameWhereTheNameComesFrom_NotWhatItIs()
    {
        // The claimant may be SHADOWING the name it takes, so neither message
        // may call it "the state union" — on this fixture `Status` is the type
        // parameter, and `Stage: Status` resolves to it.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order<Status> {
              Total: Decimal
              Stage: Status
              transitions on Stage {
                Pay(n: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var hit = Assert.Single(
            TransitionAnalyzer.CheckExhaustiveness(shape, symbols),
            d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
        Assert.Contains("field 'Stage' is declared 'Status'", hit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("state union", hit.Message, StringComparison.Ordinal);
        // No promise about what the field resolves to after a rename.
        Assert.DoesNotContain("resolves to the type", hit.Message, StringComparison.Ordinal);
        Assert.Contains("no longer refers to the parameter", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TypeParamCapture_IsLocatedAtTheDeclaration()
    {
        // A type parameter has no location of its own, so the report points at
        // the declaration header that carries it rather than at the block
        // several lines below.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order<Status> {
              Total: Decimal
              Stage: Status
              transitions on Stage {
                Pay(n: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var hit = Assert.Single(
            TransitionAnalyzer.CheckExhaustiveness(shape, symbols),
            d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
        Assert.Equal(shape.Location.Line, hit.Location.Line);
        Assert.Contains("rename the type parameter", hit.Message, StringComparison.Ordinal);
        Assert.Contains(
            "no longer refers to the parameter", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EntryParamNamedLikeAnUnrelatedType_NoTRULIC2104()
    {
        // The silence half: a parameter naming a type the entry body never
        // spells stays legal.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Tier {
              Gold
              Basic
            }
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(Tier: Integer) {
                  Confirmed => Paid
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
    }

    [Fact]
    public void ErrorUnionOf_ModuleQualifiedReject_IsTheUnionsSimpleName()
    {
        // A module-qualified reject target (`Shared.OrderError.Bad`) must yield
        // the union's simple name `OrderError` — the second-to-last segment —
        // not the module alias `Shared` (the prior `Parts[0]`) and not the full
        // qualified path. The simple name is what the transition rules check
        // a static owner by.
        var (shape, _) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Confirmed
              Paid
            }
            shape Order {
              Total: Decimal
              Status: Status
              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects Shared.OrderError.Bad
                }
              }
            }
            """);
        Assert.Equal("OrderError", TransitionRejections.ErrorUnionOf(
            Assert.Single(TransitionRejections.RejectionPayloads(shape.Transitions!))));
    }

    // =========================================================================
    // #463 — transition arrows referencing undeclared variants (TRULIC2006)
    // and invalid `transitions on` target fields (TRULIC2065)
    // =========================================================================

    [Fact]
    public void Arrow_UndeclaredSourceVariant_ProducesTRULIC2006()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed }
            shape Order {
              Status: Status
              transitions on Status {
                Confirm {
                  Draftt => Confirmed
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Draftt", error.Message);
        Assert.Contains("Status", error.Message);
        // Located at the offending arrow, not the `transitions` keyword.
        Assert.Equal(7, error.Location.Line);
    }

    [Fact]
    public void Arrow_UndeclaredTargetVariant_ProducesTRULIC2006()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed }
            shape Order {
              Status: Status
              transitions on Status {
                Confirm {
                  Draft => Confirmedd
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Contains("Confirmedd", error.Message);
        Assert.Contains("Status", error.Message);
        Assert.Equal(7, error.Location.Line);
    }

    [Fact]
    public void Arrow_BothVariantsUndeclared_AllErrorsReported()
    {
        // A typo on each side of the same arrow must produce two diagnostics —
        // reporting only the first would hide the second typo until a recompile.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed }
            shape Order {
              Status: Status
              transitions on Status {
                Confirm {
                  Draftt => Confirmedd
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.InvalidTransitionState).ToList();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Message.Contains("Draftt"));
        Assert.Contains(errors, e => e.Message.Contains("Confirmedd"));
    }

    [Fact]
    public void Arrow_PayloadCarryingTargetVariant_Undeclared_ProducesTRULIC2006()
    {
        // The target of a payload-carrying arrow (`=> Cancelledd(reason)`) is a
        // CallExpr, not a bare identifier — the check must see through it.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Cancelled(Reason: String) }
            shape Order {
              Status: Status
              transitions on Status {
                Cancel(reason: String) {
                  Draft => Cancelledd(reason)
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Contains("Cancelledd", error.Message);
    }

    [Fact]
    public void Arrow_DeclaredVariants_QualifiedAndPayload_NoTRULIC2006()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed, Cancelled(Reason: String) }
            shape Order {
              Status: Status
              transitions on Status {
                Confirm {
                  Draft => Status.Confirmed
                }
                Cancel(reason: String) {
                  [Draft, Confirmed] => Cancelled(reason)
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
    }

    [Fact]
    public void Arrow_TargetQualifiedWithAForeignUnion_ProducesTRULIC2006()
    {
        // #597 (neighbour): the arrow's variant NAME is declared on the governed
        // union, so the name check passes — but the qualifier names a different
        // union. Codegen splices the qualifier verbatim, so this shipped as a raw
        // Roslyn CS0029 over generated C#.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Other { Draft, Active }
            union Status { Draft, Active }
            shape Doc {
              State: Status
              transitions on State {
                Go {
                  Draft => Other.Active
                  Active => Active
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        // Pinned WHOLE, not by fragments. This message is new, its code is
        // non-overridable, and `CheckTargetOwner` is a local function inside
        // `CheckExhaustivenessCore` — a method Stryker's safe mode disables
        // entirely over a pre-existing CS0165, so nothing else constrains a
        // character of it.
        Assert.Equal(
            "Transition in shape 'Doc' targets variant 'Active' qualified with union 'Other', "
            + "but variant 'Active' must come from union 'Status' — the type of the governed "
            + "field 'State'",
            error.Message);
        Assert.Equal(8, error.Location.Line);
        Assert.Equal(16, error.Location.Column);
    }

    [Fact]
    public void Arrow_TargetQualifiedWithAForeignUnion_OnAnEntity_NamesTheEntityKind()
    {
        // The same message over an `entity`, so the decl-kind interpolation is
        // pinned too rather than being read off one shape fixture.
        var module = TrulicParser.Parse("""
            module Test.Trans
            union Other { Draft, Active }
            union Status { Draft, Active }
            entity Doc {
              Id: Uuid
              State: Status
              transitions on State {
                Go {
                  Draft => Other.Active
                  Active => Active
                }
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var entity = module.Declarations.OfType<EntityDeclarationSyntax>().Single();

        var diags = TransitionAnalyzer.CheckExhaustiveness(entity, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Equal(
            "Transition in entity 'Doc' targets variant 'Active' qualified with union 'Other', "
            + "but variant 'Active' must come from union 'Status' — the type of the governed "
            + "field 'State'",
            error.Message);
    }

    [Fact]
    public void Arrow_TargetQualifiedWithAForeignUnion_UndeclaredName_ReportsOnceOnly()
    {
        // `Zzz` is not on the governed union at all, so CheckVariantDeclared
        // already reports the real problem at this span under this code. The
        // owner-mismatch message must NOT also fire: two diagnostics for one
        // defect at one location make the author fix something already being
        // fixed, and the second actively misleads by implying the name would be
        // fine under a different qualifier. The count is what is pinned.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Governed { Draft, Active }
            union Other { Zzz }
            shape Doc {
              State: Governed
              transitions on State {
                Start {
                  Draft => Other.Zzz
                  Active => Active
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.InvalidTransitionState).ToList();

        Assert.Single(errors);
        // …and the one reported is CheckVariantDeclared's, not the owner one.
        Assert.Equal(
            "Transition in shape 'Doc' references variant 'Zzz', which is not declared on "
            + "union 'Governed'",
            errors[0].Message);
    }

    [Fact]
    public void Arrow_TargetQualifiedWithAForeignUnion_ValidName_ReportsOnceOnly()
    {
        // The mirror: `Active` IS on the governed union, so CheckVariantDeclared
        // stays silent and the owner mismatch is the only — and the new —
        // information. Still exactly one diagnostic.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Other { Draft, Active }
            union Status { Draft, Active }
            shape Doc {
              State: Status
              transitions on State {
                Go {
                  Draft => Other.Active
                  Active => Active
                }
              }
            }
            """);
        var errors = TransitionAnalyzer.CheckExhaustiveness(shape, symbols)
            .Where(d => d.Code == DiagnosticCodes.InvalidTransitionState)
            .ToList();

        Assert.Single(errors);
        Assert.Contains("qualified with union 'Other'", errors[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Arrow_TargetQualifiedWithTheGovernedUnion_NoTRULIC2006()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Other { Draft, Active }
            union Status { Draft, Active }
            shape Doc {
              State: Status
              transitions on State {
                Go {
                  Draft => Status.Active
                  Active => Active
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.InvalidTransitionState);
    }

    [Fact]
    public void Never_UndeclaredVariants_ProduceTRULIC2006()
    {
        // A typo'd variant in a never claim silently never matches, so the
        // claim is bypassed — validate the names here too.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed, Shipped }
            shape Order {
              Status: Status
              transitions on Status {
                Confirm {
                  [Draft, Confirmed, Shipped] => Confirmed
                }
                never Shippedd => Draftt because "audit trail"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.InvalidTransitionState).ToList();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Message.Contains("Shippedd"));
        Assert.Contains(errors, e => e.Message.Contains("Draftt"));
        Assert.All(errors, e => Assert.Equal(9, e.Location.Line));
    }

    [Fact]
    public void TransitionsOn_MissingField_ProducesTRULIC2065()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed }
            shape Order {
              Status: Status
              transitions on Statuss {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Statuss", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(5, error.Location.Line);
    }

    [Fact]
    public void TransitionsOn_NonUnionField_ProducesTRULIC2065()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            shape Order {
              Count: Integer
              transitions on Count {
                Bump {
                  Draft => Confirmed
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);
        Assert.Contains("Count", error.Message);
        Assert.Contains("Integer", error.Message);
    }

    [Fact]
    public void TransitionsOn_UnionAliasedField_ProducesTRULIC2065()
    {
        // Codegen derives the emitted variant qualifier from the field's declared
        // type name, so `StatusAlias.Confirmed` would not compile — fail closed
        // in Trulic terms instead.
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status { Draft, Confirmed }
            type StatusAlias: Status
            shape Order {
              S: StatusAlias
              transitions on S {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);
        Assert.Contains("StatusAlias", error.Message);
        Assert.Contains("Status", error.Message);
    }

    /// <summary>
    /// The message above NAMES A UNION, which is an
    /// ownership claim. Here the alias chain leaves the module and the
    /// consumer binds the base's simple name to somebody ELSE's union (#644),
    /// so the walk
    /// refuses that hop and the message falls back to the plain form.
    /// <para>
    /// Leaving the module is not what decides it — the twin below leaves the
    /// module and IS named. What decides it is that the base's name binds to a
    /// declaration from a different module than the one the chain continues in.
    /// </para>
    /// </summary>
    [Fact]
    public void TransitionsOn_AliasWhoseBaseNameBindsAForeignUnion_DoesNotNameIt()
    {
        var lib = TrulicParser.Parse("""
            module P.Lib
            union Status { Draft, Confirmed }
            type SA: Status
            """);
        var other = TrulicParser.Parse("""
            module P.Other
            union Status { Draft, Confirmed, Archived }
            """);
        var app = TrulicParser.Parse("""
            module P.App
            import P.Lib { SA }
            import P.Other { Status }
            shape Order {
              S: SA
              transitions on S {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);

        var libT = new SymbolTable(lib.Name); libT.Register(lib);
        var otherT = new SymbolTable(other.Name); otherT.Register(other);
        var appT = new SymbolTable(app.Name); appT.Register(app);
        foreach (var import in app.Imports)
            appT.ImportFrom(import.ModulePath == "P.Lib" ? libT : otherT, import);

        // The premise: a legal module set whose `Status` is P.Other's — the one
        // the chain does NOT rename.
        Assert.Empty(appT.Diagnostics);
        Assert.Equal("P.Other", appT.ResolveType("Status")?.ModuleName);

        var shape = app.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Transitions is not null);
        var error = Assert.Single(
            TransitionAnalyzer.CheckExhaustiveness(shape, appT),
            d => d.Code == DiagnosticCodes.InvalidTransitionTargetField);

        // Refused either way — only the wording is at stake. The whole message,
        // so neither clause can drift.
        Assert.Equal(
            "Transitions in shape 'Order' target field 'S' of type 'SA', "
            + "which is not a union; transitions require a union-typed field",
            error.Message);
    }

    /// <summary>
    /// Passing <c>null</c> for the cross-scope lookup declines
    /// on EVERY cross-module alias, not only the ambiguous one: this is an
    /// ordinary unfiltered <c>import P.Lib</c> with the base union plainly
    /// visible and nothing whatsoever contested, and the message must keep its
    /// union name.
    /// <para>
    /// That is not merely terser. "which is not a union; transitions require a
    /// union-typed field" contradicts what this compiler tells the same author
    /// about the same field everywhere else — TRULIC2097 enumerates an aliased
    /// union's variants, TRULIC2098/2100 resolve patterns through the alias, and
    /// the emitter lowers a <c>match</c> over it. The remedy clause is
    /// unactionable to someone who has correctly understood that.
    /// </para>
    /// <para>
    /// The scope check is what keeps the sibling above honest, NOT the decline:
    /// here the base's name binds to <c>P.Lib</c>'s own union, which is the very
    /// module the chain continues in, so the two bindings provably agree.
    /// </para>
    /// </summary>
    [Fact]
    public void TransitionsOn_CrossModuleAlias_NamesTheUnion_WhenTheBaseIsTheDeclaringModulesOwn()
    {
        var lib = TrulicParser.Parse("""
            module P.Lib
            union Status { Draft, Confirmed }
            type SA: Status
            """);
        var app = TrulicParser.Parse("""
            module P.App
            import P.Lib
            shape Order {
              S: SA
              transitions on S {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);

        var libT = new SymbolTable(lib.Name); libT.Register(lib);
        var appT = new SymbolTable(app.Name); appT.Register(app);
        foreach (var import in app.Imports)
            appT.ImportFrom(libT, import);

        // The premise: nothing is contested, and `Status` is P.Lib's own — the
        // one the chain DOES rename.
        Assert.Empty(appT.Diagnostics);
        Assert.Equal("P.Lib", appT.ResolveType("Status")?.ModuleName);

        var shape = app.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Transitions is not null);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, appT);

        // The exact code SET, so a second diagnostic cannot appear unnoticed.
        Assert.Equal(
            [DiagnosticCodes.InvalidTransitionTargetField],
            diags.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "Transitions in shape 'Order' target field 'S' of type 'SA', "
            + "which is an alias of union 'Status'; transitions require the field "
            + "to be declared with the union type directly",
            Assert.Single(diags).Message);
    }

    /// <summary>
    /// The third configuration, so the pair above is not mistaken for "resolves
    /// iff cross-module". A SELECTIVE import hides the base entirely: the name
    /// resolves to nothing, there is no union to name, and the plain form is the
    /// only honest answer. Distinct from its sibling — that one declines because
    /// the name binds to the WRONG union, this one because it binds to none.
    /// </summary>
    [Fact]
    public void TransitionsOn_AliasWhoseBaseIsHiddenByASelectiveImport_HasNoUnionToName()
    {
        var lib = TrulicParser.Parse("""
            module P.Lib
            union Status { Draft, Confirmed }
            type SA: Status
            """);
        var app = TrulicParser.Parse("""
            module P.App
            import P.Lib { SA }
            shape Order {
              S: SA
              transitions on S {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);

        var libT = new SymbolTable(lib.Name); libT.Register(lib);
        var appT = new SymbolTable(app.Name); appT.Register(app);
        foreach (var import in app.Imports)
            appT.ImportFrom(libT, import);

        Assert.Empty(appT.Diagnostics);
        Assert.Null(appT.ResolveType("Status"));

        var shape = app.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Transitions is not null);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, appT);

        Assert.Equal(
            [DiagnosticCodes.InvalidTransitionTargetField],
            diags.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "Transitions in shape 'Order' target field 'S' of type 'SA', "
            + "which is not a union; transitions require a union-typed field",
            Assert.Single(diags).Message);
    }

    [Fact]
    public void TransitionsOn_InvalidField_SurfacedBySemanticAnalyzer()
    {
        var module = TrulicParser.Parse("""
            module Test.Trans
            union Status { Draft, Confirmed }
            entity Order {
              Id: Uuid
              Status: Status
              transitions on Statuss {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.InvalidTransitionTargetField &&
            d.Message.Contains("Statuss") &&
            d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>The table rules over the first function of
    /// <paramref name="source"/>, judged as analysis judges it: on the
    /// rewritten function, with the analysis that types each column.</summary>
    private static IReadOnlyList<Diagnostic> TableRules(string source)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var module = result.Analyses!.Modules.Single();
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().First();
        return TransitionAnalyzer.CheckTableExhaustiveness(func, result.Analyses.For(module));
    }

    [Fact]
    public void Table_InMatchArmBody_ShadowedRow_ProducesTRULIC2013()
    {
        // #498 case 1: the identical table fires TRULIC2013 in direct return
        // position but was silently skipped as a match-arm body because
        // FindTables had no MatchExpr case.
        var diags = TableRules("""
            module Test.Table
            union Kind { Simple, Fancy }
            pure Price(k: Kind, flag: Boolean): String {
              return match k {
                Simple => match (flag, flag) {
                  (_, _)    => "any"
                  (true, _) => "yes"
                }
                Fancy => "fancy"
              }
            }
            """);
        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnreachableTableRow);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("row 2", warning.Message);
        Assert.Contains("row 1", warning.Message);
        // Location must point at the shadowed row, not the block keyword.
        Assert.Equal(7, warning.Location.Line);
    }

    [Fact]
    public void Table_InConditionalBranch_ShadowedRow_ProducesTRULIC2013()
    {
        // #498 case 1: a conditional branch was likewise invisible.
        var diags = TableRules("""
            module Test.Table
            pure Price(cond: Boolean, flag: Boolean): String {
              return cond ? match (flag, flag) {
                  (_, _)    => "any"
                  (true, _) => "yes"
                } : "no"
            }
            """);
        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnreachableTableRow);
        Assert.Contains("row 2", warning.Message);
        Assert.Equal(5, warning.Location.Line);
    }

    [Fact]
    public void Table_InLambdaBody_ShadowedRow_ProducesTRULIC2013()
    {
        // FindTables had no LambdaExpr case, the #610 defect in the table walk.
        var diags = TableRules("""
            module Test.Table
            pure Keep(ns: List<Integer>): List<Integer> {
              return ns.filter(x => match (x, x) {
                (_, _) => true
                (2, _) => false
              })
            }
            """);
        var warning = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.UnreachableTableRow, warning.Code);
        Assert.Contains("row 2", warning.Message);
        Assert.Equal(5, warning.Location.Line);
    }

    /// <summary>A row is dead once the rows before it cover every value the
    /// columns hold, as the coverage owner judges a match: a total scalar
    /// row, both Booleans, or both cases of an Option close the table, not
    /// only an all-wildcard row.</summary>
    [Theory]
    [InlineData("String", "(String { Length: n }, _) => n", "(other, _) => 90", 2)]
    [InlineData("Boolean", "(true, _) => 1\n    (false, _) => 2", "(_, _) => 3", 3)]
    [InlineData("Option<Boolean>", "(Some(true), _) => 1\n    (Some(false), _) => 2\n    (None, _) => 3", "(_, _) => 4", 4)]
    public void Table_RowAfterACoveringPrefix_ProducesTRULIC2013(
        string column, string covering, string dead, int deadRow)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Table
            union Choice {
              A
              B
            }
            pure Pick(s: {{column}}, flag: Boolean): Integer {
              return match (s, flag) {
                {{covering}}
                {{dead}}
              };
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.UnreachableTableRow);
        Assert.Contains($"Table row {deadRow} is unreachable", warning.Message, StringComparison.Ordinal);
        Assert.Equal(7 + deadRow, warning.Location.Line);
    }

    /// <summary>A fallback after every union case stays live, as it does in a
    /// match (TRULIC2049 does not fire there either): the host may pass the
    /// column as null.</summary>
    [Fact]
    public void Table_FallbackAfterEveryUnionCase_IsNotUnreachable()
    {
        var module = TrulicParser.Parse("""
            module Test.Table
            union Choice {
              A
              B
            }
            pure Pick(s: Choice, flag: Boolean): Integer {
              return match (s, flag) {
                (Choice.A, _) => 1
                (Choice.B, _) => 2
                (_, _) => 3
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.UnreachableTableRow);
    }

    [Fact]
    public void Table_InAPatternPosition_IsNotJudged()
    {
        // FindTables rides EvaluatedChildren, not Children: a pattern is a
        // binder, and a table written there is not a table the emitter runs.
        var diags = TableRules("""
            module Test.Table
            pure Pick(x: Integer): Integer {
              return match x {
                match (x, x) {
                  (_, _) => 1
                  (2, _) => 2
                } => 1
                _ => 0
              }
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_InFunctionCheckClause_NonExhaustive_ProducesTRULIC2014()
    {
        // Check-clause expressions are lowered by codegen like any body code,
        // so tables inside them get the same exhaustiveness analysis.
        var diags = TableRules("""
            module Test.Table
            error Limits { TooBig }
            pure Guard(a: Boolean, b: Boolean): Boolean
              check match (a, b) { (true, true) => true } rejects Limits.TooBig
            { return a }
            """);
        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.NonExhaustiveTable);
        Assert.Contains("3", warning.Message); // 4 combinations, 1 covered
    }





    [Fact]
    public void Match_InShapeCheckClause_NonExhaustive_ProducesTRULIC2077()
    {
        // #498 case 2: shape/entity-level check expressions were never analyzed.
        // The field scope seeds the subject type, so `match Status` resolves to
        // the declared union rather than falling back to the bare-name search.
        var module = TrulicParser.Parse("""
            module Test.Check
            union Status { Draft, Active, Archived }
            error Bad { NotAllowed }
            shape Order {
              Status: Status
              check match Status { Draft => true, Active => true } rejects Bad.NotAllowed
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().First();

        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(shape.Checks, shape.Fields, symbols);
        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Contains("Status", warning.Message);
        Assert.Contains("Archived", warning.Message);
        Assert.Equal(6, warning.Location.Line);
    }

    [Fact]
    public void Reach_AllPositions_SurfacedBySemanticAnalyzer()
    {
        // Full-pipeline lock (#498): one module with a reach hole of each kind —
        // a shadowed table in a match arm and a non-exhaustive match in an
        // entity check — must produce both diagnostics through
        // SemanticAnalyzer, with exact counts so a mis-mapped position can't
        // hide behind another's diagnostic. (The projection-handler position
        // went with `projection`, #744 D5.)
        var module = TrulicParser.Parse("""
            module Test.Reach
            union Level { Low, High }
            error Bad { NotAllowed }
            union Kind { Simple, Fancy }
            pure Price(k: Kind, flag: Boolean): String {
              return match k {
                Simple => match (flag, flag) {
                  (_, _)    => "any"
                  (true, _) => "yes"
                }
                Fancy => "fancy"
                _ => "other"
              }
            }
            entity Order {
              Id: Uuid
              L: Level
              check match L { Low => true } rejects Bad.NotAllowed
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Equal(1, result.Diagnostics.Count(d => d.Code == DiagnosticCodes.UnreachableTableRow));
        var nonExhaustive = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();
        var hole = Assert.Single(nonExhaustive);
        Assert.Contains("High", hole.Message);
        Assert.Equal(18, hole.Location.Line);
    }

    // -----------------------------------------------------------------------
    // TRULIC2086 — redundant duplicate-variant match arm (#377, wave 1)
    // -----------------------------------------------------------------------

    [Fact]
    public void Match_GuardedArmAfterUnguardedTotal_ProducesTRULIC2086()
    {
        // The unguarded total `Active` arm matches every Active, so the following
        // *guarded* `Active when cond` can never fire. It must be flagged (not
        // silently dropped by codegen) — and the advice is reorder/remove, since
        // no guard on the later arm can rescue it while the earlier unguarded arm
        // stands.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status, cond: Boolean): String {
              return match s {
                Active            => "active"
                Active when cond  => "special"
                Draft             => "draft"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);

        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("Active", warning.Message);
        Assert.Equal(6, warning.Location.Line); // the guarded arm
        // Advise reorder/remove, never "add a guard" (a guard here cannot help).
        Assert.Contains("Move it", warning.Message);
        Assert.DoesNotContain("add a distinct", warning.Message);
    }

    [Fact]
    public void Match_LiteralCollisionMessage_EscapesStringLiteral()
    {
        // TRULIC2087 renders the colliding literals into its message; a string
        // literal carrying a quote/backslash must be escaped so the message stays
        // well-formed (the lexer decodes escapes into RawValue).
        var (func, symbols) = ParseFunctionWithSymbols(""""
            module Test.Match
            pure Classify(s: String): String {
              return match s {
                "a\"b\\c" => "x"
                "a\"b\\c" => "y"
                _         => "z"
              }
            }
            """");
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        // Escaped form: backslash-escaped quote and backslash, not the raw chars.
        Assert.Contains("a\\\"b\\\\c", error.Message);
    }

    [Fact]
    public void Match_DuplicateVariantArm_ProducesTRULIC2086()
    {
        // The second, unguarded `Active` arm is subsumed by the first — it can
        // never be reached. Pins the exact code, warning severity, message
        // (naming the variant and the shadowing arm), location, and count.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status): String {
              return match s {
                Draft  => "draft"
                Active => "active"
                Active => "again"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);

        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
        Assert.Equal("TRULIC2086", warning.Code);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("Active", warning.Message);
        Assert.Equal(7, warning.Location.Line); // the duplicate arm, not the first
        Assert.True(warning.Location.Column > 0);
    }

    [Fact]
    public void Match_TwoGuardedArmsSameVariant_NoTRULIC2086()
    {
        // Guarded duplicates are exempt: two arms on the same variant with
        // distinct guards are not redundant (a guarded arm never subsumes).
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status, hot: Boolean, cold: Boolean): String {
              return match s {
                Active when hot  => "hot"
                Active when cold => "cold"
                Draft            => "draft"
                _                => "other"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
    }

    [Fact]
    public void Match_GuardedThenUnguardedSameVariant_NoTRULIC2086()
    {
        // An earlier *guarded* arm does not subsume, so the later unguarded arm
        // is the real handler — not a redundant duplicate.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status, hot: Boolean): String {
              return match s {
                Active when hot => "hot"
                Active          => "active"
                Draft           => "draft"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
    }

    [Fact]
    public void Match_PartialDestructuringSameVariant_NoTRULIC2086()
    {
        // Two `Rect { ... }` arms with *different field patterns* are not
        // redundant: each destructuring matches only its own subset of Rect, so
        // the second still fires for values the first excludes. Only a total
        // variant pattern (all fields bind) subsumes.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Shape { Rect(Width: Integer, Height: Integer), Dot }
            pure Classify(s: Shape): Integer {
              return match s {
                Rect { Width: 1, Height: 1 } => 1
                Rect { Width: > 0, Height: h } => 2
                Dot => 0
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
    }

    [Fact]
    public void Match_TotalThenPartialSameVariant_ProducesTRULIC2086()
    {
        // An all-binding `Rect { Width: w, Height: h }` matches every Rect, so a
        // following partial `Rect { Width: 1, Height: 1 }` is genuinely dead.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Shape { Rect(Width: Integer, Height: Integer), Dot }
            pure Classify(s: Shape): Integer {
              return match s {
                Rect { Width: w, Height: h } => 1
                Rect { Width: 1, Height: 1 } => 2
                Dot => 0
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var warning = Assert.Single(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
        Assert.Contains("Rect", warning.Message);
    }

    [Fact]
    public void Match_DuplicateVariantArmAfterWildcard_NoTRULIC2086_Only2049()
    {
        // Arms after an unguarded wildcard are already dead (TRULIC2049) and
        // dropped by codegen. The redundancy scan must stop at the reachable
        // prefix — it must not ALSO flag them with 2086 (double-diagnosis).
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            union Status { Draft, Active }
            pure Describe(s: Status): String {
              return match s {
                _      => "other"
                Active => "a"
                Active => "b"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }

    [Fact]
    public void Match_LiteralCollisionAfterWildcard_NoTRULIC2087_Only2049()
    {
        // A colliding literal in an already-unreachable post-wildcard arm must not
        // be escalated into a hard TRULIC2087 error — that would block compilation
        // of a program whose offending arms are only warnings (2049).
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal): String {
              return match d {
                _    => "c"
                1.0  => "a"
                1.00 => "b"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }

    [Fact]
    public void Match_DuplicateVariantArm_IsOverridableToError()
    {
        // TRULIC2086 is a deliberately overridable band-2 code — the
        // trulic.json severity mechanism must be able to escalate it.
        Assert.True(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, "TRULIC2086"));
    }

    // -----------------------------------------------------------------------
    // TRULIC2087 — duplicate literal match arm (#377 wave 1; equality
    // semantics ratified by #373 (Decimal, value-based scale-insignificant)
    // and #375 (String, ordinal))
    // -----------------------------------------------------------------------

    [Fact]
    public void Match_ValueEqualDecimalLiterals_ProducesTRULIC2087()
    {
        // #373 (ratified): Decimal equality is value-based and
        // scale-insignificant, so `1.0` and `1.00` are the SAME pattern — the
        // second arm is a duplicate that can never match. The message states
        // the decided rule (it does not hedge on "unspecified" equality) and
        // names both literals so the author can locate the pair.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal): String {
              return match d {
                1.0  => "a"
                1.00 => "b"
                _    => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal("TRULIC2087", error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("1.0", error.Message);
        Assert.Contains("1.00", error.Message);
        // The decided rule is stated, not hedged.
        Assert.Contains("value-based", error.Message);
        Assert.Contains("scale-insignificant", error.Message);
        Assert.Contains("duplicates", error.Message);
        Assert.Contains("can never match", error.Message);
        Assert.DoesNotContain("unspecified", error.Message);
        Assert.Equal(5, error.Location.Line); // the duplicate (second) arm
        Assert.True(error.Location.Column > 0);
    }

    [Fact]
    public void Match_EveryDuplicateDecimalArm_IsReported_NotJustTheFirst()
    {
        // All duplicates are reported in one pass: `1.00` and `1.000` each
        // duplicate arm 1's `1.0`, so exactly two errors — one per duplicate
        // arm, each locating its own arm and naming its own literal pair.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal): String {
              return match d {
                1.0   => "a"
                1.00  => "b"
                1.000 => "c"
                _     => "d"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);

        var errors = diags.Where(d => d.Code == DiagnosticCodes.LiteralPatternHostCollision)
            .OrderBy(d => d.Location.Line).ToList();
        Assert.Equal(2, errors.Count);
        // Exact literal pairs: substring checks on "1.0" alone would be
        // satisfied inside "1.00"/"1.000", letting a regression that
        // chain-pairs arm 3 against arm 2 slip through.
        Assert.Equal(5, errors[0].Location.Line);
        Assert.Contains("(1.0 and 1.00)", errors[0].Message);
        Assert.Equal(6, errors[1].Location.Line);
        Assert.Contains("(1.0 and 1.000)", errors[1].Message);
        // Both duplicate the FIRST arm, not each other.
        Assert.All(errors, e => Assert.Contains("duplicates arm 1", e.Message));
    }

    [Fact]
    public void Match_GuardedDuplicateDecimalArm_AdvisesReorder_NotGuardEarlier()
    {
        // A guarded later duplicate (`1.00 when hi` after unguarded `1.0`) is
        // still flagged — the earlier unguarded arm always commits first, so
        // the guard is never consulted. The advice must be reorder/remove
        // (moving the guarded arm up lets its guard take precedence), never
        // "guard arm 1" — mirroring TRULIC2086's guard-aware advice.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal, hi: Boolean): String {
              return match d {
                1.0          => "a"
                1.00 when hi => "b"
                _            => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Contains("(1.0 and 1.00)", error.Message);
        Assert.Contains("duplicates arm 1", error.Message);
        Assert.Contains("Move it above arm 1", error.Message);
        Assert.DoesNotContain("guard arm 1", error.Message);
        Assert.Equal(5, error.Location.Line); // the guarded duplicate arm
    }

    [Fact]
    public void Match_ExactDuplicateStringLiterals_ProducesTRULIC2087()
    {
        // #375 (ratified): String equality is ordinal, so two identical
        // literals are the same pattern — stated in the message. Ordering moved
        // to code point (ADR-0032); equality is the same answer under both.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(s: String): String {
              return match s {
                "yes" => "a"
                "yes" => "b"
                _     => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("\"yes\"", error.Message);
        Assert.Contains("ordinal", error.Message);
        Assert.DoesNotContain("unspecified", error.Message);
    }

    [Fact]
    public void Match_ValueEqualNegativeDecimalLiterals_ProducesTRULIC2087()
    {
        // `-1.0` and `-1.00` are the same value under #373's scale-insignificant
        // equality — the duplicate-arm guard must fold the sign and catch them.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal): String {
              return match d {
                -1.0  => "a"
                -1.00 => "b"
                _     => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        // The sign is rendered in the message.
        Assert.Contains("-1.0", error.Message);
        Assert.Contains("-1.00", error.Message);
    }

    [Fact]
    public void Match_PositiveVsNegativeDecimalLiteral_NoTRULIC2087()
    {
        // `1.0` and `-1.0` are distinct values — both compile, so neither collides.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal): String {
              return match d {
                1.0  => "a"
                -1.0 => "b"
                _    => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
    }

    [Fact]
    public void Match_DistinctDecimalLiterals_NoTRULIC2087()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal): String {
              return match d {
                1.0 => "a"
                2.0 => "b"
                _   => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
    }

    [Fact]
    public void Match_GuardedValueEqualDecimalLiterals_NoTRULIC2087()
    {
        // Two guarded value-equal literals coexist in the host switch (guards
        // keep both reachable), so there is no host collision to refuse.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(d: Decimal, hi: Boolean, lo: Boolean): String {
              return match d {
                1.0  when hi => "a"
                1.00 when lo => "b"
                _            => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
    }

    [Fact]
    public void Match_DistinctIntegerLiterals_NoTRULIC2087()
    {
        // Numeric literals collide by value. These two values stay distinct;
        // Boolean is excluded because it is not a collidable literal kind.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.Match
            pure Classify(n: Integer): String {
              return match n {
                1 => "a"
                2 => "b"
                _ => "c"
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
    }

    [Theory]
    [InlineData("Integer", "-1", "-1")]
    [InlineData("Integer", "-1", "-(1)")]
    [InlineData("Integer", "-0", "0")]
    [InlineData("Integer", "0xFF", "255")]
    [InlineData("Integer", "-0xFF", "-255")]
    [InlineData("Integer", "-0x0", "0")]
    [InlineData("Decimal", "-1.0", "-1.00")]
    [InlineData("Decimal", "-1.0", "-(1.0)")]
    [InlineData("Decimal", "-0.0", "0.00")]
    public void Match_ValueEqualSignedNumericLiterals_ProduceTRULIC2087(
        string type, string first, string second)
    {
        var (func, symbols) = ParseFunctionWithSymbols($$"""
            module Test.Match
            pure Classify(n: {{type}}): String {
              return match n {
                {{first}} => "a"
                {{second}} => "b"
                _ => "c"
              }
            }
            """);

        var diagnostic = Assert.Single(
            TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols),
            d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        var secondDisplay = second.StartsWith("-(", StringComparison.Ordinal) ? first : second;
        Assert.Contains($"({first} and {secondDisplay})", diagnostic.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // TRULIC2092 — `with` writes to a transitions-governed field (#365).
    // A `with` assignment to a field named in a `transitions on` block, outside
    // that block, bypasses the transition graph (edges a `never` claim rules out become
    // trivially re-enterable), so it is a hard error. Constructors stay legal:
    // they create initial state, they don't traverse an edge.
    // =========================================================================

    [Fact]
    public void With_GovernedFieldWrite_InFunctionBody_ProducesTRULIC2092()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Reset(o: Order): Order {
              return o with { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Equal("TRULIC2092", error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Contains("transitions", error.Message);
        // Located at the offending assignment inside the with-update.
        Assert.Equal(12, error.Location.Line);
        Assert.True(error.Location.Column > 0);
    }

    [Fact]
    public void With_ForbiddenEdgeScenario_ProducesTRULIC2092()
    {
        // The exact #365 bypass: `never Shipped => Draft` is documented as a
        // hard constraint, yet a plain `with` re-enters Draft from any state.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Submitted, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Submit {
                  Draft => Submitted
                }
                Ship {
                  Submitted => Shipped
                }
                never Shipped => Draft because "Audit trail violation"
              }
            }
            pure Reset(o: Order): Order {
              return o with { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
    }

    [Fact]
    public void With_MultipleGovernedWrites_AllReported()
    {
        // Two independent violations in one function body must both surface —
        // reporting only the first would hide the second until a recompile.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              Note: String
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Churn(o: Order, flag: Boolean): Order {
              if (flag) {
                return o with { Status: OrderStatus.Draft }
              }
              return o with { Status: OrderStatus.Shipped, Note: "direct" }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite).ToList();
        Assert.Equal(3, errors.Count);
        Assert.All(errors, e => Assert.Equal(DiagnosticSeverity.Error, e.Severity));
        Assert.Contains(errors, e => e.Location.Line == 14 && e.Message.Contains("'Status'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Location.Line == 16 && e.Message.Contains("'Status'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Location.Line == 16 && e.Message.Contains("'Note'", StringComparison.Ordinal));
    }

    [Fact]
    public void Construct_GovernedField_NoTRULIC2092()
    {
        // The initial-state carve-out: constructors create initial state, they
        // don't traverse an edge, so `Order { Status: ... }` stays legal.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Create(): Order {
              return Order { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void With_NonStatusFieldOnGovernedShape_ProducesTRULIC2092()
    {
        // Every field of a record with a `transitions` block is governed (#1763);
        // sibling fields cannot be mutated via `with` outside a declared transition.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              Note: String
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Annotate(o: Order): Order {
              return o with { Note: "checked" }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("'Note'", error.Message);
        Assert.Contains("'Order'", error.Message);
    }

    [Fact]
    public void With_SameNamedFieldOnUngovernedShape_NoTRULIC2092()
    {
        // Governance keys on the declaring shape, not on the field name — a
        // `Status` field on a shape without transitions is not governed.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Governed {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Free {
              Status: OrderStatus
            }
            pure Reset(f: Free): Free {
              return f with { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void With_DeepIndexedPath_GovernedNestedField_ProducesTRULIC2092()
    {
        // Deep-path writes are covered too: `Items[0].Status` assigns the
        // governed field of the list's element shape.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union ItemStatus { Pending, Packed }
            shape Item {
              Status: ItemStatus
              transitions on Status {
                Pack {
                  Pending => Packed
                }
              }
            }
            shape Order {
              Items: List<Item>
            }
            pure PackFirst(o: Order): Order {
              return o with { Items[0].Status: ItemStatus.Packed }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Item", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_DeepDottedPath_GovernedNestedField_ProducesTRULIC2092()
    {
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union ItemStatus { Pending, Packed }
            shape Item {
              Status: ItemStatus
              transitions on Status {
                Pack {
                  Pending => Packed
                }
              }
            }
            shape Wrapper {
              Inner: Item
            }
            pure PackInner(w: Wrapper): Wrapper {
              return w with { Inner.Status: ItemStatus.Packed }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Item", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_DeepPath_NonStatusNestedFieldOnGovernedShape_ProducesTRULIC2092()
    {
        // A deep path landing on any field of a governed nested shape is rejected (#1763).
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union ItemStatus { Pending, Packed }
            shape Item {
              Status: ItemStatus
              Note: String
              transitions on Status {
                Pack {
                  Pending => Packed
                }
              }
            }
            shape Order {
              Items: List<Item>
            }
            pure AnnotateFirst(o: Order): Order {
              return o with { Items[0].Note: "fragile" }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("'Note'", error.Message);
        Assert.Contains("'Item'", error.Message);
    }

    [Fact]
    public void With_LetBoundBase_GovernedWrite_ProducesTRULIC2092()
    {
        // The base flows through a `let` binding; the write is still a direct
        // governed-field assignment and must not escape through the alias.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Reset(o: Order): Order {
              let copy = o
              return copy with { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
    }


    [Fact]
    public void With_GovernedWrite_InShapeCheckClause_ProducesTRULIC2092()
    {
        var module = TrulicParser.Parse("""
            module Test.With
            union Phase { Empty, Active }
            error Bad { No }
            shape Governed {
              Phase: Phase
              transitions on Phase {
                Go {
                  Empty => Active
                }
              }
            }
            shape Holder {
              G: Governed
              check (G with { Phase: Phase.Active }) == G rejects Bad.No
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var holder = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Name == "Holder");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(holder, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Phase", error.Message);
        Assert.Contains("Governed", error.Message);
        Assert.Equal(14, error.Location.Line);
    }

    [Fact]
    public void TransitionArrow_WithUpdates_NoTRULIC2092()
    {
        // Transition arrows are the sanctioned mutation path: their
        // `with`-updates (next-line and same-line forms, #495) must never be
        // flagged, whichever fields they touch.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Submitted, Shipped }
            shape Order {
              Status: OrderStatus
              Note: String
              transitions on Status {
                Submit {
                  Draft => Submitted
                    with { Note: "submitted" }
                }
                Ship {
                  Submitted => Shipped with { Note: "shipped" }
                }
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void With_GovernedWrites_SurfacedBySemanticAnalyzer_ExactCounts()
    {
        // Full-pipeline lock: a function-body write surfaces through
        // SemanticAnalyzer exactly once. (The projection-handler write went
        // with `projection`, #744 D5.)
        var module = TrulicParser.Parse("""
            module Test.With
            union Phase { Empty, Active }
            union Evt { Bump }
            shape Dash {
              Phase: Phase
              Count: Integer
              transitions on Phase {
                Go {
                  Empty => Active
                }
              }
            }
            pure Reset(d: Dash): Dash {
              return d with { Phase: Phase.Empty }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite)
            .ToList();
        Assert.Equal(14, Assert.Single(errors).Location.Line);
        Assert.All(errors, e =>
        {
            Assert.Equal(DiagnosticSeverity.Error, e.Severity);
            Assert.Contains("Phase", e.Message);
            Assert.Contains("Dash", e.Message);
        });
    }

    [Fact]
    public void With_GovernedFieldWrite_OnEntity_ProducesTRULIC2092()
    {
        // Entities are governed exactly like shapes; the message names the
        // declaring entity so the author can locate the transitions block.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            entity Order {
              Id: Uuid
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Reset(o: Order): Order {
              return o with { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("entity 'Order'", error.Message);
    }

    [Fact]
    public void TransitionArrow_NestedWithOnForeignGovernedShape_ProducesTRULIC2092()
    {
        // The transitions block sanctions the arrow's OWN with-updates, not an
        // arbitrary `with` nested inside their values: writing ANOTHER shape's
        // governed field from an arrow expression is still a graph bypass.
        var module = TrulicParser.Parse("""
            module Test.With
            union ItemStatus { Pending, Packed }
            union OrderStatus { Draft, Submitted }
            shape Item {
              Status: ItemStatus
              transitions on Status {
                Pack {
                  Pending => Packed
                }
              }
            }
            shape Order {
              Status: OrderStatus
              Snapshot: Item
              transitions on Status {
                Submit(extra: Item) {
                  Draft => Submitted
                    with { Snapshot: extra with { Status: ItemStatus.Packed } }
                }
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var order = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Name == "Order");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(order, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Item", error.Message);
        Assert.Equal(18, error.Location.Line);
    }

    [Fact]
    public void With_GovernedFieldWrite_IsNotOverridable()
    {
        // TRULIC2092 is a hard error: the trulic.json severity mechanism must
        // refuse to downgrade it — a knob would void the graph guarantee.
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, "TRULIC2092"));
    }

    [Fact]
    public void With_CallExprBase_GovernedWrite_ProducesTRULIC2092()
    {
        // A call-expression base resolves: the callee's declared return type
        // is statically known, so `MakeOrder() with { Status: ... }` must not
        // bypass the diagnostic.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure MakeOrder(): Order {
              return Order { Status: OrderStatus.Draft }
            }
            pure Reset(): Order {
              return MakeOrder() with { Status: OrderStatus.Draft }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var reset = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Reset");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(reset, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_LetBoundCallBase_GovernedWrite_ProducesTRULIC2092()
    {
        // The let-bound variant: the let's type comes from the
        // callee's declared return type and must not launder the write.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure MakeOrder(): Order {
              return Order { Status: OrderStatus.Draft }
            }
            pure Reset(): Order {
              let o = MakeOrder()
              return o with { Status: OrderStatus.Draft }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var reset = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Reset");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(reset, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(16, error.Location.Line);
    }

    [Fact]
    public void With_OptionMatchArmBinding_GovernedWrite_ProducesTRULIC2092()
    {
        // `Some(o)` binds the payload of an Option<Order>
        // subject — statically known from the subject's declared type argument
        // — so a governed write through the binding must be flagged.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Reset(maybe: Option<Order>, fallback: Order): Order {
              return match maybe {
                Some(o) => o with { Status: OrderStatus.Draft }
                None    => fallback
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var reset = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Reset");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(reset, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(13, error.Location.Line);
    }

    [Fact]
    public void With_UnionMatchArmPositionalBinding_GovernedWrite_ProducesTRULIC2092()
    {
        // A positional payload binding of a declared union
        // variant (`Loaded(o)`) is typed by the variant's declared field.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            union Holder { Empty, Loaded(Value: Order) }
            pure Unwrap(h: Holder, fallback: Order): Order {
              return match h {
                Loaded(o) => o with { Status: OrderStatus.Draft }
                Empty     => fallback
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var unwrap = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Unwrap");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(unwrap, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(14, error.Location.Line);
    }

    [Fact]
    public void With_UnionMatchArmNamedBinding_GovernedWrite_ProducesTRULIC2092()
    {
        // Named-record destructuring (ADR-0013) binds by field name; the
        // binding's type is the variant field's declared type.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            union Holder { Empty, Loaded(Value: Order, Tag: String) }
            pure Unwrap(h: Holder, fallback: Order): Order {
              return match h {
                Loaded { Value: o, Tag: t } => o with { Status: OrderStatus.Draft }
                Empty                       => fallback
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var unwrap = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Unwrap");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(unwrap, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(14, error.Location.Line);
    }

    [Fact]
    public void With_LambdaParamFromListMap_GovernedWrite_ProducesTRULIC2092()
    {
        // A unary lambda passed to a List element method
        // (`map`/`filter`) binds its parameter to the list's element type, so a
        // governed write inside the lambda body must be flagged. Exactly one
        // diagnostic: the outer `Items:` write is an ungoverned field.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Cart {
              Items: List<Order>
            }
            pure ResetAll(c: Cart): Cart {
              return c with { Items: c.Items.map(o => o with { Status: OrderStatus.Draft }) }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var analysis = ModuleAnalysisSet.Build([module]).For(module);
        var resetAll = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "ResetAll");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(resetAll, symbols, analysis);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_FoldLambdaRoles_GovernedWrites_ProduceTRULIC2092()
    {
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure ResetAll(seed: Order, items: List<Order>): Order {
              return items.fold(seed, (acc, item) => acc with { Status: (item with { Status: OrderStatus.Draft }).Status })
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var analysis = ModuleAnalysisSet.Build([module]).For(module);
        var resetAll = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "ResetAll");

        var diagnostics = TransitionAnalyzer.CheckGovernedFieldWrites(resetAll, symbols, analysis)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.TransitionGovernedFieldWrite)
            .ToList();

        Assert.Collection(
            diagnostics,
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 12, 53),
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 12, 74));
    }

    [Fact]
    public void With_ImportedAliasCollection_UsesTheDeclaringModulesAliasChain()
    {
        var shared = TrulicParser.Parse("""
            module Shared
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            type Orders: List<Order>
            """);
        var consumer = TrulicParser.Parse("""
            module Test.With
            import Shared { OrderStatus, Order, Orders }
            pure ResetAll(seed: Order, items: Orders): Order {
              return items.fold(seed, (acc, item) => acc with { Status: (item with { Status: OrderStatus.Draft }).Status })
            }
            """);

        var sharedSymbols = new SymbolTable(shared.Name);
        sharedSymbols.Register(shared);
        var consumerSymbols = new SymbolTable(consumer.Name);
        consumerSymbols.Register(consumer);
        consumerSymbols.ImportFrom(sharedSymbols, consumer.Imports[0]);
        var analysis = ModuleAnalysisSet.Build([shared, consumer]).For(consumer);
        var resetAll = consumer.Declarations.OfType<FunctionDeclarationSyntax>()
            .Single(function => function.Name == "ResetAll");

        var diagnostics = TransitionAnalyzer
            .CheckGovernedFieldWrites(resetAll, consumerSymbols, analysis)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.TransitionGovernedFieldWrite)
            .ToList();

        Assert.Collection(
            diagnostics,
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 4, 53),
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 4, 74));
    }

    [Fact]
    public void With_ImportedAliasAndLocalNamesakes_KeepsEveryGovernedFieldOwner()
    {
        var shared = TrulicParser.Parse("""
            module Shared
            union State { Open, Closed }
            shape Detail {
              Status: State
              transitions on Status {
                Toggle {
                  Open => Closed
                  Closed => Open
                }
              }
            }
            shape Order {
              Status: State
              Detail: Detail
              transitions on Status {
                Toggle {
                  Open => Closed
                  Closed => Open
                }
              }
            }
            type Orders: List<Order>
            """);
        var consumer = TrulicParser.Parse("""
            module Consumer
            import Shared { Orders }

            shape Detail { Status: String }
            shape Order { Status: String, Detail: Detail }

            pure ResetAll(items: Orders): Orders {
              return items.map(item => item with {
                Status: item.Status,
                Detail.Status: item.Detail.Status
              })
            }
            """);
        var symbols = new SymbolTable(consumer.Name);
        symbols.Register(consumer);
        var analysis = ModuleAnalysisSet.Build([shared, consumer]).For(consumer);
        var resetAll = consumer.Declarations.OfType<FunctionDeclarationSyntax>().Single(candidate => candidate.Name == "ResetAll");

        var diagnostics = TransitionAnalyzer.CheckGovernedFieldWrites(resetAll, symbols, analysis)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.TransitionGovernedFieldWrite)
            .ToList();

        Assert.Collection(
            diagnostics,
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 9, 5),
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 10, 5, "Order", "Detail"));
    }

    [Fact]
    public void With_MapThenFold_UsesTheMappedResultType()
    {
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure ResetAll(seed: Order, items: List<Order>): Order
            {
              return items.map(item => item).fold(seed, (acc, item) => acc with { Status: (item with { Status: OrderStatus.Draft }).Status })

              verify "empty leaves seed" {
                (Order { Status: OrderStatus.Draft }, []) == Order { Status: OrderStatus.Draft }
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var analysis = ModuleAnalysisSet.Build([module]).For(module);
        var resetAll = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "ResetAll");

        var diagnostics = TransitionAnalyzer
            .CheckGovernedFieldWrites(resetAll, symbols, analysis)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.TransitionGovernedFieldWrite)
            .ToList();

        Assert.Collection(
            diagnostics,
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 13, 71),
            diagnostic => AssertGovernedStatusDiagnostic(diagnostic, 13, 92));
    }

    private static void AssertGovernedStatusDiagnostic(
        Diagnostic diagnostic, int line, int column, string declaration = "Order", string field = "Status")
    {
        Assert.Equal(DiagnosticCodes.TransitionGovernedFieldWrite, diagnostic.Code);
        Assert.Equal(
            $"Field '{field}' of shape '{declaration}' is governed by its 'transitions' block and cannot be assigned in a 'with' update; every change to '{declaration}' must go through a declared transition",
            diagnostic.Message);
        Assert.Equal(new SourceLocation(line, column), diagnostic.Location);
        Assert.Equal(1, diagnostic.Length);
    }

    [Fact]
    public void With_MatchArmBindingShadowsGovernedOuter_NoFalsePositive()
    {
        // The arm binder re-types the name: `o` inside the arm is the variant's
        // UNGOVERNED payload shape, not the outer governed Order parameter — a
        // write through it must not be flagged against Order.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Free {
              Status: OrderStatus
            }
            union Holder { Empty, Loaded(Value: Free) }
            pure Rewrite(o: Order, h: Holder): Free {
              return match h {
                Loaded(o) => o with { Status: OrderStatus.Draft }
                Empty     => Free { Status: OrderStatus.Draft }
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var rewrite = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Rewrite");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(rewrite, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void With_QualifiedBase_InShapeCheckClause_ProducesTRULIC2092()
    {
        // Fields are PascalCase, so a dotted base in a check clause
        // parses as QualifiedIdentifierExpr (uppercase-rooted), not
        // MemberAccessExpr — the resolver must walk it through field types.
        var module = TrulicParser.Parse("""
            module Test.With
            union ItemStatus { Pending, Packed }
            shape Item {
              Status: ItemStatus
              transitions on Status {
                Pack {
                  Pending => Packed
                }
              }
            }
            shape Wrapper {
              Inner: Item
            }
            error Bad { No }
            shape Holder {
              W: Wrapper
              check (W.Inner with { Status: ItemStatus.Packed }) == W.Inner rejects Bad.No
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var holder = module.Declarations.OfType<ShapeDeclarationSyntax>().First(s => s.Name == "Holder");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(holder, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Item", error.Message);
        Assert.Equal(17, error.Location.Line);
    }

    [Fact]
    public void With_LookedUpItem_GovernedWrite_ProducesTRULIC2092()
    {
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Cart {
              Items: List<Order>
            }
            pure ResetFirst(c: Cart): Option<Order> {
              return match c.Items.get(0) {
                Some(order) => Some(order with { Status: OrderStatus.Draft })
                None => None
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var resetFirst = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "ResetFirst");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(resetFirst, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(16, error.Location.Line);
    }

    [Fact]
    public void With_IfExpressionBase_BothBranchesAgree_ProducesTRULIC2092()
    {
        // An if-expression base resolves when both branches resolve
        // to the same declared type.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Pick(a: Order, b: Order, cond: Boolean): Order {
              return (cond ? a : b) with { Status: OrderStatus.Draft }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var pick = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Pick");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(pick, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(12, error.Location.Line);
    }

    [Fact]
    public void With_IfExpressionBase_BranchTypesDiffer_NoTRULIC2092()
    {
        // Diverging branch types cannot be attributed to one declaration —
        // stay silent rather than guess a branch.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Free {
              Status: OrderStatus
            }
            pure Pick(a: Order, b: Free, cond: Boolean): Free {
              return (cond ? a : b) with { Status: OrderStatus.Draft }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var pick = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Pick");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(pick, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void With_QualifiedVariantConstruction_NotMisattributedToFunction_NoTRULIC2092()
    {
        // `Extra.Cancelled("x")` is a union variant construction. A
        // bare-name fallback to a user function that happens to be named
        // `Cancelled` would misattribute the value's type to that function's
        // return shape and emit a WRONG hard error on a union-typed value.
        var module = TrulicParser.Parse("""
            module Test.With
            union ItemStatus { Pending, Packed }
            shape Item {
              Status: ItemStatus
              transitions on Status {
                Pack {
                  Pending => Packed
                }
              }
            }
            union Extra { Missing, Cancelled(Reason: String) }
            pure Cancelled(reason: String): Item {
              return Item { Status: ItemStatus.Pending }
            }
            pure Probe(): Extra {
              return Extra.Cancelled("x") with { Status: ItemStatus.Packed }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var probe = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Probe");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(probe, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void With_AliasQualifiedImportedCallBase_GovernedWrite_ProducesTRULIC2092()
    {
        // Companion pin: an alias-qualified imported function call
        // (`Shared.MakeOrder()`) resolves through the joined qualified name the
        // import registered — dropping the bare-name fallback must not lose it.
        var sharedModule = TrulicParser.Parse("""
            module Shared
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure MakeOrder(): Order {
              return Order { Status: OrderStatus.Draft }
            }
            """);
        var sharedTable = new SymbolTable(sharedModule.Name);
        sharedTable.Register(sharedModule);

        var probeModule = TrulicParser.Parse("""
            module Test.Probe
            import Shared
            pure Reset(): Order {
              return Shared.MakeOrder() with { Status: OrderStatus.Draft }
            }
            """);
        var probeTable = new SymbolTable(probeModule.Name);
        probeTable.Register(probeModule);
        probeTable.ImportFrom(sharedTable, probeModule.Imports[0]);
        var reset = probeModule.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Reset");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(reset, probeTable);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(4, error.Location.Line);
    }

    [Fact]
    public void ModuleEntryPoint_WithImportedShape_GovernedWrite_ProducesTRULIC2092()
    {
        var sharedModule = TrulicParser.Parse("""
            module Shared
            union State { Open, Closed }
            shape Order {
              Status: State
              transitions on Status {
                Close() { Open => Closed }
              }
            }
            """);
        var sharedTable = new SymbolTable(sharedModule.Name);
        sharedTable.Register(sharedModule);

        var consumerModule = TrulicParser.Parse("""
            module Consumer
            import Shared
            pure Reset(o: Order): Order {
              return o with { Status: State.Open }
            }
            """);
        var consumerTable = new SymbolTable(consumerModule.Name);
        consumerTable.Register(consumerModule);
        consumerTable.ImportFrom(sharedTable, consumerModule.Imports[0]);

        var diagnostics = TransitionAnalyzer.CheckGovernedFieldWrites(
            consumerModule, consumerTable);

        var error = Assert.Single(
            diagnostics, diagnostic =>
                diagnostic.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(4, error.Location.Line);
    }

    [Fact]
    public void With_OptionValueBase_GovernedWrite_ProducesTRULIC2092()
    {
        // `.Value` on an Option<T> field peels to T (mirroring the
        // binder's .Value peeling), so the unwrapped write is attributed.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Holder {
              MaybeOrder: Option<Order>
            }
            pure Reset(h: Holder): Order {
              return h.MaybeOrder.Value with { Status: OrderStatus.Draft }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var reset = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Reset");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(reset, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_FilterChainLambda_GovernedWrite_ProducesTRULIC2092()
    {
        // A same-shape intrinsic (`filter`) keeps the receiver's
        // type, so the chained `map` lambda still binds the element type.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Cart {
              Items: List<Order>
            }
            pure ShipDrafts(c: Cart): Cart {
              return c with { Items: c.Items.filter(o => o.Status == OrderStatus.Draft).map(o => o with { Status: OrderStatus.Shipped }) }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var analysis = ModuleAnalysisSet.Build([module]).For(module);
        var shipDrafts = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "ShipDrafts");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(shipDrafts, symbols, analysis);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_MapResultChainLambda_GovernedWrite_ProducesTRULIC2092()
    {
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            shape Cart {
              Items: List<Order>
            }
            pure Reset(c: Cart): List<Order> {
              return c.Items.map(o => o).map(o => o with { Status: OrderStatus.Draft })
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var reset = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Reset");

        var diagnostics = TransitionAnalyzer.CheckGovernedFieldWrites(reset, symbols);

        var error = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(15, error.Location.Line);
    }

    [Fact]
    public void With_GovernedWrite_InTypeAliasCheck_ProducesTRULIC2092()
    {
        // A refined alias's check clauses are executable code roots
        // (CodeRootEnumerator's contract) and must be walked like shape checks.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            error Bad { No }
            type Verified: Decimal
              check (Order { Status: OrderStatus.Draft } with { Status: OrderStatus.Shipped }).Status == OrderStatus.Shipped rejects Bad.No
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var alias = module.Declarations.OfType<TypeAliasDeclarationSyntax>().First(a => a.Name == "Verified");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(alias, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(13, error.Location.Line);

        // And through the full pipeline (SemanticAnalyzer wiring).
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Equal(1, result.Diagnostics.Count(d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite));
    }

    [Fact]
    public void With_ResultMatchArmBindings_GovernedWrite_ProducesTRULIC2092()
    {
        // Pin: Ok/Error bindings type from the subject's declared
        // Result<T, E> arguments.
        var module = TrulicParser.Parse("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            error Fail { Broken }
            pure Reset(r: Result<Order, Fail>, fallback: Order): Order {
              return match r {
                Ok(o)    => o with { Status: OrderStatus.Draft }
                Error(e) => fallback
              }
            }
            """);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var reset = module.Declarations.OfType<FunctionDeclarationSyntax>().First(f => f.Name == "Reset");

        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(reset, symbols);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("Status", error.Message);
        Assert.Contains("Order", error.Message);
        Assert.Equal(14, error.Location.Line);
    }

    [Fact]
    public void With_UnresolvableBase_NoTRULIC2092()
    {
        // A base whose type cannot be resolved must stay silent rather than
        // guess — the analyzer only flags writes it can attribute to a governed
        // shape.
        var (func, symbols) = ParseFunctionWithSymbols("""
            module Test.With
            union OrderStatus { Draft, Shipped }
            shape Order {
              Status: OrderStatus
              transitions on Status {
                Ship {
                  Draft => Shipped
                }
              }
            }
            pure Reset(o: Unknown): Unknown {
              return o with { Status: OrderStatus.Draft }
            }
            """);
        var diags = TransitionAnalyzer.CheckGovernedFieldWrites(func, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
    }

    [Fact]
    public void ARowThroughAnOverloadedTransition_IsTypedByTheOverloadItsArgumentsSelect()
    {
        // `Go(x: Integer)` comes before `Go(x: Decimal, y: Integer)`: the row
        // `Go(Off, 1.5, 2)` has three positionals, which only the second
        // overload takes, so its slots are that overload's.
        var module = TrulicParser.Parse("""
            module Test.Overloaded

            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Decimal, y: Integer): Off => Dim

                verify "go" {
                  Go(Off, 1.5, 2) == Dim
                }
              }
            }
            """);
        var light = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
        var row = light.Transitions!.VerifyBlocks.Single().Assertions.Single();

        var slots = ModuleAnalysis.Build(module, [module]).Facts.RowSlotsOf(row);
        Assert.Equal(
            [("Light", "Light"), ("x", "Decimal"), ("y", "Integer")],
            slots.Select(slot => (slot.Name, slot.Declared!.Head)));
    }

    private const string OverloadsOfOneCount = """
        module Test.Overloads

        type Cents: Integer
        type Euros: Integer
        enum Way { Card, Cash }
        enum Side { Left, Card }
        const Fee: Euros = 3
        const Cost: Cents = 3
        const Count: Integer = 3
        shape Box<T> { V: T }
        union Holder<T> {
          Nothing
          Held(V: T)
        }
        union Pay(Cents, Decimal)
        shape Parcel { To: String }
        union Post { Wire(To: String), Parcel(To: String), Other }
        union Sent(Parcel, Integer)
        union Method {
          Wire(To: String)
          Cash
        }
        const Codes: List<Integer> = [1, 2]
        pure Half(n: Integer): Rational {
          return n / 2
          verify "half" {
            (4) == 2
          }
        }

        {{union}}
          transitions {
            using [Moment]
            {{first}}
            {{second}}
            {{union rows}}
          }
        }
        {{shape rows}}
        """;

    // Each source calls one of two transitions `Go` that take the same number of inputs.
    private static ParsedModule Overloads(string first, string second, string input, bool decorated)
    {
        string Rows(string state) => $$"""
            verify "go" {
                Go({{state}}, {{input}}, Moment: "2026-01-01T00:00:00Z") rejects NotAllowed
              }
            """;
        return TrulicParser.Parse(OverloadsOfOneCount
            .Replace("{{union}}", "union Light {\n  Off\n  On", StringComparison.Ordinal)
            .Replace("{{first}}", first, StringComparison.Ordinal)
            .Replace("{{second}}", second, StringComparison.Ordinal)
            .Replace("{{union rows}}", decorated ? "" : Rows("Off"), StringComparison.Ordinal)
            .Replace("{{shape rows}}", !decorated ? "" : $$"""
                shape Lamp {
                  State: Light
                  example Dark { State: Light.Off }
                  transitions on State {
                    {{Rows("Lamp.Dark")}}
                  }
                }
                """, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("n: Integer", "text: String", "1", "n")]
    [InlineData("n: Integer", "text: String", "\"a\"", "text")]
    [InlineData("n: Integer", "text: String", "(\"a\")", "text")]
    [InlineData("n: Decimal", "text: String", "1", "n")]
    [InlineData("n: Decimal", "whole: Integer", "1", "whole")]
    [InlineData("n: Decimal", "whole: Integer", "1.5", "n")]
    [InlineData("share: Rational", "n: Decimal", "1", "n")]
    [InlineData("cents: Cents", "n: Integer", "1", "n")]
    [InlineData("cents: Cents", "euros: Euros", "Fee", "euros")]
    [InlineData("cents: Cents", "text: String", "1", "cents")]
    [InlineData("n: Integer", "share: Rational", "Half(3)", "share")]
    [InlineData("n: Integer", "share: Rational", "Count + 1", "n")]
    [InlineData("n: Integer", "share: Rational", "Count / 2", "share")]
    [InlineData("way: Way", "side: Side", "Left", "side")]
    [InlineData("way: Way", "side: Side", "Cash", "way")]
    [InlineData("way: Way", "side: Side", "Side.Card", "side")]
    [InlineData("text: String", "all: List<Integer>", "[]", "all")]
    [InlineData("all: List<String>", "numbers: List<Decimal>", "[1, 2]", "numbers")]
    [InlineData("text: String", "maybe: Option<Integer>", "None", "maybe")]
    [InlineData("n: Integer", "at: Instant", "\"2026-02-01T10:00:00Z\"", "at")]
    [InlineData("text: String", "at: Instant", "\"2026-02-01T10:00:00Z\"", "text")]
    [InlineData("cents: Cents", "n: Decimal", "1", "n")]
    [InlineData("cents: Cents", "n: Decimal", "Fee", "n")]
    [InlineData("share: Rational", "n: Decimal", "1.5", "n")]
    [InlineData("numbers: Option<Integer>", "texts: Option<String>", "Some(\"a\")", "texts")]
    [InlineData("way: Option<Way>", "side: List<Side>", "[Left]", "side")]
    [InlineData("numbers: Box<Integer>", "texts: Box<String>", "Box { V: \"a\" }", "texts")]
    [InlineData("numbers: Box<Integer>", "decimals: Box<Decimal>", "Box<Decimal> { V: 1 }", "decimals")]
    [InlineData("numbers: Holder<Integer>", "texts: Holder<String>", "Held(\"a\")", "texts")]
    [InlineData("n: Integer", "method: Method", "Method.Wire { To: \"a\" }", "method")]
    [InlineData("method: Method", "post: Post", "Post.Wire { To: \"a\" }", "post")]
    [InlineData("method: Method", "parcel: Parcel", "Parcel { To: \"a\" }", "parcel")]
    [InlineData("n: Integer", "parcel: Parcel", "Parcel { To: \"a\" }", "parcel")]
    [InlineData("parcel: Parcel", "sent: Sent", "Parcel { To: \"a\" }", "parcel")]
    [InlineData("n: Decimal", "text: String", "1 == 1 ? 1.5 : 2.5", "n")]
    [InlineData("share: Rational", "n: Decimal", "1 == 1 ? 1.5 : 2.5", "n")]
    [InlineData("text: String", "all: List<Decimal>", "[match Count { 1 => 1.5, _ => 2.5 }]", "all")]
    [InlineData("text: String", "all: List<Decimal>", "List.Repeat(1.5, 2)", "all")]
    [InlineData("found: Boolean", "at: Instant", "1 == 1 ? \"2026-02-01T10:00:00Z\" : \"2026-02-02T10:00:00Z\"", "at")]
    [InlineData("n: Integer", "text: String", "match Some(Count) { Some(v) => v, None => 0 }", "n")]
    [InlineData("found: Boolean", "side: Side", "1 == 1 ? Left : Card", "side")]
    [InlineData("numbers: Option<Integer>", "texts: Option<String>", "1 == 1 ? Some(\"a\") : None", "texts")]
    [InlineData("text: String", "method: Method", "Wire(\"a\")", "method")]
    [InlineData("text: String", "found: Boolean", "Codes.contains(1)", "found")]
    [InlineData("text: String", "codes: List<Integer>", "Codes.map(c => c + 1)", "codes")]
    [InlineData("text: String", "methods: List<Method>", "Codes.map(c => Method.Wire { To: \"a\" })", "methods")]
    [InlineData("numbers: Map<String, Integer>", "texts: Map<String, String>", "Map { \"a\": \"b\" }", "texts")]
    [InlineData("n: Integer", "pay: Pay", "Cost", "n")]
    [InlineData("text: String", "pay: Pay", "Cost", "pay")]
    public void TheInputTypesSelectTheOverload(string first, string second, string input, string selected)
    {
        foreach (var decorated in new[] { false, true })
            foreach (var (one, other) in new[] { (first, second), (second, first) })
            {
                var module = Overloads($"Go({one}): On => Off", $"Go({other}): On => Off", input, decorated);
                Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
                var row = module.Declarations
                    .Select(d => d switch
                    {
                        UnionDeclarationSyntax union => union.Transitions,
                        ShapeDeclarationSyntax shape => shape.Transitions,
                        _ => null,
                    })
                    .Single(t => t is { VerifyBlocks.Count: 1 })!.VerifyBlocks[0].Assertions.Single();
                Assert.Equal([decorated ? "Lamp" : "Light", selected, "Moment"],
                    ModuleAnalysis.Build(module, [module]).Facts.RowSlotsOf(row).Select(slot => slot.Name));
            }
    }

    [Theory]
    [InlineData("Go(cents: Cents): On => Off", "Go(euros: Euros): On => Off", "1", "TRULIC2157",
        "the inputs fit more than one `Go`: `Go(cents: Cents)` and `Go(euros: Euros)`. "
        + "To choose one, pass a constant that has the type of its parameter")]
    [InlineData("Go(way: Way): On => Off", "Go(side: Side): On => Off", "Card", "TRULIC2133",
        "Variant 'Card' is written without its union, and its position does not give one union. "
        + "'Way' and 'Side' each declare it; write the union: 'Way.Card' or 'Side.Card'.")]
    [InlineData("Go(a: Integer, b: Decimal): On => Off", "Go(a: Decimal, b: Integer): On => Off", "1, 2", "TRULIC2157",
        "the inputs fit more than one `Go`: `Go(a: Integer, b: Decimal)` and `Go(a: Decimal, b: Integer)`. "
        + "To choose one, pass a constant that has the type of its parameter")]
    [InlineData("Go(n: Integer): On => Off", "Go(text: String): On => Off", "true", "TRULIC2115",
        "no `Go` takes these inputs. The overloads are `Go(n: Integer)` and `Go(text: String)`")]
    [InlineData("Go(n: Integer): On => Off", "Go(text: String): On => Off", "Some(1)", "TRULIC2115",
        "no `Go` takes these inputs. The overloads are `Go(n: Integer)` and `Go(text: String)`")]
    [InlineData("Go(n: Integer): On => Off", "Go(box: Box<String>): On => Off", "Some(1)", "TRULIC2115",
        "no `Go` takes these inputs. The overloads are `Go(n: Integer)` and `Go(box: Box<String>)`")]
    [InlineData("Go(cents: Cents): On => Off", "Go(pay: Pay): On => Off", "1", "TRULIC2168", null)]
    public void InputsThatSelectNoOverload_AreOneError(
        string first, string second, string input, string code, string? message)
    {
        foreach (var decorated in new[] { false, true })
        {
            var errors = SemanticAnalyzer.Analyze([Overloads(first, second, input, decorated)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error);
            var error = Assert.Single(errors);
            Assert.Equal((code, message ?? error.Message), (error.Code, error.Message));
        }
    }

    [Theory]
    [InlineData("item: T", "n: Integer", "Held(\"a\"), 1", "n")]
    [InlineData("item: T", "n: Integer", "Held(\"a\"), \"b\"", "item")]
    [InlineData("item: T", "n: Integer", "Held(1), 1", "n")]
    [InlineData("item: T", "n: Decimal", "Held(1), 1", "item")]
    [InlineData("item: T", "n: Decimal", "Held(1), 1.5", "n")]
    [InlineData("item: T", "share: Rational", "Held(1.5), 1.5", "share")]
    [InlineData("items: List<T>", "texts: List<String>", "Held(1), [2]", "items")]
    [InlineData("maybe: Option<T>", "item: T", "Held(1), Some(2)", "maybe")]
    [InlineData("text: String", "n: Integer", "Held(1), true", null)]
    public void AGenericHost_ComparesItsInstance(string first, string second, string inputs, string? selected)
    {
        foreach (var (one, other) in new[] { (first, second), (second, first) })
        {
            var module = TrulicParser.Parse($$"""
                module Test.Crates
                union Crate<T> {
                  Nothing
                  Held(V: T)
                  transitions {
                    Go({{one}}): Nothing => Nothing
                    Go({{other}}): Nothing => Nothing
                    verify "go" {
                      Go({{inputs}}) rejects NotAllowed
                    }
                  }
                }
                """);
            var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(selected is null ? ["TRULIC2115"] : [], errors.Select(error => error.Code));
            var row = Assert.IsType<UnionDeclarationSyntax>(Assert.Single(module.Declarations)).Transitions!.VerifyBlocks[0].Assertions.Single();
            Assert.Equal(selected, ModuleAnalysis.Build(module, [module]).Facts.RowSlotsOf(row).ElementAtOrDefault(1)?.Name);
        }
    }

    [Theory]
    [InlineData("Part", "1", "Decimal", "n")]
    [InlineData("1.5", "1", "Decimal", "n")]
    [InlineData("\"a\"", "1", "Decimal", "n")]
    [InlineData("\"a\"", "\"b\"", "Decimal", "item")]
    [InlineData("Fee", "Fee", "Decimal", "n")]
    [InlineData("1", "1", "Decimal", "item")]
    [InlineData("Some(1)", "Some(1)", "Option<Decimal>", "item")]
    [InlineData("[None, Some(-1)]", "[Some(1)]", "List<Option<Decimal>>", "item")]
    [InlineData("[1, 0.5]", "[Part]", "List<Decimal>", "item")]
    [InlineData("Map { \"a\": Some(1) }", "Map { \"a\": Some(1) }", "Map<String, Option<Decimal>>", "item")]
    [InlineData("List.Repeat(Some(1), 2)", "[Some(2)]", "List<Option<Decimal>>", "item")]
    [InlineData("Bag { V: 1 }", "Bag<Integer> { V: 2 }", "Bag<Decimal>", "item")]
    [InlineData("Wrap.On(1)", "Whole", "Wrap<Decimal>", "item")]
    public void AStepOfAGenericHost_TakesTheInstanceOfTheStepBefore(string start, string input, string type, string selected)
    {
        foreach (var (one, other) in new[] { ("item: T", $"n: {type}"), ($"n: {type}", "item: T") })
        {
            var module = TrulicParser.Parse($$"""
                module Test.Crates
                const Part: Rational = 0.5
                const Fee: Decimal = 1.5
                const Whole: Wrap<Integer> = Wrap.On(2)
                shape Bag<V> { V: V }
                union Wrap<V> { On(V: V), Off }
                union Crate<T> {
                  Nothing
                  Held(V: T)
                  transitions {
                    init Nothing
                    Fill(v: T): Nothing => Held(v)
                    Go({{one}}): Held => Nothing
                    Go({{other}}): Held => Nothing
                    verify "steps" {
                      Fill(Nothing, {{start}}) == Held({{start}})
                      then Go({{input}}) == Nothing
                    }
                  }
                }
                """);
            Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message));
            var step = module.Declarations.OfType<UnionDeclarationSyntax>().Single(union => union.Transitions is not null).Transitions!.VerifyBlocks[0].Assertions[1];
            Assert.Equal(selected, ModuleAnalysis.Build(module, [module]).Facts.RowSlotsOf(step)[1].Name);
        }
    }

    [Fact]
    public void AStepThatFitsNoOverload_IsNotTakenForTheCreation()
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Steps
            union Light {
              Off
              On
              transitions {
                Go(n: Integer, text: String): init => Off
                Go(n: Integer): Off => On
                verify "steps" {
                  Go(1, "a") == Off
                  then Go("a") == On
                }
              }
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
        var error = Assert.Single(errors);
        Assert.Equal(("TRULIC2115", 10), (error.Code, error.Location.Line));
    }

    [Fact]
    public void ACarriedStateCannotSelectACreationOverload()
    {
        var error = Assert.Single(RowErrors("""
            Go(1, 2) == Off
                  then Go(5, 6, Moment: "2026-01-01T00:00:00Z") == Off
            """, "Go(n: Integer, m: Integer): init => Off", "using [Moment]"));
        Assert.Equal(("TRULIC2115", 15), (error.Code, error.Location.Line));
    }

    private const string Overloaded = """
        module Test.Overloaded

        union Light {
          Off
          On
          Dim

          transitions {
            {{using}}
            Go(x: Integer): Off => On
            {{second}}

            verify "go" {
              {{row}}
            }
          }
        }
        """;

    [Theory]
    [InlineData("", "Go(Off, 1, Moment: \"2026-02-01T10:00:00Z\") == On")]
    [InlineData("Go(x: Integer, at: Instant): Off => Dim", "Go(Off, 1, \"2026-02-01T10:00:00Z\") == On")]
    [InlineData("Go(y: Integer): Off => Dim", "Go(Off, 1, \"2026-02-01T10:00:00Z\") == On")]
    public void OnlyAnUnambiguousTransitionCapabilityGetsALabel(string second, string expected)
    {
        const string row = """Go(Off, 1, "2026-02-01T10:00:00Z") == On""";
        var source = Overloaded.Replace("{{using}}", "using [Moment]", StringComparison.Ordinal)
            .Replace("{{second}}", second, StringComparison.Ordinal)
            .Replace("{{row}}", row, StringComparison.Ordinal);
        var result = Assert.Single(VerifyRowLabelRewriter.Rewrite([source]));
        Assert.Equal(source.Replace(row, expected, StringComparison.Ordinal), result.Output);
    }

    private static List<Diagnostic> RowErrors(string row, string second = "", string usingLine = "") =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(Overloaded
                .Replace("{{row}}", row, StringComparison.Ordinal)
                .Replace("{{second}}", second, StringComparison.Ordinal)
                .Replace("{{using}}", usingLine, StringComparison.Ordinal))]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Theory]
    [InlineData("Go(seed: Light): init => Off", true)]
    [InlineData("Go: init => Off", false)]
    [InlineData("Go(seed: Integer): init => Off", false)]
    public void OnlyAnExistingStateAddsAReceiverToTheSignature(string creation, bool duplicate)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Light
            union Light {
              Off
              On
              transitions {
                {{creation}}
                Go: Off => On
              }
            }
            """)]);
        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
        if (!duplicate)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(("TRULIC2003", 7, 5), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("Transition 'Go' on 'Light' already takes (Light). Change the name or parameter types.", error.Message);
    }

    [Fact]
    public void OverloadsThatCoincideOnAnImportedUnionPointToTheDecoratingBlock()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module Shop.Boxes
                union Box<T> {
                  Empty
                  Full
                  transitions {
                    Fill(x: T): Empty => Full
                    Fill(x: Integer): Empty => Full
                  }
                }
                """),
            TrulicParser.Parse("""
                module Shop.Crates
                import Shop.Boxes
                shape Crate {
                  Box: Box<Integer>
                  transitions on Box { }
                }
                """)]);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2003", 5, 3), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("Transition 'Fill' on 'Crate' already takes (Crate, Integer). Change the name or parameter types.", error.Message);
    }

    [Fact]
    public void DuplicateCommandSignatureReportsTheSecondDeclaration()
    {
        var error = Assert.Single(RowErrors("Go(Off, 1) == On", "Go(y: Integer): Off => Dim"));
        Assert.Equal(("TRULIC2003", 11, 5), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("Transition 'Go' on 'Light' already takes (Light, Integer). Change the name or parameter types.", error.Message);
    }

    [Theory]
    [InlineData("Go(Off, 1, 2) == On", "", "", "'Go' takes 2 arguments (the state and 1 parameter), and this row passes 3.")]
    [InlineData("Go(Off) == On", "", "", "'Go' takes 2 arguments (the state and 1 parameter), and this row passes 1.")]
    [InlineData("Go(Off, 1, 2, 3) == On", "Go(x: Integer, y: Integer): Off => Dim", "",
        "'Go' takes 2 or 3 arguments, the state first, one for each parameter of an overload, and this row passes 4.")]
    [InlineData("Go(Off, 1, 2, 3) == On", "", "using [Moment]",
        "'Go' takes 2 or 3 arguments, the state first, one for each parameter, then the block's capabilities, and this row passes 4.")]
    public void AVerifyRowPassingACountTheTransitionDoesNotTake_IsTRULIC2128_AtTheRow(
        string row, string second, string usingLine, string message)
    {
        // A wrong count used to reach the C# compiler as TRULIC0001 in the
        // generated manifest.
        // (A positional the block's capability takes may also misfit it,
        // which TRULIC2115 reports beside.)
        var error = Assert.Single(RowErrors(row, second, usingLine), d => d.Code == DiagnosticCodes.FunctionCallArity);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("Go(Off, 1) == On", "", "")]
    [InlineData("Go(Off, 1, 2) == Dim", "Go(x: Integer, y: Integer): Off => Dim", "")]
    [InlineData("Go(Off, 1) == On", "", "using [Moment]")]
    public void AVerifyRowPassingACountTheTransitionTakes_IsSilent(string row, string second, string usingLine)
    {
        Assert.Empty(RowErrors(row, second, usingLine));
    }

    [Theory]
    [InlineData("""
        module Review.Duplicate
        union Box<T, T> {
          Empty
          Full
          transitions {
            Fill: Empty => Full
          }
        }
        shape Holder {
          Box: Box<Integer, String>
          transitions on Box {
            Fill: Empty => Full
          }
        }
        """,
        "TRULIC2003 Error 12:5 transition 'Fill' in the `transitions on Box` block of shape 'Holder' declares an arrow, "
            + "but union 'Box' declares its graph in its own `transitions` block; this block adds clauses only")]
    [InlineData("""
        module Review.Creation
        union Box<T, T> {
          Empty
          Full
          transitions {
            Make: init => Empty
          }
        }
        shape Holder {
          Box: Box<Integer, String>
          transitions on Box {
          }
        }
        """,
        "TRULIC2021 Warning 5:3 State 'Full' in union 'Box' is unreachable: no route from `init` enters it")]
    public void ADecoratingBlockThatTakesOverNoTransition_IsAnalysed_WhenItsUnionRepeatsATypeParameter(
        string source, string expected)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);

        Assert.Equal(["TRULIC2003 Error 2:14 Box declares the type parameter 'T' twice.", expected],
            result.Diagnostics.OrderBy(d => d.Location.Line)
                .Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    [Theory]
    [InlineData("Pay(state, amount) == amount",
        "13:29 A value of type `Integer` cannot fill the `Status` slot required here by the expected value of a verify row on 'Status'")]
    [InlineData("Pay(amount, amount) == Status.Paid",
        "13:11 A value of type `Integer` cannot fill the `Status` slot required here by the receiver of transition 'Pay'")]
    [InlineData("Pay(state, state) == Status.Paid",
        "13:18 A value of type `Status` cannot fill the `Integer` slot required here by parameter 'amount' of transition 'Pay'")]
    public void AClaimOnATransition_TakesAndExpectsValuesOfTheDeclaredTypes(string claim, string expected)
    {
        IReadOnlyList<Diagnostic> Errors(string row) => [.. SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Claims

            union Status {
              Open
              Paid

              transitions {
                Pay(amount: Integer) {
                  Open => Paid when amount >= 10
                  Open => Open
                }
                verify "high" forall (state, amount) where amount >= 10 {
                  {{row}}
                }
              }
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

        Assert.Empty(Errors("Pay(state, amount) == Status.Paid"));
        var error = Assert.Single(Errors(claim));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.StartsWith(expected, $"{error.Location.Line}:{error.Location.Column} {error.Message}", StringComparison.Ordinal);
    }
}
