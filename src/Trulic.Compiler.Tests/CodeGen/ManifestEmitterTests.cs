using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Tests for <see cref="ManifestEmitter"/>. The emitter produces a
/// per-module <c>__TrulicVerificationManifest</c> static class whose
/// <c>VerifyEntries</c> array is walked by the unified verification
/// runtime (ADR-0002) to execute each verify assertion.
/// </summary>
public class ManifestEmitterTests
{
    private static string EmitManifest(string source)
    {
        var module = TrulicParser.Parse(source);
        var outputs = ManifestEmitter.Emit(module).ToList();
        return string.Join("\n", outputs.Select(o => o.SourceText));
    }

    [Fact]
    public void Emits_Single_File_Per_Module()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }

            pure Triple(n: Integer): Integer
            {
              return n * 3

              verify "Triple value" {
                (3) == 9
              }
            }
            """);

        var outputs = ManifestEmitter.Emit(module).ToList();

        Assert.Single(outputs);
        Assert.EndsWith("__TrulicVerificationManifest.g.cs", outputs[0].HintName);
    }

    [Fact]
    public void Emits_Manifest_Class_With_VerifyEntries()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        Assert.Contains("__TrulicVerificationManifest", code);
        Assert.Contains("VerifyEntries", code);
        Assert.Contains("Trulic.Runtime.Internal.Verification", code);
    }

    // -----------------------------------------------------------------------
    // #306: manifest emits into the resolved emit namespace
    // -----------------------------------------------------------------------

    [Fact]
    public void Manifest_WithoutPrefix_UsesModuleNameNamespace()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        Assert.Contains("namespace Test.V.Verification;", code);
        Assert.DoesNotContain("using Test.V;", code);
        Assert.Contains("global::Test.V.VFunctions.Double", code);
    }

    [Fact]
    public void Manifest_ConfigNamespacePrefix_UsesResolvedNamespace()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);
        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme.Domain");

        var code = string.Join("\n",
            ManifestEmitter.Emit(module, [], sourceFile: "", config: config)
                .Select(o => o.SourceText));

        Assert.Contains("namespace Acme.Domain.Test.V.Verification;", code);
        Assert.DoesNotContain("using Acme.Domain.Test.V;", code);
        Assert.Contains("global::Acme.Domain.Test.V.VFunctions.Double", code);
        Assert.DoesNotContain("namespace Test.V.Verification;", code);
        Assert.DoesNotContain("using Test.V;", code);
        // Domain identity is untouched by the emit namespace: the runtime
        // groups verify entries by the Trulic module name, not the C# namespace.
        Assert.Contains("TargetFunction: \"Test.V.Double\"", code);
    }

    [Fact]
    public void Equality_Verify_Calls_Pass_Or_Fail_On_RunContext()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        // Run delegate must invoke the function under test and dispatch
        // pass/fail through the RunContext, not throw Xunit assertions.
        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
        Assert.Contains("Double(", code);
        Assert.DoesNotContain("[Fact]", code);
        Assert.DoesNotContain("Assert.Equal", code);
    }

    [Fact]
    public void Comparison_Verify_Emits_Ordering_Check_Not_Equality()
    {
        // A verify row that uses `<=` (or any non-`==` comparison) must
        // emit a real ordering check — not silently degenerate to
        // equality. Before comparisons were wired through ManifestEmitter,
        // `(2) <= 4` produced the same `EqualityComparer.Equals` call as
        // `(2) == 4`, so a verify of `(2) <= 4` would compare 4 with 4
        // and pass for the wrong reason; bumping the RHS to `(2) <= 3`
        // would still pass.
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "less or equal" {
                (2) <= 5
              }
            }
            """);

        Assert.Contains(
            "global::Trulic.Runtime.Internal.TrulicOrdering.Compare<long>((long)(__comparisonActual), (long)(__expected)) <= 0",
            code);
        // The ordering operator must not fall back to the equality path.
        Assert.DoesNotContain(
            "global::Trulic.Runtime.Internal.TrulicEquality.AreEqual",
            code);
    }

    [Fact]
    public void Manifest_Entry_Carries_Source_Span()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        // Each entry's Name / Block / Line / Column are populated so
        // the runtime can point diagnostics at the .trulic source.
        Assert.Contains("Name:", code);
        Assert.Contains("Block:", code);
        Assert.Contains("Line:", code);
        Assert.Contains("Column:", code);
    }

    [Fact]
    public void LogicHash_IsPopulated_WhenModuleContextProvided()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        var withContext = string.Join("\n",
            ManifestEmitter.Emit(module, new[] { module }).Select(o => o.SourceText));
        var withoutContext = string.Join("\n",
            ManifestEmitter.Emit(module).Select(o => o.SourceText));

        // With the full module set the Logic Hash (#207) is the function's
        // transitive content hash — non-zero. The no-context convenience
        // overload (snapshot tests, benchmarks) has no call-closure to fold
        // and falls back to 0UL.
        Assert.DoesNotContain("LogicHash: 0UL", withContext);
        Assert.Contains("LogicHash: 0UL", withoutContext);
    }

    [Fact]
    public void Rejection_Verify_Asserts_Result_Is_Error_With_Variant()
    {
        var code = EmitManifest("""
            module Test.V

            error DivError {
              DivByZero
            }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects DivError
            {
              return a / b

              verify "Rejects on zero" {
                (10, 0) rejects DivError.DivByZero
              }
            }
            """);

        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
        Assert.Contains("DivByZero", code);
        Assert.Contains("SafeDiv(", code);
    }

    [Fact]
    public void Module_Without_Verifies_Emits_Nothing()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2
            }
            """);

        var outputs = ManifestEmitter.Emit(module).ToList();

        Assert.Empty(outputs);
    }

    /// <summary>A module with no verify row, claim or judged value emits no manifest when another module it imports has
    /// rows. The written module answers before the emitter binds it.</summary>
    [Fact]
    public void ModuleWithoutVerificationEntries_EmitsNoManifest_BesideAnImportedModuleWithRows()
    {
        var library = TrulicParser.Parse("""
            module Test.Lib

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "doubles" {
                (2) == 4
              }
            }
            """);
        var module = TrulicParser.Parse("""
            module Test.App
            import Test.Lib

            pure Quadruple(n: Integer): Integer
            {
              return Double(Double(n))
            }
            """);

        Assert.Empty(ManifestEmitter.Emit(module, [module, library]));
        Assert.Single(ManifestEmitter.Emit(library, [module, library]));
    }

    [Fact]
    public void Multiple_Assertions_In_Block_Produce_Separate_Entries()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
                (5) == 10
                (0) == 0
              }
            }
            """);

        // Three assertions = three VerifyEntry instances. Counting
        // `new VerifyEntry(` (with the open paren) avoids matching the
        // array declaration `new VerifyEntry[]`.
        var occurrences = 0;
        var index = 0;
        while ((index = code.IndexOf("new global::Trulic.Runtime.Internal.Verification.VerifyEntry(", index, System.StringComparison.Ordinal)) != -1)
        {
            occurrences++;
            index++;
        }
        Assert.Equal(3, occurrences);
    }

    [Fact]
    public void Pattern_Verify_Emits_Per_Field_Equality_With_Type_Coercion()
    {
        // Pattern expectations exercise ResolvePathType + CoerceValue +
        // LiteralCastType — the alias-aware equality path that the equality
        // verify also uses but only through a single field.
        var code = EmitManifest("""
            module Test.V

            shape Point {
              X: Integer
              Y: Integer
            }

            pure Origin(): Point
            {
              return Point { X: 0, Y: 0 }

              verify "origin" {
                () is { X: 0, Y: 0 }
              }
            }
            """);

        Assert.Contains("__mismatch", code);
        Assert.Contains("TrulicEquality.AreEqual", code);
        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
    }

    [Fact]
    public void Pattern_Verify_With_Boolean_Predicates_Roots_Members_At_Result()
    {
        // A predicate item inside `is { ... }` evaluates a Boolean expression
        // whose bare members resolve against the function result: `Total`
        // becomes `__value.Total` and the `.contains` intrinsic maps to
        // `.Contains`. Variant/example references (none here) would stay bare.
        var code = EmitManifest("""
            module Test.V

            shape Order {
              Total: Decimal
              Items: List<String>
            }

            pure Build(): Order
            {
              return Order { Total: 60.00, Items: ["widget"] }

              verify "constraints" {
                () is {
                  Total > 50.00,
                  Items.contains("widget"),
                }
              }
            }
            """);

        Assert.Contains("__mismatch", code);
        // Predicate members are rooted at the result variable.
        Assert.Contains("__value.Total", code);
        Assert.Contains("global::Trulic.Runtime.Rational.ParseExact(\"50.00\")", code);
        Assert.Contains("__value.Items.Contains(", code);
        // The mismatch label preserves the predicate's source text.
        Assert.Contains("Total > 50.00", code);
        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
    }

    [Fact]
    public void Pattern_Predicate_Roots_Members_Inside_Rounded_Division()
    {
        // A rounded-division predicate is not a leaf: both operands must have
        // their subject members rooted, otherwise the emitted C# references
        // undefined locals `Total` / `Guests` and fails to compile.
        var code = EmitManifest("""
            module Test.V

            shape Bill {
              Total: Decimal
              Guests: Integer
            }

            pure Build(): Bill
            {
              return Bill { Total: 100.00, Guests: 4 }

              verify "constraints" {
                () is {
                  Total / Guests rounded HalfUp to 2 > 1.00,
                }
              }
            }
            """);

        Assert.Contains("__value.Total", code);
        Assert.Contains("__value.Guests", code);
    }

    [Fact]
    public void Pattern_Predicate_Roots_Members_Inside_Match_But_Leaves_Patterns_Bare()
    {
        // A match predicate roots the subject and the arm bodies, but the arm
        // patterns are variant references and must stay bare (rooting them would
        // emit `__value.Active`, which is not a field).
        var code = EmitManifest("""
            module Test.V

            union State {
              Active
              Closed
            }

            shape Order {
              Current: State
              Flag: Boolean
            }

            pure Build(): Order
            {
              return Order { Current: State.Active, Flag: true }

              verify "constraints" {
                () is {
                  match Current { Active => Flag, Closed => false },
                }
              }
            }
            """);

        // Subject and arm body are rooted at the result variable.
        Assert.Contains("__value.Current", code);
        Assert.Contains("__value.Flag", code);
        // The arm pattern stays a bare variant reference, never `__value.Active`.
        Assert.DoesNotContain("__value.Active", code);
    }

    [Fact]
    public void Pattern_Predicate_Match_Arm_Binding_IsUsedAsIs()
    {
        // A destructuring arm pattern (`Cancelled(reason)`) binds `reason`; the
        // body's `reason` references the bound variable, and the subject's
        // field `Reason` is not read. A binder is lowercase (#1241, D16), so it
        // never shares a field's spelling. The match subject (`Current`) still
        // roots at the result.
        var code = EmitManifest("""
            module Test.V

            union Status {
              Active
              Cancelled(Reason: String)
            }

            shape Order {
              Current: Status
              Reason: String
            }

            pure Build(): Order
            {
              return Order { Current: Status.Active, Reason: "n" }

              verify "constraints" {
                () is {
                  match Current { Cancelled(reason) => reason == "x", _ => false },
                }
              }
            }
            """);

        Assert.Contains("__value.Current", code);
        // The bound pattern variable is used as-is in the arm body. #586: the
        // positional pattern reads the variant's declared payload field — the
        // emitted `Variants.Cancelled` record has no `Deconstruct`, so
        // `Cancelled(reason)` was not compilable C#.
        Assert.Contains("Status.Variants.Cancelled", code);
        Assert.Contains(".Reason is var reason", code);
        Assert.Contains(
            "global::Trulic.Runtime.Internal.TrulicEquality.AreEqual<string>(reason, \"x\")",
            code);
        // The subject's field is not read.
        Assert.DoesNotContain("__value.Reason", code);
    }

    [Fact]
    public void Pattern_Predicate_Roots_Members_On_Result_Success_Type()
    {
        // An extern function returning Result<Account, E> unwraps to the success
        // type (`__value = __result.Value`), so predicate members root against
        // Account, not the `Result` wrapper. Otherwise `Amount` stays bare and
        // the emitted manifest references an undefined local.
        var typesModule = TrulicParser.Parse("""
            module App.Types

            shape Account {
              Amount: Decimal
            }
            """);
        var externModule = TrulicParser.Parse("""
            extern module Lib.Bank impl "Bank.impl.cs"

            import App.Types

            error BankError {
              Denied(Reason: String)
            }

            public extern Build(): Result<Account, BankError>
              verify "positive" {
                () is { Amount > 0.00 }
              }
            """);

        var manifest = string.Join("\n",
            ManifestEmitter.Emit(externModule, new[] { typesModule }).Select(o => o.SourceText));

        Assert.Contains("__value.Amount", manifest);
    }

    [Fact]
    public void Pattern_Predicate_Roots_Members_On_Trait_Subject()
    {
        // A function whose return type is a trait resolves the trait's fields
        // (not just shapes/entities), so a predicate on a trait-typed subject
        // roots at the result variable instead of leaving `Total` undefined.
        var code = EmitManifest("""
            module Test.Trait

            trait Billable {
              Total: Decimal
            }

            shape Invoice : Billable {
              Total: Decimal
            }

            pure GetBill(): Billable
            {
              return Invoice { Total: 10.00 }

              verify "positive total" {
                () is {
                  Total > 0.00,
                }
              }
            }
            """);

        Assert.Contains("__value.Total", code);
    }

    // A predicate is an arbitrary expression tree, and `RootSubjectMembers`
    // must recurse through every node kind that can carry a subject-field
    // reference — a missed kind silently leaves the member bare and the
    // generated manifest references an undefined local. This sweep pins the
    // whole family in one place: each case embeds `Amount`/`Count`/`Flag`/
    // `Tags` inside a different expression node and asserts it roots at the
    // result variable. When a new expression node is added to the grammar,
    // add a row here so a forgotten `RootSubjectMembers` case fails loudly
    // rather than shipping uncompilable verify code.
    [Theory]
    [InlineData("binary", "", "Amount > 0.00", "__value.Amount")]
    [InlineData("unary", "", "!Flag", "__value.Flag")]
    [InlineData("member-intrinsic", "", "Tags.Length > 0", "__value.Tags")]
    [InlineData("index", "", "Tags[0] > 0.00", "__value.Tags")]
    [InlineData("call-arg", "", "Tags.contains(Amount)", "__value.Amount")]
    [InlineData("list-literal", "", "[Amount].Length > 0", "__value.Amount")]
    [InlineData("ternary", "", "(Flag ? Amount : 0.00) > 1.00", "__value.Amount")]
    [InlineData("rounded-division", "", "Amount / Count rounded HalfUp to 2 > 1.00", "__value.Count")]
    [InlineData("lambda-body", "", "Tags.filter(x => x > Amount).Length > 0", "__value.Amount")]
    [InlineData("function-call-arg", "pure Pos(d: Decimal): Boolean { return d > 0.00 }", "Pos(Amount)", "__value.Amount")]
    [InlineData("construct", "shape Box { Inner: Decimal }", "Box { Inner: Amount }.Inner > 0.00", "__value.Amount")]
    public void Pattern_Predicate_Roots_Members_Across_Expression_Node_Kinds(
        string label, string extraDecls, string predicate, string rootedMember)
    {
        var code = EmitManifest($$"""
            module Test.Sweep

            shape Subject {
              Amount: Decimal
              Count: Integer
              Flag: Boolean
              Tags: List<Decimal>
            }

            {{extraDecls}}

            pure Build(): Subject
            {
              return Subject { Amount: 10.00, Count: 2, Flag: true, Tags: [1.00] }

              verify "sweep {{label}}" {
                () is {
                  {{predicate}},
                }
              }
            }
            """);

        Assert.Contains(rootedMember, code);
    }

    [Fact]
    public void Emits_Verify_With_Construct_Event_Per_Field_Checks()
    {
        // Emits-verify with ConstructExpr events exercises EmitEmitsCheck's
        // per-field equality emitter, including ResolveVariantFieldType.
        var code = EmitManifest("""
            module Test.V

            shape Item {
              Sku: String
              Qty: Integer
            }

            union ItemEvent {
              Reserved(Sku: String, Qty: Integer)
            }

            contextual Reserve(item: Item): Item
            {
              emit ItemEvent.Reserved(item.Sku, item.Qty)
              return item

              verify "emits Reserved" {
                (Item { Sku: "A", Qty: 1 })
                  == Item { Sku: "A", Qty: 1 }
                  emits [
                    ItemEvent.Reserved {
                      Sku: "A",
                      Qty: 1,
                    }
                  ]
              }
            }
            """);

        Assert.Contains("__events", code);
        Assert.Contains("__evt0", code);
        Assert.Contains("Variants.Reserved", code);
        Assert.Contains("ctx.Pass()", code);
    }

    [Fact]
    public void Projection_Verify_With_Pattern_Folds_Events_And_Asserts_Fields()
    {
        // Exercises EmitFactSequenceRunBody (pattern branch) +
        // EmitFactEvent (ConstructExpr → factory call) +
        // ResolveVariantAcrossModules (local hit). Re-expressed from a
        // projection (#744, D5): the row folds through `Replay`, which seeds
        // from the block's `init`.
        var code = EmitManifest("""
            module Test.V

            shape Dashboard {
              Submissions: Integer

              transitions {
                init { Submissions: 0 }

                OrderEvent {
                  Submitted: _ => with { Submissions: Submissions + 1 }
                }

                verify "counts submissions" {
                  [
                    OrderEvent.Submitted { Id: 1 },
                    OrderEvent.Submitted { Id: 2 },
                  ] is { Submissions: 2 }
                }
              }
            }

            union OrderEvent {
              Submitted(Id: Integer)
            }
            """);

        Assert.Contains("DashboardTransitions.Replay(new", code);
        Assert.Contains("OrderEvent.Submitted(", code);
        Assert.Contains("__state", code);
        Assert.Contains("__mismatch", code);
        Assert.Contains("ctx.Pass()", code);
    }

    [Fact]
    public void Projection_Verify_With_Equality_Compares_Final_State_Directly()
    {
        // Exercises EmitFactSequenceRunBody's equality branch (vs the
        // pattern branch covered above). Re-expressed from a projection
        // (#744, D5).
        var code = EmitManifest("""
            module Test.V

            shape Counter {
              N: Integer

              transitions {
                init { N: 0 }

                Tick {
                  Inc: _ => with { N: N + 1 }
                }

                verify "increments" {
                  [Tick.Inc, Tick.Inc, Tick.Inc] == Counter { N: 3 }
                }
              }
            }

            union Tick {
              Inc
            }
            """);

        Assert.Contains("__expected", code);
        Assert.Contains("TrulicEquality.AreEqual", code);
        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
    }

    [Fact]
    public void OrderingRow_WithNoLiteralToCastTo_OrdersTheBoxedPair()
    {
        // The expected side is an expression, so the row has no primitive both
        // sides cast to and each one boxes. The comparison names `object?`,
        // and the seam reads the values behind the boxes.
        var code = EmitManifest("""
            module Test.V

            pure Pick(x: String): String
            {
              return x

              verify "a is above AB" {
                ("a") > "A" + "B"
              }
            }
            """);

        Assert.Contains(
            "global::Trulic.Runtime.Internal.TrulicOrdering.Compare<object?>"
            + "((object?)__actual, (object?)__expected) > 0",
            code,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Contextual_Verify_Without_Capability_Forwards_RunContext_Defaults()
    {
        // Regression: when a contextual function's verify row omits a
        // capability input, the emitter must forward ctx.Now/ctx.CauseId —
        // the parameters are required (ADR-0011), so every declared capability
        // must be supplied for the emitted call to compile, and the frozen ctx
        // values keep contextual verifies deterministic.
        var code = EmitManifest("""
            module Test.V

            shape Box {
              Id: Integer
            }

            contextual Process(box: Box): Integer
              using [Moment, CauseId]
            {
              return box.Id

              verify "no capabilities supplied" {
                (Box { Id: 1 }) == 1
              }
            }
            """);

        Assert.Equal(1, Count(code, "ctx.Now"));
        Assert.Equal(1, Count(code, "ctx.CauseId"));
        // Seed was withdrawn (ADR-0017): never forwarded.
        Assert.DoesNotContain("ctx.Seed", code);
    }

    [Fact]
    public void Contextual_Verify_With_Explicit_Moment_Does_Not_Double_Forward()
    {
        // When the verify row supplies a capability explicitly, the emitter
        // must NOT also forward ctx.Now for that same capability — would
        // produce a duplicate-named-argument C# error.
        var code = EmitManifest("""
            module Test.V

            shape Box {
              Id: Integer
            }

            contextual Process(box: Box): Integer
              using [Moment, CauseId]
            {
              return box.Id

              verify "moment supplied, causeId omitted" {
                (Box { Id: 1 }, Moment: "2026-01-20T12:00:00Z") == 1
              }
            }
            """);

        // moment supplied → uses the literal, NOT ctx.Now
        Assert.Contains("moment: ", code);
        Assert.Contains("2026-01-20", code);
        Assert.DoesNotContain("ctx.Now", code);
        // causeId omitted → forwarded from ctx
        Assert.Equal(1, Count(code, "ctx.CauseId"));
    }

    [Fact]
    public void ExplicitCollationInputs_AreDisposedWithinEachGeneratedRow()
    {
        var functionCode = EmitManifest("""
            module Test.FunctionCollation

            contextual Rank(value: String): String
              using [Collation]
            {
              return value

              verify "named" { ("a", Collation: "en") == "a" }
              verify "Swedish" { ("a", Collation: "sv-SE") == "a" }
            }
            """);
        var transitionCode = EmitManifest("""
            module Test.TransitionCollation

            union State {
              Draft
              Done
            }
            entity Doc {
              Id: Uuid
              Status: State
              example D {
                Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
                Status: State.Draft
              }
              transitions on Status {
                using [Collation]
                Finish() { Draft => Done }
                verify "named" { Finish(Doc.D, Collation: "en") is { Status: State.Done } }
                verify "Swedish" { Finish(Doc.D, Collation: "sv-SE") is { Status: State.Done } }
              }
            }
            """);

        Assert.Equal(2, Count(functionCode, "using global::Trulic.Runtime.Collation __collationInput0 = global::Trulic.Runtime.Collation.For("));
        Assert.Equal(2, Count(transitionCode, "using global::Trulic.Runtime.Collation __collationInput0 = global::Trulic.Runtime.Collation.For("));
        Assert.DoesNotContain("collation: global::Trulic.Runtime.Collation.For(", functionCode);
        Assert.DoesNotContain("collation: global::Trulic.Runtime.Collation.For(", transitionCode);
    }

    /// <summary>
    /// A <c>Collation</c> a nested <c>it(…)</c> passes is disposed when that
    /// application returns, each time it runs: in the expected value, in a
    /// lambda and in an <c>is { … }</c> predicate. One the application leaves
    /// out belongs to the row.
    /// </summary>
    [Fact]
    public void ExplicitCollationInputs_OfANestedApplication_AreDisposedWhenItReturns()
    {
        var code = EmitManifest("""
            module Test.NestedCollation

            contextual Rank(value: String): String
              using [Collation]
            {
              return value

              verify "expected" { ("a", Collation: "en") == it("a", Collation: "sv-SE") }
              verify "lambda" { ("a", Collation: "en") == ["a"].map(x => it(x, Collation: "de")).join("") }
              verify "predicate" { ("a", Collation: "en") is { it("a", Collation: "da") == "a" } }
              verify "left out" { ("a", Collation: "en") == it("b") }
            }
            """);

        foreach (var locale in new[] { "sv-SE", "de", "da" })
            Assert.Equal(1, Count(code,
                $"global::Trulic.Runtime.Internal.Verification.VerificationContext.Disposing(global::Trulic.Runtime.Collation.For(\"{locale}\"), "));
        Assert.DoesNotContain("collation: global::Trulic.Runtime.Collation.For(", code);
        Assert.DoesNotContain("ctx.Collation", code);

        // An application inside another's argument owns its own value, and
        // the outer one owns its own again once the inner one is written.
        var nested = EmitManifest("""
            module Test.NestedCollationInside

            contextual Rank(value: String): String
              using [Collation]
            {
              return value

              verify "inside" { ("a", Collation: "en") == it(it("a", Collation: "en"), Collation: "de") }
            }
            """);

        Assert.Equal(2, Count(nested, "global::Trulic.Runtime.Internal.Verification.VerificationContext.Disposing("));
        Assert.DoesNotContain("collation: global::Trulic.Runtime.Collation.For(", nested);
    }

    private static int Count(string text, string value) =>
        text.Split(new[] { value }, StringSplitOptions.None).Length - 1;

    [Fact]
    public void Match_Expression_Body_Includes_Branch_Records()
    {
        // #42 instrumentation regression: match-as-expression arms with
        // simple value bodies (`Draft => 0`) must compile. The arm-body
        // parser wraps these in ExprStatement under the hood; the emitter
        // has to unwrap before wrapping the arm in its branch record.
        var module = TrulicParser.Parse("""
            module Test.M

            union Status {
              Draft
              Submitted
            }

            pure Describe(s: Status): Integer
            {
              return match s {
                Draft => 0
                _ => -1
              }

              verify "draft" {
                (Status.Draft) == 0
              }
            }
            """);
        var emitted = CSharpEmitter.Emit(module).ToList();
        var code = string.Join("\n", emitted.Select(e => e.SourceText));

        Assert.Contains("VerificationContext.RecordBranchTaken(0, 0) ? 0 : default!)", code);
        Assert.DoesNotContain("/* unsupported expr", code);
    }

    [Fact]
    public void Cross_Module_Projection_Event_Resolves_Via_Imported_Module()
    {
        // Exercises ResolveVariantAcrossModules's imported-fallback branch.
        // Local module declares the read model (re-expressed from a
        // projection, #744 D5); imported module declares the event union.
        // The emitter must walk imports to find the variant's positional
        // factory.
        var eventsModule = TrulicParser.Parse("""
            module Bar

            union OrderEvent {
              Submitted(Id: Integer)
            }
            """);
        var readModelModule = TrulicParser.Parse("""
            module Foo

            import Bar

            shape Dashboard {
              Submissions: Integer

              transitions {
                init { Submissions: 0 }

                OrderEvent {
                  Submitted: _ => with { Submissions: Submissions + 1 }
                }

                verify "counts" {
                  [OrderEvent.Submitted { Id: 1 }] is { Submissions: 1 }
                }
              }
            }
            """);

        var outputs = ManifestEmitter.Emit(readModelModule, new[] { eventsModule }).ToList();
        var code = string.Join("\n", outputs.Select(o => o.SourceText));

        // The factory call uses the resolved variant's positional form.
        Assert.Contains("OrderEvent.Submitted(", code);
        Assert.Contains("DashboardTransitions.Replay(", code);
    }

    // The transitive Logic Hash map (#207) is O(declarations²) over the whole
    // module set. CodeGenPipeline.EmitProject computes it once and passes it to
    // every module's ManifestEmitter.Emit rather than letting each call rebuild
    // it (which made whole-project emission super-linear). These two tests pin
    // that the hoist is (a) actually wired through — an empty precomputed map
    // changes the emitted hashes — and (b) output-preserving — a matching
    // precomputed map yields byte-identical output to the internal computation.
    [Fact]
    public void Precomputed_Target_Hashes_Are_Used_When_Supplied()
    {
        var (_, _, all) = TwoModuleProject();

        var emptyMap = new Dictionary<string, ulong>();
        foreach (var module in all)
        {
            var withInternal = Texts(ManifestEmitter.Emit(module, all, "x.trulic"));
            var withEmptyPrecomputed = Texts(
                ManifestEmitter.Emit(module, all, "x.trulic", config: null, precomputedTargetHashes: emptyMap));

            // An empty map forces every entry's Logic Hash to its 0UL fallback,
            // so the supplied map must override the internal (non-zero)
            // computation — proving the parameter is honored, not ignored.
            Assert.NotEqual(withInternal, withEmptyPrecomputed);
        }
    }

    [Fact]
    public void Precomputed_Target_Hashes_Match_Internal_Computation()
    {
        var (_, _, all) = TwoModuleProject();
        var precomputed = Trulic.Compiler.Analysis.LogicHasher.ComputeTargetHashes(all);
        Assert.NotEmpty(precomputed);

        foreach (var module in all)
        {
            var withInternal = Texts(ManifestEmitter.Emit(module, all, "x.trulic"));
            var withPrecomputed = Texts(
                ManifestEmitter.Emit(module, all, "x.trulic", config: null, precomputedTargetHashes: precomputed));
            Assert.Equal(withInternal, withPrecomputed);
        }
    }

    private static List<string> Texts(IEnumerable<(string HintName, string SourceText)> outputs) =>
        outputs.Select(o => o.SourceText).ToList();

    // Two modules with a cross-module call, so the transitive Logic Hash folds
    // a callee from another module and is non-trivial / non-zero.
    private static (ParsedModule Lib, ParsedModule App, ParsedModule[] All) TwoModuleProject()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib

            pure Base(n: Integer): Integer
            {
              return n * 2

              verify "base" {
                (2) == 4
              }
            }
            """);
        var app = TrulicParser.Parse("""
            module Test.App

            import Test.Lib { Base }

            pure Derived(n: Integer): Integer
            {
              return Base(n) * 2

              verify "derived" {
                (3) == 12
              }
            }
            """);
        return (lib, app, [lib, app]);
    }
}
