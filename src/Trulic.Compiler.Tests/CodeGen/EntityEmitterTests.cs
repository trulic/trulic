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

        // Every identity field decides equality and the hash; a non-identity
        // field decides neither. Both sides route through TrulicEquality, which
        // is what makes a Bytes identity field compare by content (ADR-0020).
        Assert.Contains("TrulicEquality.AreEqual<global::System.Guid>(this.StudentId, other.StudentId)", code);
        Assert.Contains("TrulicEquality.AreEqual<global::System.Guid>(this.CourseId, other.CourseId)", code);
        Assert.Contains("TrulicEquality.HashOf<global::System.Guid>(this.StudentId)", code);
        Assert.Contains("TrulicEquality.HashOf<global::System.Guid>(this.CourseId)", code);
        Assert.DoesNotMatch(@"TrulicEquality\.(AreEqual|HashOf)[^(]*\(this\.Grade", code);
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

        Assert.Contains("public static Order Draft => __example_Draft ??= new(", code);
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
    public void Entity_GenericWithExample_EmitsTheSpelledInstantiationInACompanion()
    {
        var code = EmitEntity("""
            module Test.E
            entity Page<T> {
              Id: Uuid
              Items: List<T>

              example Empty: Page<Integer> {
                Id: "00000000-0000-0000-0000-000000000000"
                Items: []
              }
            }
            """);

        // #700: `Page.Empty` names a non-generic class, so the example is a
        // member of one beside the record, typed at the spelled arguments.
        var companion = code[code.IndexOf("/// <summary>The examples of the generic", StringComparison.Ordinal)..];
        Assert.Equal("""
            /// <summary>The examples of the generic <c>Page</c>.</summary>
            [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
            public static partial class Page
            {
                /// <summary>
                /// Example: Empty
                /// </summary>
                public static Page<long> Empty => __example_Empty ??= new(
                    Id: new global::System.Guid("00000000-0000-0000-0000-000000000000"),
                    Items: global::Trulic.Runtime.TrulicList.Of<long>()
                );
                private static Page<long>? __example_Empty;

            }

            """.ReplaceLineEndings("\n"), companion.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("static Page<T>", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Entity_CompositeKeyOfAnySize_HashesEveryIdentityFieldOnce()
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

        // A composite key of any size hashes EVERY identity field, once each.
        // The previous emission combined through HashCode, whose overloads stop
        // at eight arguments and needed a second spelling past that; the fold
        // has no arity limit, so the ninth field is not a special case.
        foreach (var field in Enumerable.Range(1, 9).Select(i => $"F{i}"))
        {
            var hashOf = $"TrulicEquality.HashOf<long>(this.{field})";
            Assert.Equal(1, CountOccurrences(code, hashOf));
        }
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal);
             i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    [Fact]
    public void EntityWithIdentityExamplesAndTransitions_EmitsNoRemarks()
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
                Confirm {
                  Draft => Confirmed
                }
                Pay(amount: Decimal) {
                  Confirmed => Paid
                }
                never Paid => Draft because "Payment cannot be undone"
              }

              example Empty {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: OrderStatus.Draft
              }
            }
            """);

        // #922: identity, examples and transitions live in the docs; the
        // entity carries no doc comment, so the XML has no block for it.
        Assert.DoesNotContain("/// <remarks>", code);
        Assert.DoesNotContain("Payment cannot be undone", code);
    }

    [Fact]
    public void Entity_WithCheckClauses_EmitsTheGuardAndCreate()
    {
        // An entity carrying invariants guards its constructor fail-fast
        // (§3.6): the first failing check throws RecordValidationException
        // with its message, and Create returns the check's rejection.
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

        Assert.Contains("private readonly bool __guarded = __Guard(Id, Name);", code);
        Assert.Contains("throw new global::Trulic.Runtime.RecordValidationException(", code);
        Assert.Contains("public static global::Trulic.Runtime.Result<Order, OrderError> Create(", code);
        Assert.Contains("Order name must not be empty", code);
        Assert.Contains("Order Id must be set", code);
        Assert.DoesNotContain("Validate()", code);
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
    public void ExampleDoc_WithXmlSignificantChars_IsEscapedInDocComment()
    {
        // #503 (related sites): example names/docs flow into an XML
        // <summary>; XML-significant characters must be escaped or the
        // generated doc comment is malformed.
        var module = TrulicParser.Parse("""
            module Test.E
            entity Account {
              Id: Uuid

              /// a < b & c
              example Standard {
                Id: "11111111-1111-1111-1111-111111111111"
              }
            }
            """);
        var decl = module.Declarations.OfType<EntityDecl>().First();

        var code = EntityEmitter.Emit(decl, ["Id"]).ReplaceLineEndings("\n");

        Assert.Contains(
            "    /// <summary>\n    /// Example: Standard - a &lt; b &amp; c\n    /// </summary>\n",
            code);
    }
}
