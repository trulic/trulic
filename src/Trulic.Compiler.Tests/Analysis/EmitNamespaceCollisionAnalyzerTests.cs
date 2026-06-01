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
    // Collisions detected
    // -----------------------------------------------------------------------

    [Fact]
    public void SharedNamespace_SameShapeName_ReportsCollisionAtBothLocations()
    {
        // Module 'Acme.Refunds' and module 'Refunds' with file prefix 'Acme'
        // both resolve to emit namespace 'Acme.Refunds'.
        var direct = Parse("""
            module Acme.Refunds

            shape Payment {
              Id: String
            }
            """);
        var prefixed = Parse("""
            module Refunds
            namespace Acme

            shape Payment {
              Id: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([direct, prefixed]);
        var collisions = Collisions(result.Diagnostics);

        // One diagnostic per colliding declaration so both source locations
        // are pointed at — and every one is an error.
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
        // 'Acme.Refunds' emits RefundsFunctions; 'Refunds' under prefix 'Acme'
        // also emits RefundsFunctions into the same namespace.
        var direct = Parse("""
            module Acme.Refunds

            pure A(x: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return x;
            }
            """);
        var prefixed = Parse("""
            module Refunds
            namespace Acme

            pure B(x: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return x;
            }
            """);

        var result = SemanticAnalyzer.Analyze([direct, prefixed]);
        var collisions = Collisions(result.Diagnostics);

        // Both modules emit a RefundsFunctions class AND (because both carry
        // verify blocks) a __TrulicVerificationManifest — two colliding type
        // names, reported at both modules each.
        Assert.Equal(4, collisions.Count);
        Assert.Equal(2, collisions.Count(d =>
            d.Message.Contains("RefundsFunctions", StringComparison.Ordinal)));
        Assert.Equal(2, collisions.Count(d =>
            d.Message.Contains("__TrulicVerificationManifest", StringComparison.Ordinal)));
    }

    [Fact]
    public void ConfigPrefix_InducedCollision_Reported()
    {
        // The config prefix moves 'Refunds.Core' into 'Acme.Refunds.Core';
        // module 'Core' pins itself to 'Acme.Refunds' with a file-level
        // clause (file wins over config, no stacking) and so also lands in
        // 'Acme.Refunds.Core'. Their union names collide.
        var configMoved = Parse("""
            module Refunds.Core

            union Status {
              Open
              Closed
            }
            """);
        var filePinned = Parse("""
            module Core
            namespace Acme.Refunds

            union Status {
              Pending
            }
            """);

        var result = SemanticAnalyzer.Analyze([configMoved, filePinned], ConfigWithPrefix("Acme"));
        var collisions = Collisions(result.Diagnostics);

        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d => Assert.Contains("Status", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void MultipleCollidingTypes_AllReported()
    {
        var a = Parse("""
            module Acme.Core

            shape Item {
              Id: String
            }

            error CoreError {
              Bad(Reason: String)
            }
            """);
        var b = Parse("""
            module Core
            namespace Acme

            shape Item {
              Name: String
            }

            error CoreError {
              Worse(Reason: String)
            }
            """);

        var result = SemanticAnalyzer.Analyze([a, b]);
        var collisions = Collisions(result.Diagnostics);

        // Two colliding type names × two locations each.
        Assert.Equal(4, collisions.Count);
        Assert.Equal(2, collisions.Count(d => d.Message.Contains("Item", StringComparison.Ordinal)));
        Assert.Equal(2, collisions.Count(d => d.Message.Contains("CoreError", StringComparison.Ordinal)));
    }

    [Fact]
    public void EveryDeclarationKind_MapsToItsEmittedTypeName_InCollisionReport()
    {
        // Full-mapping check: every AST declaration kind that produces a
        // top-level C# type is detected under its *emitted* name — traits as
        // I{Name}, projections as {Name}Projection, tags as {Name}Attribute,
        // transitions blocks as {Name}Transitions.
        const string body = """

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
              Created(At: DateTime)
            }

            shape Order {
              Id: String
              Status: OrderStatus

              transitions on Status {
                Confirm() {
                  Draft => Confirmed
                }
              }
            }

            entity Customer {
              Id: Uuid
              Status: OrderStatus

              transitions on Status {
                Confirm() {
                  Draft => Confirmed
                }
              }
            }

            shape Dashboard {
              Orders: Integer
            }

            projection Dashboard handles OrderEvent {
              init {
                Orders: 0,
              }

              when Created(evt) {
                return state;
              }
            }
            """;

        var direct = Parse("module Acme.Domain\n" + body);
        var prefixed = Parse("module Domain\nnamespace Acme\n" + body);

        var result = SemanticAnalyzer.Analyze([direct, prefixed]);
        var collisions = Collisions(result.Diagnostics);

        // Each emitted type name collides exactly once per declaring module.
        var expectedEmittedNames = new[]
        {
            "Money",                // type alias
            "IBillable",            // trait → interface
            "PIIAttribute",         // tag → attribute class
            "OrderStatus",          // union
            "OrderEvent",           // union
            "Order",                // shape
            "OrderTransitions",     // shape transitions class
            "Customer",             // entity
            "CustomerTransitions",  // entity transitions class
            "Dashboard",            // shape
            "DashboardProjection",  // projection class
        };

        foreach (var name in expectedEmittedNames)
        {
            Assert.Equal(2, collisions.Count(d =>
                d.Message.Contains($"'{name}'", StringComparison.Ordinal)));
        }

        // And nothing else: the mapping is exact, not merely inclusive.
        Assert.Equal(expectedEmittedNames.Length * 2, collisions.Count);
    }

    [Fact]
    public void SharedNamespace_BothModulesEmitManifests_ReportsManifestCollision()
    {
        // Co-located modules with disjoint declared type names can still
        // collide on the synthesized __TrulicVerificationManifest class:
        // ManifestEmitter emits one per module with verify blocks, into
        // {emitNamespace}.Verification. One module verifies a transition,
        // the other a function — no declared name overlaps, but both emit a
        // manifest into the same namespace.
        var transitionVerifier = Parse("""
            module Acme.Refunds

            union TicketStatus {
              Open
              Closed
            }

            shape Ticket {
              Id: String
              Status: TicketStatus

              transitions on Status {
                Close() {
                  Open => Closed
                }

                verify "lifecycle" {
                  Close(Ticket.Open) is { Status: TicketStatus.Closed }
                }
              }
            }
            """);
        var functionVerifier = Parse("""
            module Refunds
            namespace Acme

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        var result = SemanticAnalyzer.Analyze([transitionVerifier, functionVerifier]);
        var collisions = Collisions(result.Diagnostics);

        // The manifest collision is reported at both modules; nothing else
        // collides (declared names are disjoint, only one module has functions).
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d => Assert.Contains(
            "__TrulicVerificationManifest", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void TransitionsClassCollision_PointsAtTransitionsBlock_NotDeclarationHeader()
    {
        // The {Name}Transitions collision is attributed to the transitions
        // block that emits the class — not to the parent shape/entity header,
        // which already carries its own collision diagnostic for the
        // shape/entity name itself.
        const string body = """

            union OrderStatus {
              Draft
              Confirmed
            }

            shape Order {
              Id: String
              Status: OrderStatus

              transitions on Status {
                Confirm() {
                  Draft => Confirmed
                }
              }
            }

            entity Customer {
              Id: Uuid
              Status: OrderStatus

              transitions on Status {
                Confirm() {
                  Draft => Confirmed
                }
              }
            }
            """;

        var direct = Parse("module Acme.Domain\n" + body);
        var prefixed = Parse("module Domain\nnamespace Acme\n" + body);

        var result = SemanticAnalyzer.Analyze([direct, prefixed]);
        var collisions = Collisions(result.Diagnostics);

        // Per declaration kind: the header collision and the transitions
        // collision land on different lines, with the transitions block
        // strictly below its parent header in both modules.
        AssertTransitionsBelowHeader("'Order'", "'OrderTransitions'");
        AssertTransitionsBelowHeader("'Customer'", "'CustomerTransitions'");

        void AssertTransitionsBelowHeader(string headerName, string transitionsName)
        {
            var headerLines = collisions
                .Where(d => d.Message.Contains(headerName, StringComparison.Ordinal))
                .Select(d => d.Location.Line)
                .OrderBy(l => l)
                .ToList();
            var transitionsLines = collisions
                .Where(d => d.Message.Contains(transitionsName, StringComparison.Ordinal))
                .Select(d => d.Location.Line)
                .OrderBy(l => l)
                .ToList();

            Assert.Equal(2, headerLines.Count);
            Assert.Equal(2, transitionsLines.Count);
            Assert.True(transitionsLines[0] > headerLines[0],
                $"{transitionsName} collision must point inside the declaration, below the {headerName} header");
            Assert.True(transitionsLines[1] > headerLines[1],
                $"{transitionsName} collision must point inside the declaration, below the {headerName} header");
        }
    }

    [Fact]
    public void SharedNamespace_FacadeCollidesWithDeclaredType_Reported()
    {
        // 'Acme.Refunds' has a function with a typed-alias parameter, so it
        // emits a RefundsFunctionsFacade class. The co-located module has no
        // functions at all (so no RefundsFunctions collision fires) but
        // declares a shape with the facade's name — without facade tracking
        // this falls through to CS0101 in generated code.
        var facadeEmitting = Parse("""
            module Acme.Refunds

            type Money: Decimal

            pure Charge(amount: Money): Decimal {
              return amount.Value;
            }
            """);
        var collidingShape = Parse("""
            module Refunds
            namespace Acme

            shape RefundsFunctionsFacade {
              Id: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([facadeEmitting, collidingShape]);
        var collisions = Collisions(result.Diagnostics);

        // The facade collision is reported at both modules; nothing else
        // collides (only one module has functions, declared names are disjoint).
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, d => Assert.Contains(
            "RefundsFunctionsFacade", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void SharedNamespace_NoTypedAliasParams_NoFacadeCollision()
    {
        // A module whose functions take only built-in types emits no facade,
        // so a co-located shape named like the facade is not a collision.
        var noFacade = Parse("""
            module Acme.Refunds

            pure Double(n: Integer): Integer {
              return n * 2;
            }
            """);
        var shapeWithFacadeName = Parse("""
            module Refunds
            namespace Acme

            shape RefundsFunctionsFacade {
              Id: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([noFacade, shapeWithFacadeName]);

        Assert.Empty(Collisions(result.Diagnostics));
    }

    [Fact]
    public void SharedNamespace_OnlyOneModuleEmitsManifest_NoManifestCollision()
    {
        // A module with no verify blocks emits no manifest, so co-locating it
        // with a verifying module cannot produce a manifest collision.
        var verifying = Parse("""
            module Acme.Refunds

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);
        var passive = Parse("""
            module Refunds
            namespace Acme

            shape Receipt {
              Id: String
            }
            """);

        var result = SemanticAnalyzer.Analyze([verifying, passive]);

        Assert.Empty(Collisions(result.Diagnostics));
    }

    // -----------------------------------------------------------------------
    // No false positives
    // -----------------------------------------------------------------------

    [Fact]
    public void SharedNamespace_DisjointTypeNames_NoCollision()
    {
        // Co-locating two modules in one namespace is legitimate as long as
        // their emitted type names don't overlap.
        var a = Parse("""
            module Acme.Billing

            shape Invoice {
              Id: String
            }
            """);
        var b = Parse("""
            module Payments
            namespace Acme.Billing

            shape Receipt {
              Id: String
            }
            """);

        // Note: 'Acme.Billing' + 'Payments' resolve to different namespaces
        // ('Acme.Billing' vs 'Acme.Billing.Payments') — so also assert the
        // same-namespace-different-types case explicitly below.
        var result = SemanticAnalyzer.Analyze([a, b]);
        Assert.Empty(Collisions(result.Diagnostics));

        var c = Parse("""
            module Acme.Refunds

            shape Refund {
              Id: String
            }
            """);
        var d = Parse("""
            module Refunds
            namespace Acme

            shape Chargeback {
              Id: String
            }
            """);

        var result2 = SemanticAnalyzer.Analyze([c, d]);
        Assert.Empty(Collisions(result2.Diagnostics));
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
}
