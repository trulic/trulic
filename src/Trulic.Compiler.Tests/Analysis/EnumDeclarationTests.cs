using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Semantic rules of an <c>enum</c> (#353): the closed set must stay closed
/// (no duplicate member, discriminant or alias — TRULIC2134..2136), the enum
/// joins the variant-domain machinery (exhaustive <c>match</c>, qualified and
/// bare member values, a field type), and it is not orderable.
/// </summary>
public sealed class EnumDeclarationTests
{
    private static IReadOnlyList<Diagnostic> Analyze(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return SemanticAnalyzer.Analyze(modules).Diagnostics;
    }

    // Every error but the verification-coverage contract (TRULIC3001), which
    // the fixtures do not carry verify blocks to satisfy.
    private static List<Diagnostic> Errors(params string[] sources) =>
        Analyze(sources)
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    [Fact]
    public void WellFormedEnum_IsClean()
    {
        var errors = Errors("""
            module Test.Enums

            enum Channel {
              Web
              Store = 5
              Phone as "call_center"
              Kiosk as "Kiosk"
            }

            shape Order {
              Channel: Channel
            }

            pure Label(order: Order): String {
              return match order.Channel {
                Web => "online"
                Store => "in store"
                Channel.Phone => order.Channel.Text
                Kiosk => "kiosk"
              };
            }

            pure Pick(): Channel { return Channel.Store; }

            pure IsWeb(c: Channel): Boolean { return c == Channel.Web; }
            """);

        Assert.Empty(errors);
    }

    [Fact]
    public void DuplicateMember_IsRefused()
    {
        var d = Assert.Single(Errors("""
            module Test.Enums
            enum Channel {
              Web
              Store
              Web
            }
            """), e => e.Code == DiagnosticCodes.DuplicateEnumMember);

        Assert.Contains("Web", d.Message, StringComparison.Ordinal);
        Assert.Equal(5, d.Location.Line);
    }

    [Theory]
    // Two written discriminants.
    [InlineData("Web = 1\n  Store = 1", "Store")]
    // A written discriminant colliding with the host numbering that continues
    // from the previous member (Store = 5, so Phone is implied 6).
    [InlineData("Web\n  Store = 5\n  Phone\n  Kiosk = 6", "Kiosk")]
    // The implied first value `0` colliding with a later explicit `0`.
    [InlineData("Web\n  Store = 0", "Store")]
    public void DuplicateDiscriminant_IsRefused(string members, string blamed)
    {
        var d = Assert.Single(Errors($"module Test.Enums\nenum Channel {{\n  {members}\n}}\n"),
            e => e.Code == DiagnosticCodes.DuplicateEnumDiscriminant);

        Assert.Contains($"Channel.{blamed}", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImpliedNumbering_FollowsTheHost_SoDistinctValuesAreClean()
    {
        // Web = 0, Store = 5, Phone = 6, Kiosk = 2: no two agree.
        Assert.Empty(Errors("""
            module Test.Enums
            enum Channel {
              Web
              Store = 5
              Phone
              Kiosk = 2
            }
            """));
    }

    [Theory]
    [InlineData("Phone as \"call_center\"\n  Kiosk as \"call_center\"")]
    [InlineData("Web\n  Phone as \"Web\"")]
    public void DuplicateAlias_IsRefused(string members)
    {
        var d = Assert.Single(Errors($"module Test.Enums\nenum Channel {{\n  {members}\n}}\n"),
            e => e.Code == DiagnosticCodes.DuplicateEnumAlias);
        Assert.Contains("Channel", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AliasEqualToItsOwnName_IsClean()
    {
        Assert.Empty(Errors("""
            module Test.Enums
            enum Channel {
              Web as "Web"
              Store
            }
            """));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    public void EmptyAlias_IsRefused(string alias)
    {
        var d = Assert.Single(Errors($"module Test.Enums\nenum Channel {{\n  Web as {alias}\n  Store\n}}\n"),
            e => e.Code == DiagnosticCodes.DuplicateEnumAlias);
        Assert.Contains("empty alias", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WrittenDiscriminant_AboveInt32_IsRefused()
    {
        // The host enum is a C# `int`; a larger value would be analysis-clean
        // but emit C# that does not compile (review 1, B2).
        var d = Assert.Single(Errors("""
            module Test.Enums
            enum Wide {
              Small
              Huge = 3000000000
            }
            """), e => e.Code == DiagnosticCodes.EnumDiscriminantOutOfRange);
        Assert.Contains("Huge", d.Message, StringComparison.Ordinal);
        Assert.Contains("2147483647", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImpliedDiscriminant_AboveInt32_IsRefused()
    {
        var d = Assert.Single(Errors("""
            module Test.Enums
            enum Wide {
              Last = 2147483647
              Overflow
            }
            """), e => e.Code == DiagnosticCodes.EnumDiscriminantOutOfRange);
        Assert.Contains("Overflow", d.Message, StringComparison.Ordinal);
        Assert.Contains("previous member", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DiscriminantAtInt32Max_IsClean()
    {
        Assert.Empty(Errors("""
            module Test.Enums
            enum Wide {
              Small
              Last = 2147483647
            }
            """));
    }

    [Fact]
    public void SelfNamedMember_IsRefused()
    {
        // `enum Channel { Channel }` would emit a C# member named after its
        // enclosing type (CS0542); the same rule a union variant answers to.
        var d = Assert.Single(Errors("""
            module Test.Enums
            enum Channel {
              Web
              Channel
            }
            """), e => e.Code == DiagnosticCodes.SelfNamedVariant);
        Assert.Contains("enum 'Channel' declares a member named 'Channel'", d.Message, StringComparison.Ordinal);
        Assert.Equal(4, d.Location.Line);
    }

    [Theory]
    [InlineData("Channel.Web()", "a call")]
    [InlineData("Channel.Web {}", "a record")]
    public void MemberApplied_IsRefused(string expression, string form)
    {
        // A member is a constant: applying it would emit an invocation of a
        // C# enum field (CS1955).
        var d = Assert.Single(Errors($$"""
            module Test.Enums
            enum Channel {
              Web
              Store
            }
            pure Pick(): Channel { return {{expression}}; }
            """), e => e.Code == DiagnosticCodes.EnumMemberApplied);
        Assert.Contains("'Channel.Web'", d.Message, StringComparison.Ordinal);
        Assert.Contains(form, d.Message, StringComparison.Ordinal);
        Assert.Equal(6, d.Location.Line);
    }

    [Fact]
    public void Match_MissingAMember_IsNotExhaustive()
    {
        // The same coverage rule a union has: TRULIC2077, an error naming the
        // uncovered member.
        var diagnostics = Analyze("""
            module Test.Enums
            enum Channel {
              Web
              Store
              Phone
            }
            pure Label(c: Channel): String {
              return match c {
                Web => "online"
                Store => "in store"
              };
            }
            """);

        var d = Assert.Single(diagnostics, x => x.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal("Match on 'Channel' does not cover variant 'Phone'", d.Message);
    }

    [Fact]
    public void Match_OverAnEnumField_IsCheckedTheSameWay()
    {
        var diagnostics = Analyze("""
            module Test.Enums
            enum Channel {
              Web
              Store
            }
            shape Order { Channel: Channel }
            pure Label(order: Order): String {
              return match order.Channel {
                Web => "online"
              };
            }
            """);

        var d = Assert.Single(diagnostics, x => x.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'Store'", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Match_UnknownMember_IsRefused()
    {
        var errors = Errors("""
            module Test.Enums
            enum Channel {
              Web
              Store
            }
            pure Label(c: Channel): String {
              return match c {
                Web => "online"
                Store => "in store"
                Fax => "fax"
              };
            }
            """);

        Assert.NotEmpty(errors);
        Assert.Contains(errors, d => d.Message.Contains("Fax", StringComparison.Ordinal));
    }

    [Fact]
    public void EnumMember_WithPayloadInUse_IsRefused()
    {
        // A member is a constant: constructing it with arguments is not a form.
        var errors = Errors("""
            module Test.Enums
            enum Channel {
              Web
              Store
            }
            pure Pick(): Channel { return Channel.Web("x"); }
            """);

        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Enum_IsNotOrderable()
    {
        var errors = Errors("""
            module Test.Enums
            enum Channel {
              Web
              Store
            }
            pure Later(a: Channel, b: Channel): Boolean { return a < b; }
            """);

        var d = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.NonScalarRelationalOperand, d.Code);
        Assert.Contains("Channel", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enum_IsVisibleAcrossModules_ByImport()
    {
        var errors = Errors(
            """
            module Test.Shared
            enum Channel {
              Web
              Store
            }
            """,
            """
            module Test.App
            import Test.Shared { Channel }
            shape Order { Channel: Channel }
            pure Label(order: Order): String {
              return match order.Channel {
                Web => "online"
                Store => "in store"
              };
            }
            pure Pick(): Channel { return Channel.Web; }
            """);

        Assert.Empty(errors);
    }

    [Fact]
    public void Enum_SharingANameWithAnotherDeclaration_IsRefused()
    {
        var errors = Errors("""
            module Test.Enums
            enum Channel {
              Web
            }
            shape Channel {
              Id: String
            }
            """);

        Assert.Contains(errors, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public void VariantDomains_IndexAnEnumAsAPayloadLessDomain()
    {
        var module = TrulicParser.Parse("""
            module Test.Enums
            enum Channel {
              Web
              Store
            }
            """);
        var index = VariantDomains.BuildIndex(module, [module]);

        var domain = index.DomainOf("Channel");
        Assert.NotNull(domain);
        Assert.True(domain!.IsEnum);
        Assert.False(domain.IsError);
        Assert.Equal(new[] { "Web", "Store" }, domain.EffectiveVariants.Select(v => v.Name));
        Assert.All(domain.EffectiveVariants, v => Assert.Empty(v.Fields));
    }
}
