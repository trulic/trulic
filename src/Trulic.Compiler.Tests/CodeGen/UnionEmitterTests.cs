using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Naming;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class UnionEmitterTests
{
    private static string EmitUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var session = CodeGenSession.ForModule(module);
        var decl = session.Core!.Source.DeclarationsOf<BoundUnionDecl>().Single();
        return UnionEmitter.EmitUnion(
            decl, isDomainEvent: false, parserRegistry: null, docCrefs: null, isTrait: null, statusColumn: false,
            nestedMembers: null, session);
    }

    private static string EmitError(string source)
    {
        var module = TrulicParser.Parse(source);
        var session = CodeGenSession.ForModule(module);
        var decl = session.Core!.Source.DeclarationsOf<BoundErrorDecl>().Single();
        return UnionEmitter.EmitError(decl, decl.Variants, docCrefs: null, parserRegistry: null, session);
    }

    [Fact]
    public void UnitVariants_GenerateSealedRecordsAndStaticInstances()
    {
        var code = EmitUnion("""
            module Test.U
            union OrderStatus {
              Draft
              Confirmed
              Paid
            }
            """);

        Assert.Contains("abstract record OrderStatus", code);
        // Backing records live in a nested `Variants` holder so the declared
        // name stays free for the public factory member (#402).
        Assert.Contains("public static class Variants", code);
        Assert.Contains("sealed record Draft() : OrderStatus", code);
        Assert.Contains("sealed record Confirmed() : OrderStatus", code);
        Assert.Contains("sealed record Paid() : OrderStatus", code);
        Assert.Contains("public static readonly OrderStatus Draft = new Variants.Draft()", code);
        Assert.Contains("public static readonly OrderStatus Confirmed = new Variants.Confirmed()", code);
        // The leaked, underscore-decorated name is gone from the surface.
        Assert.DoesNotContain("Draft_", code);
    }

    [Fact]
    public void DataVariant_GeneratesRecordWithFieldsAndFactory()
    {
        var code = EmitUnion("""
            module Test.U
            union OrderStatus {
              Draft
              Cancelled(Reason: String)
            }
            """);

        Assert.Contains("sealed record Cancelled(string Reason) : OrderStatus", code);
        Assert.Contains("public static OrderStatus Cancelled(string reason) => new Variants.Cancelled(reason)", code);
        Assert.DoesNotContain("public static readonly OrderStatus Cancelled", code);
    }

    [Fact]
    public void MixedUnitAndDataVariants_BothPatternsPresent()
    {
        var code = EmitUnion("""
            module Test.U
            union Status {
              Active
              Suspended(Reason: String)
            }
            """);

        Assert.Contains("sealed record Active() : Status", code);
        Assert.Contains("public static readonly Status Active = new Variants.Active()", code);
        Assert.Contains("sealed record Suspended(string Reason) : Status", code);
        Assert.Contains("public static Status Suspended(string reason) => new Variants.Suspended(reason)", code);
    }

    [Fact]
    public void ErrorType_GeneratesSameAbstractRecordPattern()
    {
        var code = EmitError("""
            module Test.U
            error PaymentError {
              InsufficientFunds(Available: Decimal)
              CardDeclined(Reason: String)
            }
            """);

        Assert.Contains("abstract record PaymentError", code);
        Assert.Contains("sealed record InsufficientFunds(decimal Available) : PaymentError", code);
        Assert.Contains("sealed record CardDeclined(string Reason) : PaymentError", code);
        Assert.Contains("public static PaymentError InsufficientFunds(decimal available) => new Variants.InsufficientFunds(available)", code);
    }

    [Fact]
    public void Union_PrivateConstructor()
    {
        var code = EmitUnion("""
            module Test.U
            union Status {
              Active
            }
            """);

        Assert.Contains("private Status() { }", code);
    }

    [Fact]
    public void DataVariant_MultipleFields_AllMapped()
    {
        var code = EmitUnion("""
            module Test.U
            union OrderEvent {
              OrderSubmitted(OrderId: Uuid, CustomerId: Uuid, At: Instant)
            }
            """);

        Assert.Contains("Guid OrderId", code);
        Assert.Contains("Guid CustomerId", code);
        Assert.Contains("DateTimeOffset At", code);
    }

    [Fact]
    public void UnionWithVariantDocs_EmitsEachDocAsItsOwnSummary()
    {
        // #922: the XML comment is the summary alone, so the parent carries
        // no variant list; each inner record keeps its own summary, so
        // hovering the variant type still shows its doc.
        var code = EmitUnion("""
            module Test.U
            /// Possible lifecycle states of an order.
            union OrderStatus {
              /// Customer is still editing.
              Draft
              /// Order has been confirmed but not yet paid.
              Confirmed
              Paid
              Cancelled(Reason: String)
            }
            """).ReplaceLineEndings("\n");

        Assert.Contains("/// <summary>\n/// Possible lifecycle states of an order.\n/// </summary>\n", code);
        Assert.DoesNotContain("<remarks>", code);
        Assert.Contains(
            "        /// <summary>\n        /// Customer is still editing.\n        /// </summary>\n        public sealed record Draft()",
            code);
        Assert.Contains(
            "        /// <summary>\n        /// Order has been confirmed but not yet paid.\n        /// </summary>\n",
            code);
    }

    /// <summary>
    /// A union with type cases emitted on its own, with no parser registry
    /// (#1241, D8): its converter reads through the union's Parse members
    /// and writes the tag beside the value as the host writes it, and as a
    /// domain event it is one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AUnionWithTypeCases_WithoutAParserRegistry_WritesTheHostForm(bool isDomainEvent)
    {
        var module = TrulicParser.Parse("module M\n\nshape Card {\n  Number: Integer\n}\n\nunion Pay(Card) {\n  Cash(Amount: Integer)\n}\n");
        var session = CodeGenSession.ForModule(module);
        var decl = session.Declared<BoundUnionDecl>("Pay");

        var code = UnionEmitter.EmitUnion(
            decl, isDomainEvent, parserRegistry: null, docCrefs: null, isTrait: null, statusColumn: false,
            nestedMembers: null, session);

        Assert.Contains("JsonException(\"Pay reads through its Parse members\")", code, StringComparison.Ordinal);
        Assert.Contains("writer.WriteString(\"case\", value.Case);", code, StringComparison.Ordinal);
        Assert.Equal(isDomainEvent, code.Contains(EmittedTypeNames.IDomainEvent, StringComparison.Ordinal));
    }

    [Fact]
    public void UnaffectedControlModule_EmitsUnchangedCSharp()
    {
        var module = TrulicParser.Parse("""
            module Probe.Control

            shape Simple {
              Qty: Integer
            }

            shape Holder<T> {
              Item: T
            }

            union UnusedInline<T> {
              Item(Value: T)
            }
            """);
        var actual = string.Join(
            "\n",
            CSharpEmitter.Emit(module)
                .Where(file => file.HintName != "__TrulicParseSupport.g.cs")
                .Select(file => $"// --- {file.HintName} ---\n{file.SourceText}"));

        GoldenFile.AssertMatches(
            Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots",
                nameof(UnaffectedControlModule_EmitsUnchangedCSharp) + ".cs.txt"),
            actual,
            "A module without the changed union forms must emit identical C# to the base.");
    }
}
