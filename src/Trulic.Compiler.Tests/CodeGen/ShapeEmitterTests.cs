using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class ShapeEmitterTests
{
    private static string EmitShape(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ShapeDecl>().First();
        var traits = module.Declarations.OfType<TraitDecl>().ToList();
        var tagDecls = module.Declarations.OfType<TagDecl>()
            .ToDictionary(t => t.Name);
        return ShapeEmitter.Emit(decl, traits, tagDecls);
    }

    [Fact]
    public void SimpleShape_GeneratesSealedRecord()
    {
        var code = EmitShape("""
            module Test.S
            shape Product {
              Name: String
              Price: Decimal
            }
            """);

        Assert.Contains("sealed record Product", code);
        Assert.Contains("string Name", code);
        Assert.Contains("decimal Price", code);
    }

    [Fact]
    public void ShapeWithTrait_ImplementsInterface()
    {
        var code = EmitShape("""
            module Test.S

            trait Billable {
              Total: Decimal
            }

            shape Order : Billable {
              Id: String
              Total: Decimal
            }
            """);

        Assert.Contains("sealed record Order", code);
        Assert.Contains(": IBillable", code);
    }

    [Fact]
    public void ShapeWithExample_GeneratesStaticProperty()
    {
        var code = EmitShape("""
            module Test.S
            shape Flags {
              Priority: Boolean
              GiftWrap: Boolean

              example Default {
                Priority: false
                GiftWrap: false
              }
            }
            """);

        // #751, plan H: an example is built on its first read and kept.
        Assert.Contains("public static Flags Default => __example_Default ??= new(", code);
        Assert.Contains("private static Flags? __example_Default;", code);
        Assert.Contains("Example: Default", code);
    }

    [Fact]
    public void ShapeWithMultipleFieldTypes_CorrectCSharpMapping()
    {
        var code = EmitShape("""
            module Test.S
            shape Entity {
              Id: Uuid
              Name: String
              Count: Integer
              Active: Boolean
              CreatedAt: Instant
              Price: Decimal
            }
            """);

        Assert.Contains("Guid Id", code);
        Assert.Contains("string Name", code);
        Assert.Contains("long Count", code);
        Assert.Contains("bool Active", code);
        Assert.Contains("DateTimeOffset CreatedAt", code);
        Assert.Contains("decimal Price", code);
    }

    [Fact]
    public void ShapeWithListField_UsesTrulicList()
    {
        var code = EmitShape("""
            module Test.S
            shape Order {
              Items: List<String>
            }
            """);

        Assert.Contains("TrulicList<string> Items", code);
    }

    [Fact]
    public void ShapeWithOptionField_UsesOption()
    {
        var code = EmitShape("""
            module Test.S
            shape Audit {
              UpdatedAt: Option<Instant>
            }
            """);

        Assert.Contains("global::Trulic.Runtime.Option<global::System.DateTimeOffset> UpdatedAt", code);
    }

    [Fact]
    public void ShapeWithImplementBlock_EmitsExplicitInterfaceProperties()
    {
        var code = EmitShape("""
            module Test.S

            trait Taxable {
              Total: Decimal
              Country: String
            }

            shape Order : Taxable {
              OrderTotal: Decimal
              ShipCountry: String

              implement Taxable {
                Total = OrderTotal
                Country = ShipCountry
              }
            }
            """);

        Assert.Contains("decimal ITaxable.Total => OrderTotal;", code);
        Assert.Contains("string ITaxable.Country => ShipCountry;", code);
    }

    [Fact]
    public void ShapeWithImplementBlock_DottedPath_EmitsNestedAccess()
    {
        var source = """
            module Test.S

            trait Auditable {
              CreatedBy: String
            }

            shape AuditInfo {
              CreatedBy: String
              CreatedAt: Instant
            }

            shape Order : Auditable {
              Audit: AuditInfo

              implement Auditable {
                CreatedBy = Audit.CreatedBy
              }
            }
            """;

        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ShapeDecl>().First(s => s.Name == "Order");
        var traits = module.Declarations.OfType<TraitDecl>().ToList();
        var code = ShapeEmitter.Emit(decl, traits);

        Assert.Contains("string IAuditable.CreatedBy => Audit.CreatedBy;", code);
    }

    [Fact]
    public void ShapeWithCheck_GeneratesTheGuardAndCreate()
    {
        var code = EmitShape("""
            module Test.S
            shape Order {
              Total: Decimal

              check Total >= 0.0 rejects InvalidOrder("Total must be non-negative")
                because "Total must be non-negative"
            }
            """);

        // The checks guard the constructor fail-fast and Create returns the
        // rejection (§3.6); the accumulating Validate() is gone.
        Assert.Contains("private readonly bool __guarded = __Guard(Total);", code);
        Assert.Contains("throw new global::Trulic.Runtime.RecordValidationException(", code);
        Assert.Contains("public static global::Trulic.Runtime.Result<Order, Rejection> Create(decimal Total)", code);
        Assert.DoesNotContain("Validate()", code);
    }

    [Fact]
    public void ShapeWithTaggedField_EmitsTrulicTagAttribute()
    {
        var code = EmitShape("""
            module Test.S

            tag PII propagates

            shape User {
              @PII Email: String
            }
            """);

        Assert.Contains("[property: global::Trulic.Runtime.TrulicTagAttribute(\"PII\", Propagates = true)]", code);
        // `property:` target — the field lowers to a record positional
        // parameter where a bare `[PII]` would not be a valid attribute.
        Assert.Contains("[property: PII]", code);
        Assert.DoesNotContain(" [PII]", code);
    }

    [Fact]
    public void ShapeWithTagWithBlocks_EmitsTrulicTagWithBlocksArray()
    {
        var code = EmitShape("""
            module Test.S

            tag Secret propagates blocks [Logging]

            shape User {
              @Secret PasswordHash: String
            }
            """);

        Assert.Contains("[property: global::Trulic.Runtime.TrulicTagAttribute(\"Secret\", Propagates = true, Blocks = new[] { \"Logging\" })]", code);
    }

    [Fact]
    public void ShapeWithUnknownTag_EmitsTrulicTagWithNameOnly()
    {
        var code = EmitShape("""
            module Test.S

            shape User {
              @External Email: String
            }
            """);

        Assert.Contains("[property: global::Trulic.Runtime.TrulicTagAttribute(\"External\")]", code);
    }

    [Fact]
    public void ShapeWithTagWithoutPropagates_EmitsTrulicTagWithNameOnly()
    {
        var code = EmitShape("""
            module Test.S

            tag Public

            shape Product {
              @Public Name: String
            }
            """);

        Assert.Contains("[property: global::Trulic.Runtime.TrulicTagAttribute(\"Public\")]", code);
        Assert.DoesNotContain("Propagates", code);
    }

    [Fact]
    public void ShapeWithExamples_EmitsTheSummaryAlone()
    {
        // #922: examples live in the docs; each example member keeps its own
        // summary, and the shape's XML comment is the shape's summary.
        var code = EmitShape("""
            module Test.S
            /// A line item in a cart.
            shape LineItem {
              Sku: String
              Quantity: Integer

              example Standard {
                Sku: "WIDGET-001"
                Quantity: 2
              }
            }
            """).ReplaceLineEndings("\n");

        Assert.Contains("/// <summary>\n/// A line item in a cart.\n/// </summary>\n", code);
        Assert.DoesNotContain("/// <remarks>", code);
        Assert.Contains("    /// <summary>\n    /// Example: Standard\n    /// </summary>\n", code);
    }

    // =========================================================================
    // #503 (related sites) — example names/docs flow into an XML
    // <summary>; XML-significant characters must be escaped or the generated
    // doc comment is malformed.
    // =========================================================================

    [Fact]
    public void ExampleDoc_WithXmlSignificantChars_IsEscapedInDocComment()
    {
        var module = TrulicParser.Parse("""
            module Test.S
            shape Product {
              Name: String

              /// cheap & cheerful <sample>
              example Standard {
                Name: "Widget"
              }
            }
            """);
        var decl = module.Declarations.OfType<ShapeDecl>().First();

        var code = ShapeEmitter.Emit(decl).ReplaceLineEndings("\n");

        Assert.Contains(
            "    /// <summary>\n    /// Example: Standard - cheap &amp; cheerful &lt;sample&gt;\n    /// </summary>\n",
            code);
        Assert.DoesNotContain("<sample>", code);
    }
}
