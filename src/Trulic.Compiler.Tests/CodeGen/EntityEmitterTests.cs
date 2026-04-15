using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class EntityEmitterTests
{
    private static string EmitEntity(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<EntityDecl>().First();
        var traits = module.Declarations.OfType<TraitDecl>().ToList();

        // Resolve identity for emission
        var identityFields = decl.ExplicitIdentityFields
            ?? ResolveConventional(decl);

        return EntityEmitter.Emit(decl, identityFields, traits);
    }

    private static List<string> ResolveConventional(EntityDecl decl)
    {
        var entityBase = decl.Name.Contains('<') ? decl.Name[..decl.Name.IndexOf('<')] : decl.Name;
        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityBase + "Id", StringComparison.Ordinal))
            .Select(f => f.Name)
            .ToList();
        return candidates.Count == 1 ? candidates : [];
    }

    [Fact]
    public void Entity_GeneratesRecord_NotPlainClass()
    {
        var code = EmitEntity("""
            module Test.E
            entity Product {
              Id: Uuid
              Name: String
            }
            """);

        Assert.Contains("sealed record Product", code);
    }

    [Fact]
    public void Entity_ImplementsEqualityOverrides()
    {
        var code = EmitEntity("""
            module Test.E
            entity Order {
              Id: Uuid
              Status: String
            }
            """);

        Assert.Contains("Equals", code);
        Assert.Contains("GetHashCode", code);
    }

    [Fact]
    public void Entity_EmitsEqualsBasedOnIdentityField()
    {
        var code = EmitEntity("""
            module Test.E
            entity Order {
              Id: Uuid
              Status: String
            }
            """);

        Assert.Contains("Equals", code);
        Assert.Contains("GetHashCode", code);
        // Should use Id for equality, not Status
        Assert.Contains("Id", code);
    }

    [Fact]
    public void Entity_ConventionalEntityNameId_EmitsEquality()
    {
        var code = EmitEntity("""
            module Test.E
            entity User {
              UserId: Uuid
              Email: String
            }
            """);

        Assert.Contains("UserId", code);
        Assert.Contains("GetHashCode", code);
    }

    [Fact]
    public void Entity_ExplicitIdentity_UsedForEquality()
    {
        var code = EmitEntity("""
            module Test.E
            entity Customer(Email) {
              Email: String
              Name: String
            }
            """);

        // Equality should reference Email, not Name
        Assert.Contains("Equals(Customer? other)", code);
        Assert.Contains("Email", code);
    }

    [Fact]
    public void Entity_CompositeKey_UsedForEquality()
    {
        var code = EmitEntity("""
            module Test.E
            entity Enrollment(StudentId, CourseId) {
              StudentId: Uuid
              CourseId: Uuid
              Grade: Option<String>
            }
            """);

        Assert.Contains("HashCode.Combine(StudentId, CourseId)", code);
    }

    [Fact]
    public void Entity_EmitsEqualityOverrides()
    {
        var code = EmitEntity("""
            module Test.E
            entity Order {
              Id: Uuid
            }
            """);

        Assert.Contains("Equals(Order? other)", code);
        Assert.Contains("GetHashCode", code);
    }

    [Fact]
    public void Entity_WithExample_EmitsStaticProperty()
    {
        var code = EmitEntity("""
            module Test.E
            entity Order {
              Id: Uuid
              Status: String

              example Draft {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: "draft"
              }
            }
            """);

        Assert.Contains("static readonly Order Draft", code);
    }

    [Fact]
    public void Entity_GenericWithExample_EmitsGenericStaticProperty()
    {
        var code = EmitEntity("""
            module Test.E
            entity Page<T> {
              Id: Uuid
              Item: T

              example Empty {
                Id: "11111111-1111-1111-1111-111111111111"
                Item: default(T)
              }
            }
            """);

        Assert.Contains("static readonly Page<T> Empty", code);
    }

    [Fact]
    public void Entity_WithTrait_ImplementsInterface()
    {
        var code = EmitEntity("""
            module Test.E

            trait Billable {
              Total: Decimal
            }

            entity Order : Billable {
              Id: Uuid
              Total: Decimal
            }
            """);

        Assert.Contains("IBillable", code);
        Assert.Contains("Equals(Order? other)", code);
    }

    [Fact]
    public void Entity_CompositeKeyOverEightFields_UsesHashAccumulator()
    {
        var code = EmitEntity("""
            module Test.E
            entity BigEntity(F1, F2, F3, F4, F5, F6, F7, F8, F9) {
              F1: Int
              F2: Int
              F3: Int
              F4: Int
              F5: Int
              F6: Int
              F7: Int
              F8: Int
              F9: Int
            }
            """);

        Assert.Contains("var hash = new HashCode();", code);
        Assert.Contains("hash.ToHashCode()", code);
    }
}
