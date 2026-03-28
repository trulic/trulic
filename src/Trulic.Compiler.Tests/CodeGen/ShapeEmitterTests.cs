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
        return ShapeEmitter.Emit(decl, traits);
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

        Assert.Contains("public static readonly Flags Default", code);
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
              CreatedAt: DateTime
              Price: Decimal
            }
            """);

        Assert.Contains("Guid Id", code);
        Assert.Contains("string Name", code);
        Assert.Contains("int Count", code);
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
              UpdatedAt: Option<DateTime>
            }
            """);

        Assert.Contains("Option<DateTimeOffset> UpdatedAt", code);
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
              CreatedAt: DateTime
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
    public void ShapeWithCheck_GeneratesValidateMethod()
    {
        var code = EmitShape("""
            module Test.S
            shape Order {
              Total: Decimal

              check Total >= 0.0 rejects InvalidOrder("Total must be non-negative")
                because "Total must be non-negative"
            }
            """);

        Assert.Contains("IReadOnlyList<string> Validate()", code);
        Assert.Contains("errors.Add", code);
    }
}
