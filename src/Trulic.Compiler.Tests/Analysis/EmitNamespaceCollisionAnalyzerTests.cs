using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for the cross-module type-name collision check (#306, TRULIC2045):
/// two modules may share a resolved emit namespace (legitimate co-location),
/// but identically-named emitted types within that namespace are an error —
/// otherwise the failure surfaces as CS0101 in generated code with no
/// back-reference to the responsible <c>.trulic</c> sources.
/// <para>
/// Since ADR-0014 removed the file-level <c>namespace</c> clause, the emit
/// namespace comes only from the project-wide <c>namespace_prefix</c>, which is
/// applied uniformly — so two distinct <em>non-extern</em> modules can no
/// longer resolve to the same namespace. Co-location now arises when an extern
/// module (which ignores the prefix, ADR-0005) resolves to the same namespace a
/// non-extern module reaches via the prefix. These tests induce collisions that
/// way. The full declaration-kind → emitted-name mapping is asserted directly
/// against <see cref="EmitNamespaceCollisionAnalyzer.CollectEmittedTypeNames"/>.
/// </para>
/// </summary>
public class EmitNamespaceCollisionAnalyzerTests
{
    private static ModuleDecl Parse(string source) => TrulicParser.Parse(source);

    private static TrulicProjectConfig ConfigWithPrefix(string prefix) => new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>(),
        NamespacePrefix: prefix);

    private static List<Diagnostic> Collisions(
        IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == DiagnosticCodes.CrossModuleTypeCollision).ToList();

    // -----------------------------------------------------------------------
    // Collisions detected. Pattern: an extern module `Acme.X` (ignores the
    // prefix) and a non-extern module `X` under prefix `Acme` both resolve to
    // emit namespace `Acme.X`.
    // -----------------------------------------------------------------------

    [Fact]
    public void SharedNamespace_SameTypeName_ReportsCollisionAtBothLocations()
    {
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            error RefundError {
              Rejected(Reason: String)
            }

            union Payment {
              Cash
            }
            """);
        var prefixed = Parse("""
            module Refunds

            shape Payment {
              Id: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([externMod, prefixed], ConfigWithPrefix("Acme"));
        var collisions = Collisions(result.Diagnostics);

        // One diagnostic per colliding declaration so both source locations
        // are pointed at — and every one is an error. (Only Payment collides;
        // RefundError is unique to the extern module.)
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.All(collisions, d =>
        {
            // Message names the offending type, the shared namespace, and both modules.
            Assert.Contains("Payment", d.Message, StringComparison.Ordinal);
            Assert.Contains("Acme.Refunds", d.Message, StringComparison.Ordinal);
            Assert.Contains("'Refunds'", d.Message, StringComparison.Ordinal);
        });

        // Locations point at the colliding declarations (one per module).
        var locations = collisions.Select(d => (d.Location.Line, d.Location.Column)).ToList();
        Assert.Equal(2, locations.Distinct().Count());
        Assert.All(collisions, d => Assert.True(d.Location.Line > 0,
            "collision diagnostics must carry a real source location"));
    }

    [Fact]
    public void SharedNamespace_FunctionsClassCollision_Reported()
    {
        // Both modules emit a RefundsFunctions class into namespace Acme.Refunds.
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            public extern Verify(data: Bytes): Bytes
            """);
        var prefixed = Parse("""
            module Refunds

            pure B(x: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return x;
            }
            """);

        var result = SemanticAnalyzer.Analyze([externMod, prefixed], ConfigWithPrefix("Acme"));
        var collisions = Collisions(result.Diagnostics);

        // Only the RefundsFunctions class collides: the extern module emits no
        // verification manifest, so the manifest name is unique to the prefixed
        // module.
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d =>
            Assert.Contains("RefundsFunctions", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void ConfigPrefix_InducedCollision_Reported()
    {
        // The prefix moves 'Refunds.Core' into 'Acme.Refunds.Core'; the extern
        // module 'Acme.Refunds.Core' ignores the prefix and lands there too.
        var prefixed = Parse("""
            module Refunds.Core

            union Status {
              Open
              Closed
            }
            """);
        var externMod = Parse("""
            extern module Acme.Refunds.Core impl "core.impl.cs"

            union Status {
              Pending
            }
            """);

        var result = SemanticAnalyzer.Analyze([prefixed, externMod], ConfigWithPrefix("Acme"));
        var collisions = Collisions(result.Diagnostics);

        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d => Assert.Contains("Status", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void MultipleCollidingTypes_AllReported()
    {
        var externMod = Parse("""
            extern module Acme.Core impl "core.impl.cs"

            union Item {
              Widget
            }

            error CoreError {
              Bad(Reason: String)
            }
            """);
        var prefixed = Parse("""
            module Core

            shape Item {
              Name: String
            }

            error CoreError {
              Worse(Reason: String)
            }
            """);

        var result = SemanticAnalyzer.Analyze([externMod, prefixed], ConfigWithPrefix("Acme"));
        var collisions = Collisions(result.Diagnostics);

        // Two colliding type names × two locations each.
        Assert.Equal(4, collisions.Count);
        Assert.Equal(2, collisions.Count(d => d.Message.Contains("Item", StringComparison.Ordinal)));
        Assert.Equal(2, collisions.Count(d => d.Message.Contains("CoreError", StringComparison.Ordinal)));
    }

    [Fact]
    public void SharedNamespace_FacadeCollidesWithDeclaredType_Reported()
    {
        // The prefixed module has a function with a typed-alias parameter, so it
        // emits a RefundsFunctionsFacade class. The co-located extern module
        // declares a union with the facade's name — without facade tracking this
        // falls through to CS0101 in generated code.
        var prefixed = Parse("""
            module Refunds

            type Money: Decimal

            pure Charge(amount: Money): Decimal {
              return amount.Value;
            }
            """);
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            union RefundsFunctionsFacade {
              Marker
            }
            """);

        var result = SemanticAnalyzer.Analyze([prefixed, externMod], ConfigWithPrefix("Acme"));
        var collisions = Collisions(result.Diagnostics);

        // Only the facade collides: the extern module has no functions, so the
        // RefundsFunctions class is unique to the prefixed module.
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d => Assert.Contains(
            "RefundsFunctionsFacade", d.Message, StringComparison.Ordinal));
    }

    // -----------------------------------------------------------------------
    // Full declaration-kind → emitted-name mapping, asserted directly.
    // -----------------------------------------------------------------------

    [Fact]
    public void EveryDeclarationKind_MapsToItsEmittedTypeName()
    {
        // Full-mapping check: every AST declaration kind that produces a
        // top-level C# type is collected under its *emitted* name — traits as
        // I{Name}, tags as {Name}Attribute, transitions blocks (a read
        // model's among them, #744) as {Name}Transitions, functions as {Leaf}Functions,
        // and a verifying module's manifest under its Verification sub-namespace.
        var module = Parse("""
            module Acme.Domain

            type Money: Decimal

            trait Billable {
              Total: Money
            }

            tag PII propagates

            union OrderStatus {
              Draft
              Confirmed
            }

            union OrderEvent {
              Created(At: Instant)
            }

            shape Order {
              Id: String
              Status: OrderStatus

              transitions on Status {
                Confirm {
                  Draft => Confirmed
                }
              }
            }

            entity Customer {
              Id: Uuid
              Status: OrderStatus

              transitions on Status {
                Confirm {
                  Draft => Confirmed
                }
              }
            }

            shape Dashboard {
              Orders: Integer

              transitions {
                init { Orders: 0 }

                OrderEvent {
                  Created: _ => unchanged
                }
              }
            }

            pure Fee(amount: Money): Decimal
              verify "nonneg" {
                (1) == 1
              }
            {
              return amount.Value;
            }
            """);

        var emitted = new List<EmitNamespaceCollisionAnalyzer.EmittedType>();
        EmitNamespaceCollisionAnalyzer.CollectEmittedTypeNames(module, emitted);
        var names = emitted.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        var expected = new[]
        {
            "Money",                                       // type alias
            "IBillable",                                   // trait → interface
            "PIIAttribute",                                // tag → attribute class
            "OrderStatus",                                 // union
            "OrderEvent",                                  // union
            "Order",                                       // shape
            "OrderTransitions",                            // shape transitions class
            "Customer",                                    // entity
            "CustomerTransitions",                         // entity transitions class
            "Dashboard",                                   // shape
            "DashboardTransitions",                        // read model's transitions class
            "DomainFunctions",                             // functions class (leaf = Domain)
            "DomainFunctionsFacade",                       // facade (Fee has a typed-alias param)
            "Verification.__TrulicVerificationManifest",   // manifest (module verifies)
        }.OrderBy(n => n, StringComparer.Ordinal).ToList();

        // Exact mapping, not merely inclusive.
        Assert.Equal(expected, names);
    }

    [Fact]
    public void TransitionsClass_IsAttributedToTransitionsBlock_BelowHeader()
    {
        // The {Name}Transitions collision is attributed to the transitions
        // block that emits the class — not to the parent shape/entity header.
        var module = Parse("""
            module Acme.Domain

            union OrderStatus {
              Draft
              Confirmed
            }

            shape Order {
              Id: String
              Status: OrderStatus

              transitions on Status {
                Confirm {
                  Draft => Confirmed
                }
              }
            }

            entity Customer {
              Id: Uuid
              Status: OrderStatus

              transitions on Status {
                Confirm {
                  Draft => Confirmed
                }
              }
            }
            """);

        var emitted = new List<EmitNamespaceCollisionAnalyzer.EmittedType>();
        EmitNamespaceCollisionAnalyzer.CollectEmittedTypeNames(module, emitted);

        int LineOf(string name) => emitted.Single(e => e.Name == name).Location.Line;

        Assert.True(LineOf("OrderTransitions") > LineOf("Order"),
            "the OrderTransitions entry must point inside the shape, below its header");
        Assert.True(LineOf("CustomerTransitions") > LineOf("Customer"),
            "the CustomerTransitions entry must point inside the entity, below its header");
    }

    // -----------------------------------------------------------------------
    // No false positives
    // -----------------------------------------------------------------------

    [Fact]
    public void SharedNamespace_NoTypedAliasParams_NoFacadeCollision()
    {
        // A module whose functions take only built-in types emits no facade,
        // so a co-located union named like the facade is not a collision.
        var prefixed = Parse("""
            module Refunds

            pure Double(n: Integer): Integer {
              return n * 2;
            }
            """);
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            union RefundsFunctionsFacade {
              Marker
            }
            """);

        var result = SemanticAnalyzer.Analyze([prefixed, externMod], ConfigWithPrefix("Acme"));

        Assert.Empty(Collisions(result.Diagnostics));
    }

    [Fact]
    public void SharedNamespace_OnlyOneModuleEmitsManifest_NoManifestCollision()
    {
        // A module with no verify blocks emits no manifest, so co-locating it
        // with a verifying module cannot produce a manifest collision.
        var prefixed = Parse("""
            module Refunds

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            union Receipt {
              Marker
            }
            """);

        var result = SemanticAnalyzer.Analyze([prefixed, externMod], ConfigWithPrefix("Acme"));

        Assert.Empty(Collisions(result.Diagnostics));
    }

    // A module per manifest gate: a verify row, a function's claim, a
    // transitions block's claim, and neither.
    private static readonly (string Label, string Source)[] ManifestGateModules =
    [
        ("row", """
            module Gate.Row

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """),
        ("function claim", """
            module Gate.FunctionClaim

            pure Double(n: Integer): Integer
              verify "even" forall (n: Integer) {
                (n) == n * 2
              }
            {
              return n * 2;
            }
            """),
        ("transitions claim", """
            module Gate.TransitionsClaim

            union Status {
              Open
              Closed
            }

            shape Ticket {
              Status: Status

              transitions on Status {
                Close {
                  Open => Closed
                }

                verify "closing ends open" forall (state: Status) {
                  Close(state) == Closed
                }
              }
            }
            """),
        // No verify block at all: an example the constant judge cannot decide
        // is read in the build's row run (#751, plan H), so the module still
        // emits a manifest (#1276 pass 8, N18).
        ("judged example", """
            module Gate.JudgedExample

            shape Account {
              Balance: Integer
              Limit: Integer

              check Balance <= Limit rejects OverLimit

              example Over {
                Balance: Account.Base.Limit + 1
                Limit: 10
              }

              example Base {
                Balance: 0
                Limit: 10
              }
            }
            """),
        ("decided example", """
            module Gate.DecidedExample

            shape Account {
              Balance: Integer
              Limit: Integer

              check Balance <= Limit rejects OverLimit

              example Base {
                Balance: 0
                Limit: 10
              }
            }
            """),
        ("neither", """
            module Gate.Neither

            pure Double(n: Integer): Integer {
              return n * 2;
            }
            """),
    ];

    [Fact]
    public void ManifestPredicate_AgreesWithTheManifestEmitter_ForEveryGate()
    {
        // Codex 4430721018 sweep: the predicate keyed on verify rows, but
        // ManifestEmitter emits a manifest for a module whose only verify
        // blocks are claims too (ADR-0024). Each module is asked both
        // questions: does the analyzer track the manifest class, and does the
        // emitter write it.
        var answers = ManifestGateModules.Select(m =>
        {
            var module = Parse(m.Source);
            var emitted = new List<EmitNamespaceCollisionAnalyzer.EmittedType>();
            EmitNamespaceCollisionAnalyzer.CollectEmittedTypeNames(module, emitted);
            var tracked = emitted.Any(e => e.Name == "Verification.__TrulicVerificationManifest");
            var written = Trulic.Compiler.CodeGen.CodeGenPipeline.EmitProject([module], [m.Label + ".trulic"], config: null)
                .Any(s => s.SourceText.Contains("static class __TrulicVerificationManifest", StringComparison.Ordinal));
            return $"{m.Label}: tracked={tracked} written={written}";
        });

        Assert.Equal(
            [
                "row: tracked=True written=True",
                "function claim: tracked=True written=True",
                "transitions claim: tracked=True written=True",
                "judged example: tracked=True written=True",
                "decided example: tracked=False written=False",
                "neither: tracked=False written=False",
            ],
            answers);
    }

    [Fact]
    public void SharedNamespace_BothModulesEmitManifest_OneByClaimsOnly_ManifestCollisionReported()
    {
        // The prefixed module verifies only by a claim, so it still emits the
        // manifest class into Acme.Refunds.Verification, where the extern
        // module's test vectors put theirs. Before the fix the claim-only
        // manifest was not tracked and the clash surfaced as CS0101. Both
        // modules also emit RefundsFunctions, which was reported already.
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            public extern Digest(data: Integer): Integer
              verify "known answer" {
                (1) == 1
              }
            """);
        var prefixed = Parse("""
            module Refunds

            pure Double(n: Integer): Integer
              verify "even" forall (n: Integer) {
                (n) == n * 2
              }
            {
              return n * 2;
            }
            """);

        var result = SemanticAnalyzer.Analyze([externMod, prefixed], ConfigWithPrefix("Acme"));
        const string Tail = " is emitted into namespace 'Acme.Refunds' by multiple modules: 'Acme.Refunds', 'Refunds'. "
            + "Rename the colliding declarations or give one module a distinct emit namespace.";
        Assert.Equal(
            [
                "1:1 Error Type 'RefundsFunctions'" + Tail,
                "1:1 Error Type 'RefundsFunctions'" + Tail,
                "1:1 Error Type 'Verification.__TrulicVerificationManifest'" + Tail,
                "1:1 Error Type 'Verification.__TrulicVerificationManifest'" + Tail,
            ],
            Collisions(result.Diagnostics).Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Message}"));
    }

    [Fact]
    public void SharedNamespace_DisjointTypeNames_NoCollision()
    {
        // Co-locating two modules in one namespace is legitimate as long as
        // their emitted type names don't overlap.
        var prefixed = Parse("""
            module Refunds

            shape Chargeback {
              Id: String
            }
            """);
        var externMod = Parse("""
            extern module Acme.Refunds impl "refunds.impl.cs"

            union Refund {
              Marker
            }
            """);

        var result = SemanticAnalyzer.Analyze([prefixed, externMod], ConfigWithPrefix("Acme"));
        Assert.Empty(Collisions(result.Diagnostics));
    }

    [Fact]
    public void SameTypeNames_DifferentNamespaces_NoCollision()
    {
        var a = Parse("""
            module Orders.Domain

            shape Status {
              Code: String
            }
            """);
        var b = Parse("""
            module Items.Domain

            shape Status {
              Code: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([a, b]);
        Assert.Empty(Collisions(result.Diagnostics));
    }

    [Fact]
    public void SingleModule_NeverCollidesWithItself()
    {
        var module = Parse("""
            module Acme.Solo

            shape Thing {
              Id: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(Collisions(result.Diagnostics));
    }

    // -----------------------------------------------------------------------
    // Within one module: two emitted types of one name and arity are CS0101
    // or CS0260 in C#, refused as TRULIC2003 at each declaration involved.
    // -----------------------------------------------------------------------

    [Fact]
    public void AGenericDeclarationWithExamples_AlsoEmitsItsBareCompanion()
    {
        var module = Parse("""
            module Acme.Domain

            shape Box<T> {
              Payload: T

              example One: Box<Integer> {
                Payload: 1
              }
            }

            entity Page<T> {
              Id: String
              Item: T

              example First: Page<String> {
                Id: "p"
                Item: "x"
              }
            }

            shape Wrap<T> {
              Payload: T
            }
            """);

        var emitted = new List<EmitNamespaceCollisionAnalyzer.EmittedType>();
        EmitNamespaceCollisionAnalyzer.CollectEmittedTypeNames(module, emitted);

        Assert.Equal(
            ["Box/0", "Box/1", "Page/0", "Page/1", "Wrap/1"],
            emitted.Select(e => $"{e.Name}/{e.Arity}").OrderBy(n => n, StringComparer.Ordinal));
    }

    private static List<Diagnostic> WithinModuleClashes(string source) =>
        SemanticAnalyzer.Analyze([Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DuplicateDeclaration)
            .ToList();

    [Fact]
    public void AGenericExampleCompanion_NamedForTheFunctionsClass_IsRefusedAtBoth()
    {
        var clashes = WithinModuleClashes("""
            module R.Box

            shape BoxFunctions<T> {
              Payload: T

              example One: BoxFunctions<Integer> {
                Payload: 1
              }
            }

            pure Twice(x: Integer): Integer {
              return x * 2;
            }
            """);

        Assert.Equal([(6, 3), (1, 1)], clashes.Select(d => (d.Location.Line, d.Location.Column)));
        Assert.All(clashes, d => Assert.Equal(
            "Type 'BoxFunctions' is emitted twice into namespace 'R.Box' by module 'R.Box': by the examples "
            + "of the generic shape 'BoxFunctions' and by the module's functions class. Rename one of them.",
            d.Message));
    }

    [Theory]
    [InlineData("shape BoxFunctions {\n  Payload: Integer\n}\npure Twice(x: Integer): Integer {\n  return x * 2;\n}",
        "BoxFunctions", "the shape 'BoxFunctions' and by the module's functions class")]
    [InlineData("entity Page<T> {\n  Id: String\n  Item: T\n\n  example First: Page<String> {\n    Id: \"p\"\n    Item: \"x\"\n  }\n}\nerror Page {\n  Gone\n}",
        null, null)]
    [InlineData("trait Billable {\n  Total: Integer\n}\nshape IBillable {\n  Total: Integer\n}",
        "IBillable", "the trait 'Billable' and by the shape 'IBillable'")]
    [InlineData("enum Color {\n  Red\n}\nshape ColorBoundary {\n  Hue: Integer\n}",
        "ColorBoundary", "the boundary class of the enum 'Color' and by the shape 'ColorBoundary'")]
    public void AnEmittedNameClashWithinOneModule_IsRefusedOnce(string declarations, string? name, string? origins)
    {
        var clashes = WithinModuleClashes("module R.Box\n" + declarations);
        if (name is null)
        {
            // Two declarations of one name: the symbol table's TRULIC2003
            // alone, not a second report from the emitted-name check.
            Assert.DoesNotContain(clashes, d => d.Message.Contains("is emitted twice", StringComparison.Ordinal));
            return;
        }
        Assert.Equal(2, clashes.Count);
        Assert.All(clashes, d => Assert.Equal(
            $"Type '{name}' is emitted twice into namespace 'R.Box' by module 'R.Box': by {origins}. "
            + "Rename one of them.",
            d.Message));
    }

    [Fact]
    public void AGenericShapeNamedForTheFunctionsClass_WithoutExamples_IsNotAClash()
    {
        // `BoxFunctions<T>` and the non-generic `BoxFunctions` are two C# types.
        Assert.Empty(WithinModuleClashes("""
            module R.Box

            shape BoxFunctions<T> {
              Payload: T
            }

            pure Twice(x: Integer): Integer {
              return x * 2;
            }
            """));
    }

    /// <summary>A module that emits into <c>Trulic.Runtime</c> or below, or a type <c>Runtime</c> in <c>Trulic</c>,
    /// takes a name that generated code reads the runtime's helpers through, so its C# does not compile.</summary>
    [Theory]
    [InlineData("module Trulic.Runtime\n\nshape Internal {\n  X: Integer\n}\n", null,
        "1:1 Module 'Trulic.Runtime' emits into namespace 'Trulic.Runtime', which the Trulic runtime reserves for the helpers that generated code calls. Rename the module.")]
    [InlineData("module Trulic.Runtime.Internal\n\nshape TrulicString {\n  X: Integer\n}\n", null,
        "1:1 Module 'Trulic.Runtime.Internal' emits into namespace 'Trulic.Runtime.Internal', which the Trulic runtime reserves for the helpers that generated code calls. Rename the module.")]
    [InlineData("module Internal\n\nshape Thing {\n  X: Integer\n}\n", "Trulic.Runtime",
        "1:1 Module 'Internal' emits into namespace 'Trulic.Runtime.Internal', which the Trulic runtime reserves for the helpers that generated code calls. Rename the module or change 'namespace_prefix'.")]
    [InlineData("module Trulic\n\nshape Runtime {\n  X: Integer\n}\n", null,
        "3:1 Type 'Runtime' in namespace 'Trulic' hides the namespace 'Trulic.Runtime', which the Trulic runtime reserves for the helpers that generated code calls. Rename the type.")]
    public void AModuleInTheRuntimeNamespace_IsRefused(string source, string? prefix, string expected)
    {
        var result = SemanticAnalyzer.Analyze([Parse(source)], prefix is null ? null : ConfigWithPrefix(prefix));

        var reserved = result.Diagnostics.Where(d => d.Code == DiagnosticCodes.ReservedEmitNamespace).ToList();
        Assert.Equal(
            [expected],
            reserved.Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Message}"));
        Assert.All(reserved, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Theory]
    [InlineData("module Trulic.RuntimeExtras\n\nshape Internal {\n  X: Integer\n}\n")]
    [InlineData("module Acme.Trulic.Runtime\n\nshape Internal {\n  X: Integer\n}\n")]
    [InlineData("module Trulic\n\nshape Runtimes {\n  X: Integer\n}\n")]
    public void AModuleOutsideTheRuntimeNamespace_IsNotRefused(string source)
    {
        var result = SemanticAnalyzer.Analyze([Parse(source)]);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.ReservedEmitNamespace);
    }
}
