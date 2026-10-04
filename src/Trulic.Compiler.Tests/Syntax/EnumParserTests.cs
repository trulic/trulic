using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The <c>enum</c> declaration surface (#353): bare members, an optional
/// <c>= &lt;integer&gt;</c> discriminant, an optional <c>as "&lt;alias&gt;"</c>
/// wire string, per-member docs, and the one form the keyword refuses — a
/// member that carries a payload, which is a union variant (TRULIC1011).
/// </summary>
public class EnumParserTests
{
    private static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.True(diagnostics.Count == 0,
            "Unexpected diagnostics:\n" + string.Join("\n", diagnostics.Select(d => $"  {d.Code}: {d.Message}")));
        return module!;
    }

    [Fact]
    public void Enum_BareMembers_Parse()
    {
        var module = Parse("""
            module Test.Enums

            enum Status {
              Active
              Inactive
            }
            """);

        var decl = Assert.IsType<EnumDecl>(Assert.Single(module.Declarations));
        Assert.Equal("Status", decl.Name);
        Assert.Equal(new[] { "Active", "Inactive" }, decl.Members.Select(m => m.Name));
        Assert.All(decl.Members, m => Assert.Null(m.Discriminant));
        Assert.All(decl.Members, m => Assert.Null(m.Alias));
    }

    [Fact]
    public void Enum_DiscriminantAliasAndDocs_Parse()
    {
        var module = Parse("""
            module Test.Enums

            /// Where an order was placed.
            enum Channel {
              /// The web shop.
              Web
              Store = 5
              Phone as "call_center"
              Kiosk = 9 as "kiosk"
            }
            """);

        var decl = module.Declarations.OfType<EnumDecl>().Single();
        Assert.Equal("Where an order was placed.", decl.Doc?.Text);

        var web = decl.Members[0];
        Assert.Equal("The web shop.", web.Doc?.Text);
        Assert.Null(web.Discriminant);

        Assert.Equal(5, decl.Members[1].Discriminant);
        Assert.Null(decl.Members[1].Alias);

        Assert.Null(decl.Members[2].Discriminant);
        Assert.Equal("call_center", decl.Members[2].Alias);

        Assert.Equal(9, decl.Members[3].Discriminant);
        Assert.Equal("kiosk", decl.Members[3].Alias);
    }

    [Fact]
    public void Enum_Spans_CoverTheDeclarationAndEachMember()
    {
        var module = Parse("module Test.Enums\n\nenum Channel {\n  Web\n  Phone as \"call_center\"\n}\n");

        var decl = module.Declarations.OfType<EnumDecl>().Single();
        Assert.Equal(3, decl.Location.Line);
        Assert.Equal(6, decl.End?.Line);

        var phone = decl.Members[1];
        Assert.Equal(5, phone.Location.Line);
        Assert.Equal(3, phone.Location.Column);
        Assert.Equal(25, phone.End?.Column);
    }

    [Fact]
    public void Enum_VariantsView_MirrorsMembersWithoutPayloads()
    {
        // The variant-domain machinery (match exhaustiveness, value
        // resolution, docs) reads an enum through `Variants`; it must be the
        // member list, one payload-less variant each, in declaration order.
        var module = Parse("""
            module Test.Enums
            enum Channel {
              /// Documented.
              Web
              Store = 5
            }
            """);

        var decl = module.Declarations.OfType<EnumDecl>().Single();
        Assert.Equal(decl.Members.Select(m => m.Name), decl.Variants.Select(v => v.Name));
        Assert.All(decl.Variants, v => Assert.Empty(v.Fields));
        Assert.Equal("Documented.", decl.Variants[0].Doc?.Text);
        Assert.Equal(decl.Members[0].Location, decl.Variants[0].Location);
    }

    [Fact]
    public void Enum_MemberWithPayload_IsRefusedAsAUnionVariant()
    {
        var (_, diagnostics) = TrulicParser.TryParse("""
            module Test.Enums

            enum Channel {
              Web
              Card(Last4: String)
            }
            """);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.EnumMemberPayload);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(5, error.Location.Line);
        Assert.Contains("`Card` cannot carry fields", error.Message, StringComparison.Ordinal);
        Assert.Contains("union Channel { Card(...) }", error.Help, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("enum Channel {\n  Web = \"5\"\n}")]
    [InlineData("enum Channel {\n  Web as Store\n}")]
    [InlineData("enum {\n  Web\n}")]
    [InlineData("enum Channel\n  Web\n")]
    public void Enum_MalformedForms_FailToParse(string declaration)
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Test.Enums\n\n" + declaration + "\n");
        Assert.True(module is null || diagnostics.Count > 0, $"Expected a parse failure for: {declaration}");
    }

    [Fact]
    public void Enum_Keyword_IsReserved()
    {
        // `enum` is a keyword, so it cannot name a field.
        var (module, diagnostics) = TrulicParser.TryParse("module Test.Enums\n\nshape S {\n  enum: String\n}\n");
        Assert.True(module is null || diagnostics.Count > 0);
    }

    [Fact]
    public void Enum_AfterAMalformedDeclaration_IsReachedByRecovery()
    {
        // Recovery after a broken declaration synchronises on the next
        // declaration keyword. `enum` is one, so the enum after the broken
        // shape is parsed and reports its own diagnostic (TRULIC1011) instead
        // of being skipped with the shape's remains.
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Enums

            shape Broken {
              Field:
            }

            enum Status {
              Idle(x: Integer)
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.EnumMemberPayload);
        Assert.True(diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) >= 2);
        _ = module;
    }
}
