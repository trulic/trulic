using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class UnionEmitterTests
{
    private static string EmitUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<UnionDecl>().Single();
        return UnionEmitter.EmitUnion(decl);
    }

    private static string EmitError(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ErrorDecl>().Single();
        return UnionEmitter.EmitError(decl);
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
        var decl = TrulicParser.Parse("module M\n\nshape Card {\n  Number: Integer\n}\n\nunion Pay(Card) {\n  Cash(Amount: Integer)\n}\n")
            .Declarations.OfType<UnionDecl>().Single();

        var code = UnionEmitter.EmitUnion(decl, isDomainEvent);

        Assert.Contains("JsonException(\"Pay reads through its Parse members\")", code, StringComparison.Ordinal);
        Assert.Contains("writer.WriteString(\"case\", value.Case);", code, StringComparison.Ordinal);
        Assert.Equal(isDomainEvent, code.Contains(EmittedTypeNames.IDomainEvent, StringComparison.Ordinal));
    }

    [Fact]
    public void GenericAndInlineUnions_EmitExpectedWireFormConverters()
    {
        var module = TrulicParser.Parse("""
            module Test.UnionWire

            shape Line {
              Qty: Integer
            }

            union Dir {
              North
            }

            union Counts<T> {
              Item(Count: Option<Integer>, Value: T)
            }

            union Loaded<T>(List<T>, Line)

            union Pay(Line)
            """);
        var registry = ParserEmitter.Registry.Build(module, [module]);

        var dir = UnionEmitter.EmitUnion(module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Dir"), parserRegistry: registry);
        Assert.Contains("public override bool HandleNull => true;", dir, StringComparison.Ordinal);
        Assert.Contains("if (value is null) throw new global::System.Text.Json.JsonException(\"not a Dir\");", dir, StringComparison.Ordinal);
        Assert.DoesNotContain("WireFormFactory", dir, StringComparison.Ordinal);

        var counts = UnionEmitter.EmitUnion(module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Counts"), parserRegistry: registry);
        Assert.Contains("JsonConverterAttribute(typeof(__Trulic6CountsWireFormFactory))", counts, StringComparison.Ordinal);
        Assert.Contains("internal sealed class __Trulic6CountsWireForm<__T0> :", counts, StringComparison.Ordinal);
        Assert.Contains("public override bool HandleNull => true;", counts, StringComparison.Ordinal);
        Assert.Contains("JsonConverterAttribute(typeof(__Trulic6Counts4Item5CountForm))", counts, StringComparison.Ordinal);

        var loaded = UnionEmitter.EmitUnion(module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Loaded"), parserRegistry: registry);
        Assert.Contains("JsonConverterAttribute(typeof(__Trulic6LoadedWireFormFactory))", loaded, StringComparison.Ordinal);
        Assert.Contains("internal sealed class __Trulic6LoadedWireForm<__T0> :", loaded, StringComparison.Ordinal);
        Assert.DoesNotContain("HandleNull", loaded, StringComparison.Ordinal);

        var pay = UnionEmitter.EmitUnion(module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Pay"), parserRegistry: registry);
        Assert.Contains("JsonConverterAttribute(typeof(PayWireForm))", pay, StringComparison.Ordinal);
        Assert.DoesNotContain("WireFormFactory", pay, StringComparison.Ordinal);
    }
}
