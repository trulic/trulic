using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class TraitEmitterTests
{
    private static string EmitTrait(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<TraitDecl>().Single();
        return TraitEmitter.Emit(decl);
    }

    [Fact]
    public void SimpleTrait_OneField_GeneratesInterfaceWithGetOnlyProperty()
    {
        var code = EmitTrait("""
            module Test.T
            trait Auditable {
              CreatedAt: DateTime
            }
            """);

        Assert.Contains("public interface IAuditable", code);
        Assert.Contains("DateTimeOffset CreatedAt { get; }", code);
    }

    [Fact]
    public void Trait_MultipleFields_GeneratesMultipleProperties()
    {
        var code = EmitTrait("""
            module Test.T
            trait Auditable {
              CreatedAt: DateTime
              UpdatedAt: DateTime
              CreatedBy: String
            }
            """);

        Assert.Contains("DateTimeOffset CreatedAt { get; }", code);
        Assert.Contains("DateTimeOffset UpdatedAt { get; }", code);
        Assert.Contains("string CreatedBy { get; }", code);
    }

    [Fact]
    public void Trait_IntegerField_MapsToLong()
    {
        var code = EmitTrait("""
            module Test.T
            trait Countable {
              Count: Integer
            }
            """);

        Assert.Contains("long Count { get; }", code);
    }

    [Fact]
    public void Trait_StringField_MapsToString()
    {
        var code = EmitTrait("""
            module Test.T
            trait Named {
              Name: String
            }
            """);

        Assert.Contains("string Name { get; }", code);
    }

    [Fact]
    public void Trait_UuidField_MapsToGuid()
    {
        var code = EmitTrait("""
            module Test.T
            trait Identifiable {
              Id: Uuid
            }
            """);

        Assert.Contains("Guid Id { get; }", code);
    }

    [Fact]
    public void Trait_DecimalField_MapsToDecimal()
    {
        var code = EmitTrait("""
            module Test.T
            trait Priced {
              Amount: Decimal
            }
            """);

        Assert.Contains("decimal Amount { get; }", code);
    }

    [Fact]
    public void Trait_BooleanField_MapsToBool()
    {
        var code = EmitTrait("""
            module Test.T
            trait Activatable {
              IsActive: Boolean
            }
            """);

        Assert.Contains("bool IsActive { get; }", code);
    }

    [Fact]
    public void Trait_WithDocComment_GeneratesXmlDocComment()
    {
        var code = EmitTrait("""
            module Test.T
            /// Marks an entity as auditable with timestamps.
            trait Auditable {
              CreatedAt: DateTime
            }
            """);

        Assert.Contains("/// <summary>", code);
        Assert.Contains("/// Marks an entity as auditable with timestamps.", code);
        Assert.Contains("/// </summary>", code);
    }

    [Fact]
    public void Trait_GeneratesCorrectPropertyTypes()
    {
        var code = EmitTrait("""
            module Test.T
            trait FullExample {
              Id: Uuid
              Name: String
              Count: Integer
              Price: Decimal
              Active: Boolean
              CreatedAt: DateTime
              BirthDate: Date
              StartTime: Time
            }
            """);

        Assert.Contains("Guid Id { get; }", code);
        Assert.Contains("string Name { get; }", code);
        Assert.Contains("long Count { get; }", code);
        Assert.Contains("decimal Price { get; }", code);
        Assert.Contains("bool Active { get; }", code);
        Assert.Contains("DateTimeOffset CreatedAt { get; }", code);
        Assert.Contains("DateOnly BirthDate { get; }", code);
        Assert.Contains("TimeOnly StartTime { get; }", code);
    }

    // =========================================================================
    // #466 — trait and trait-field doc comments must be XML-escaped, or a doc
    // containing `<`, `>`, or `&` produces malformed generated XML docs
    // (CS1570 in consuming projects, broken IntelliSense).
    // =========================================================================

    [Fact]
    public void TraitAndFieldDocs_WithXmlSignificantChars_AreEscaped()
    {
        var code = EmitTrait("""
            module Test.T
            /// Applies when Total < 100 & Fee > 0
            trait Discountable {
              /// List<Charge> to discount
              Charges: String
            }
            """);

        // Full-output pin so a mutation anywhere in the doc-comment emission
        // fails the test, not just the escaped fragment.
        Assert.Equal(
            "/// <summary>\n" +
            "/// Applies when Total &lt; 100 &amp; Fee &gt; 0\n" +
            "/// </summary>\n" +
            "public interface IDiscountable\n" +
            "{\n" +
            "    /// <summary>\n" +
            "    /// List&lt;Charge&gt; to discount\n" +
            "    /// </summary>\n" +
            "    string Charges { get; }\n" +
            "}\n",
            code.ReplaceLineEndings("\n"));
    }
}
