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

        // HashCode.Combine hashes its inputs internally (null-safe), so we
        // pass identity fields directly rather than pre-hashing them.
        Assert.Contains("HashCode.Combine(StudentId, CourseId)", code);
        // Equals still uses EqualityComparer for null-safe structural equality.
        // (Uuid resolves to Guid in emitted C#.)
        Assert.Contains("EqualityComparer<Guid>.Default.Equals(StudentId, other.StudentId)", code);
        Assert.Contains("EqualityComparer<Guid>.Default.Equals(CourseId, other.CourseId)", code);
    }

    [Fact]
    public void Entity_CompositeKey_DoesNotDoubleHash()
    {
        // Regression: previously wrapped each field in
        // EqualityComparer<T>.Default.GetHashCode(f!) before passing to
        // HashCode.Combine/Add, which double-hashes because HashCode already
        // applies value?.GetHashCode() ?? 0 internally.
        var code = EmitEntity("""
            module Test.E
            entity BigKey(F1, F2, F3, F4, F5, F6, F7, F8, F9) {
              F1: Integer
              F2: Integer
              F3: Integer
              F4: Integer
              F5: Integer
              F6: Integer
              F7: Integer
              F8: Integer
              F9: Integer
            }
            """);

        Assert.DoesNotContain("GetHashCode(F1!)", code);
        Assert.Contains("hash.Add(F1);", code);
        Assert.Contains("hash.Add(F9);", code);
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
    public void Entity_GenericWithExample_EmitsGenericStaticProperty()
    {
        var code = EmitEntity("""
            module Test.E
            entity Page<T> {
              Id: Uuid
              Items: List<T>

              example Empty {
                Id: "00000000-0000-0000-0000-000000000000"
                Items: []
              }
            }
            """);

        // Generic entities must emit the parameterized type name so the
        // static readonly member compiles inside the `Page<T>` record.
        Assert.Contains("static readonly Page<T> Empty", code);
    }

    [Fact]
    public void Entity_CompositeKeyOverEightFields_UsesHashAccumulator()
    {
        var code = EmitEntity("""
            module Test.E
            entity BigKey(F1, F2, F3, F4, F5, F6, F7, F8, F9) {
              F1: Integer
              F2: Integer
              F3: Integer
              F4: Integer
              F5: Integer
              F6: Integer
              F7: Integer
              F8: Integer
              F9: Integer
            }
            """);

        // HashCode.Combine has overloads only up to 8 arguments, so
        // composite keys with more than 8 identity fields must fall back
        // to a HashCode accumulator.
        Assert.Contains("var hash = new HashCode();", code);
        Assert.Contains("hash.ToHashCode()", code);
    }

    [Fact]
    public void EntityWithIdentityExamplesAndTransitions_EmitsRichRemarks()
    {
        var code = EmitEntity("""
            module Test.E

            union OrderStatus {
              Draft
              Confirmed
              Paid
            }

            entity Order {
              Id: Uuid
              Status: OrderStatus

              transitions on Status {
                Confirm() {
                  Draft => Confirmed
                }
                Pay(amount: Decimal) {
                  Confirmed => Paid
                }
                forbidden {
                  Paid => Draft because "Payment cannot be undone"
                }
              }

              example Empty {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: OrderStatus.Draft
              }
            }
            """);

        Assert.Contains("/// <remarks>", code);
        Assert.Contains("<para><strong>Identity:</strong> <c>Id</c></para>", code);
        Assert.Contains("<para><strong>Examples:</strong></para>", code);
        Assert.Contains("<c>Empty</c>", code);
        Assert.Contains("<para><strong>Transitions:</strong></para>", code);
        Assert.Contains("<c>Confirm()</c> — Draft → Confirmed", code);
        // Parameterized transitions render their declared params so the
        // IDE tooltip matches the actual method signature
        // `TransitionEmitter` generates, not a misleading bare `Pay()`.
        Assert.Contains("<c>Pay(amount: decimal)</c> — Confirmed → Paid", code);
        Assert.Contains("forbidden: Paid → Draft — Payment cannot be undone", code);
    }

    [Fact]
    public void Entity_WithCheckClauses_EmitsValidateMethod()
    {
        // An entity carrying invariants must emit a Validate() method
        // returning the list of failing because-messages so callers can
        // surface them without re-running semantic analysis.
        var code = EmitEntity("""
            module Test.E
            error OrderError {
              EmptyName(Provided: String)
            }

            entity Order {
              Id: Uuid
              Name: String

              check Name != ""
                rejects OrderError.EmptyName(Name)
                because "Order name must not be empty"
              check Id != ""
                rejects OrderError.EmptyName(Name)
                because "Order Id must be set"
            }
            """);

        Assert.Contains("public IReadOnlyList<string> Validate()", code);
        Assert.Contains("var errors = new List<string>();", code);
        Assert.Contains("Order name must not be empty", code);
        Assert.Contains("Order Id must be set", code);
        Assert.Contains("return errors;", code);
    }

    [Fact]
    public void Entity_WithImplementBlock_EmitsAliasedTraitFieldForwarders()
    {
        // The `implement Trait { TraitField = SourceField }` form lets
        // an entity satisfy a trait whose fields are named differently
        // from the entity's own — codegen must emit an explicit
        // interface-member alias for each mapping so the trait
        // interface resolves to the entity's actual field.
        var code = EmitEntity("""
            module Test.E

            trait Billable {
              Total: Decimal
              Country: String
            }

            entity Order : Billable {
              Id: Uuid
              OrderTotal: Decimal
              ShipCountry: String

              implement Billable {
                Total = OrderTotal
                Country = ShipCountry
              }
            }
            """);

        Assert.Contains("IBillable", code);
        Assert.Contains("decimal IBillable.Total => OrderTotal;", code);
        Assert.Contains("string IBillable.Country => ShipCountry;", code);
    }

    [Fact]
    public void ExampleDescription_WithXmlSignificantChars_IsEscapedInDocComment()
    {
        // #503 (related sites): example names/descriptions flow into an XML
        // <summary>; XML-significant characters must be escaped or the
        // generated doc comment is malformed.
        var module = TrulicParser.Parse("""
            module Test.E
            entity Account {
              Id: Uuid

              example Standard {
                Id: "11111111-1111-1111-1111-111111111111"
              }
            }
            """);
        var decl = module.Declarations.OfType<EntityDecl>().First();
        decl = decl with
        {
            Examples = [decl.Examples[0] with { Description = "a < b & c" }],
        };

        var code = EntityEmitter.Emit(decl, ["Id"]);

        Assert.Contains(
            "/// <summary>Example: Standard - a &lt; b &amp; c</summary>",
            code);
    }
}
