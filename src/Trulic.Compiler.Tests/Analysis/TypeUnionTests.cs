using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A union can list existing types as its cases (#1241, D8, D8a, D8b). A
/// value of a case type fills a slot of the union as it is, the case whose
/// type is its own winning over one it converts to; a <c>match</c> reads a
/// type case as it reads a variant, for exhaustiveness and reachability; and
/// the declaration refuses two cases one value could fill alike
/// (TRULIC2166) and a bare type parameter as a case (TRULIC2167). A value
/// that converts to two cases and is neither is refused at the use
/// (TRULIC2168).
/// </summary>
public class TypeUnionTests
{
    private const string Shapes = """
        shape Card {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        union Pay(Card, Invoice)

        """;

    private static AnalysisResult Analyze(string body) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Pay\n\n" + body)]);

    private static List<Diagnostic> Errors(string body) =>
        Analyze(body).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static List<Diagnostic> All(string body) =>
        Analyze(body).Diagnostics
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static string Render(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));

    private static TypedModule Table(AnalysisResult result) =>
        result.Analyses!.For(result.Analyses.Modules.Single(m => m.Name == "Test.Pay")).Typed;

    private static IEnumerable<AstNode> Nodes(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Nodes(child))
                yield return descendant;
    }

    [Fact]
    public void AValueOfACaseType_FillsTheUnionSlot_AndTheExplicitSpellingToo()
    {
        var errors = Errors(Shapes + """
            pure Use(p: Pay): Integer {
              return 1;
            }

            pure F(card: Card, invoice: Invoice): Integer {
              return Use(card) + Use(invoice) + Use(Pay.Card(card));
            }
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    [Fact]
    public void TheExplicitSpelling_OfAnotherCasesValue_IsRefused()
    {
        var errors = Errors(Shapes + """
            pure Use(p: Pay): Integer {
              return 1;
            }

            pure F(invoice: Invoice): Integer {
              return Use(Pay.Card(invoice));
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(17, error.Location.Line);
    }

    [Fact]
    public void AValueOfNoCase_IsRefusedAtTheSlot()
    {
        var errors = Errors(Shapes + """
            shape Coupon {
              Code: String
            }

            pure Use(p: Pay): Integer {
              return 1;
            }

            pure F(coupon: Coupon): Integer {
              return Use(coupon);
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(21, error.Location.Line);
    }

    [Fact]
    public void AListOfACase_DoesNotFillAListOfTheUnion()
    {
        var errors = Errors(Shapes + """
            pure Use(ps: List<Pay>): Integer {
              return ps.length;
            }

            pure F(cards: List<Card>): Integer {
              return Use(cards);
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(17, error.Location.Line);
    }

    [Fact]
    public void ALiteral_FillsTheCaseOfItsOwnType_AndAnAliasValueItsAliasCase()
    {
        var result = Analyze("""
            type Email: String

            union Mail(Email, String)

            pure Literal(): Integer {
              let m: Mail = "a@b";
              return 1;
            }

            pure Aliased(email: Email): Integer {
              let m: Mail = email;
              return 1;
            }
            """);

        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        Assert.True(errors.Count == 0, Render(errors));
        var typed = Table(result);
        var lets = typed.Module.Declarations.OfType<FunctionDecl>()
            .SelectMany(f => Nodes(f.Body!)).OfType<LetStatement>().ToList();
        Assert.Equal(2, lets.Count);
        Assert.Equal("String", Assert.IsType<Conversion.ToCase>(typed.ConversionAt(lets[0].Value)).Case);
        Assert.Equal("Email", Assert.IsType<Conversion.ToCase>(typed.ConversionAt(lets[1].Value)).Case);
    }

    [Fact]
    public void AValueThatConvertsToTwoCases_IsRefusedAtTheUse_NamingBoth()
    {
        var errors = Errors("""
            type Count: Integer

            type Age: Integer

            union Tally(Count, Age)

            pure F(): Integer {
              let t: Tally = 5;
              return 1;
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.AmbiguousUnionCase, error.Code);
        Assert.Equal(10, error.Location.Line);
        Assert.Contains("`Count` and `Age`", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMatchOverEveryCase_IsExhaustive_WithoutAWildcard()
    {
        var diagnostics = All(Shapes + """
            pure F(p: Pay): Integer {
              return match p {
                Card c => c.Number
                Invoice { Total: t } => t
              };
            }
            """);

        Assert.True(diagnostics.Count == 0, Render(diagnostics));
    }

    [Fact]
    public void AMatchMissingACase_IsRefused_NamingTheCase()
    {
        var errors = All(Shapes + """
            pure F(p: Pay): Integer {
              return match p {
                Card c => c.Number
              };
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.NonExhaustiveVariantMatch, error.Code);
        Assert.Contains("Invoice", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnArmAfterItsCaseIsCovered_IsUnreachable()
    {
        var diagnostics = All(Shapes + """
            pure F(p: Pay): Integer {
              return match p {
                Card c => c.Number
                Card { Number: 5 } => 5
                Invoice => 0
              };
            }
            """);

        var redundant = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.RedundantVariantMatchArm, redundant.Code);
        Assert.Equal(15, redundant.Location.Line);
    }

    [Theory]
    [InlineData("listed twice", "union Twice(Card, Card)", 10)]
    [InlineData("an instantiation could make one", "union Pair<T>(List<T>, List<Integer>)", 10)]
    [InlineData("an inline case of a type case's name", "union Tender(Card) {\n  Card(Code: String)\n}", 11)]
    public void TwoCasesOneValueCouldFill_AreRefusedAtTheDeclaration(string kind, string union, int line)
    {
        Assert.NotEmpty(kind);
        var errors = Errors("""
            shape Card {
              Number: Integer
            }

            shape Invoice {
              Total: Integer
            }

            """ + union + "\n");

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UnionCaseOverlap, error.Code);
        Assert.Equal(line, error.Location.Line);
    }

    [Fact]
    public void CasesNoValueFillsAlike_AreAccepted()
    {
        var errors = Errors(Shapes + """
            type Cents: Integer

            union Id(Integer, String)

            union Amount(Cents, List<Cents>)

            union Exact(Cents, Integer)

            union Tender(Card, Invoice) {
              Cash(Amount: Integer)
            }
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    [Fact]
    public void ABareTypeParameter_IsRefusedAsACase_AndAContainerOverItIsNot()
    {
        var errors = Errors("""
            shape Failure {
              Why: String
            }

            union Loaded<T>(T, Failure)

            union Batch<T>(List<T>, Failure)
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeParameterUnionCase, error.Code);
        Assert.Equal(7, error.Location.Line);
    }

    [Fact]
    public void BranchesOfTwoCasesWithNoSlot_JoinAtTheUnionThatListsBoth()
    {
        var result = Analyze(Shapes + """
            pure F(flag: Boolean, card: Card, invoice: Invoice): Integer {
              let p = if (flag) { card } else { invoice };
              return match p {
                Card c => c.Number
                Invoice => 0
              };
            }
            """);

        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        Assert.True(errors.Count == 0, Render(errors));
        var let = Table(result).Module.Declarations.OfType<FunctionDecl>()
            .SelectMany(f => Nodes(f.Body!)).OfType<LetStatement>().Single();
        Assert.Equal("Pay", Table(result).TypeOf(let.Value)?.Type.Name);
    }

    [Fact]
    public void BranchesThatJoinAtATraitAndAUnion_AreRefused_NamingBoth()
    {
        var errors = Errors("""
            trait Totalled {
              Number: Integer
            }

            shape Card : Totalled {
              Number: Integer
            }

            shape Invoice : Totalled {
              Number: Integer
            }

            union Pay(Card, Invoice)

            pure F(flag: Boolean, card: Card, invoice: Invoice): Integer {
              let p = if (flag) { card } else { invoice };
              return 1;
            }
            """);

        var error = Assert.Single(errors);
        Assert.Contains("Totalled", error.Message, StringComparison.Ordinal);
        Assert.Contains("Pay", error.Message, StringComparison.Ordinal);
    }
}
