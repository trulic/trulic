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

    /// <summary>
    /// A container case is a case to exhaustiveness (#1241, review B1): its
    /// arm is written with type arguments, so the parser reads it as a
    /// <c>TypeCasePattern</c>, and the arm covers the case its spelling names.
    /// </summary>
    [Fact]
    public void AMatchOverEveryCase_WithAContainerCase_IsExhaustive_WithoutAWildcard()
    {
        var diagnostics = All("""
            union Amount(Integer, List<Integer>)

            pure Size(a: Amount): Integer {
              return match a {
                Integer n => n
                List<Integer> xs => xs.length
              };
            }
            """);

        Assert.True(diagnostics.Count == 0, Render(diagnostics));
    }

    [Fact]
    public void ASecondArmForAContainerCase_IsRedundant()
    {
        var diagnostics = All("""
            union Amount(Integer, List<Integer>)

            pure Size(a: Amount): Integer {
              return match a {
                Integer n => n
                List<Integer> xs => xs.length
                List<Integer> ys => 0
              };
            }
            """);

        var redundant = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.RedundantVariantMatchArm, redundant.Code);
        Assert.Equal(9, redundant.Location.Line);
    }

    /// <summary>
    /// A value fills a type case through one step of the lattice (#1241,
    /// review N1): an alias's chain down to its base is one step, ToBase.
    /// </summary>
    [Fact]
    public void AnAliasValue_FillsItsBasesCase_InOneStep()
    {
        var errors = Errors("""
            type Count: Integer

            union Tally(Integer, String)

            pure F(c: Count): Tally {
              return c;
            }
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    /// <summary>
    /// The error path: two steps are no case. An alias over <c>Integer</c>
    /// reaches a <c>Decimal</c> case only through its base and then a
    /// widening, so it fills neither case of the union.
    /// </summary>
    [Fact]
    public void AnAliasValue_ThatReachesACaseInTwoSteps_FillsNoCase()
    {
        var errors = Errors("""
            type Count: Integer

            union Measure(Decimal, String)

            pure F(c: Count): Measure {
              return c;
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(8, error.Location.Line);
    }

    /// <summary>
    /// An inline case of a union with type cases may not take the name of a
    /// member of the struct the union emits as (#1241, review N4): its
    /// factory would sit beside the member of that name. The declaration is
    /// refused at the case, naming the member.
    /// </summary>
    [Theory]
    [InlineData("Value")]
    [InlineData("Case")]
    [InlineData("TryGet")]
    [InlineData("Equals")]
    [InlineData("GetHashCode")]
    [InlineData("ToString")]
    [InlineData("CompareTo")]
    [InlineData("Parse")]
    [InlineData("ParseDraft")]
    [InlineData("ParseAt")]
    public void AnInlineCaseNamedAfterAWrapperMember_IsRefused(string name)
    {
        var errors = Errors($$"""
            union Boxed(Integer) {
              {{name}}(N: Integer)
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeUnionMemberName, error.Code);
        Assert.Equal(4, error.Location.Line);
        Assert.Contains($"`{name}`", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The happy path: the names stay free for an inline case of a union
    /// that lists no type, which emits no such struct, and for an inline
    /// case whose name only starts like a member.
    /// </summary>
    [Fact]
    public void AWrapperMembersName_IsFree_ForAPlainUnionsCase()
    {
        var errors = Errors("""
            union Plain {
              Value(N: Integer)
              Case
            }

            union Boxed(Integer) {
              Valued(N: Integer)
            }
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    /// <summary>
    /// A slot of an alias over a union with type cases takes a value of the
    /// union, which the alias then checks (#1241, review N2): the explicit
    /// case fills it.
    /// </summary>
    [Fact]
    public void AnAliasOverATypeUnion_TakesAValueOfTheUnion()
    {
        var errors = Errors(Shapes + """
            type Pick: Pay

            pure F(card: Card): Pick {
              return Pay.Card(card);
            }
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    /// <summary>
    /// The error path, as §3.5.3 states it: such a slot is no slot of the
    /// union, so a value of a case type does not fill it as it is.
    /// </summary>
    [Fact]
    public void AnAliasOverATypeUnion_IsNoSlotForACaseValue()
    {
        var errors = Errors(Shapes + """
            type Pick: Pay

            pure F(card: Card): Pick {
              return card;
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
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

    /// <summary>
    /// A generic union's container case at an instantiation (#1241, D8):
    /// <c>union Loaded&lt;T&gt;(List&lt;T&gt;, Card)</c> at
    /// <c>Loaded&lt;Integer&gt;</c> lists the case <c>List&lt;Integer&gt;</c>,
    /// so a list of integers fills it and the arm <c>List&lt;Integer&gt; xs</c>
    /// matches it; the same for a map, an option and a nested list over
    /// <c>T</c>. A match over both cases needs no <c>_</c>.
    /// </summary>
    [Theory]
    [InlineData("List<T>", "[n, n]", "List<Integer>")]
    [InlineData("Map<String, T>", "Map { \"a\": n }", "Map<String, Integer>")]
    [InlineData("Option<T>", "Some(n)", "Option<Integer>")]
    [InlineData("List<List<T>>", "[[n]]", "List<List<Integer>>")]
    public void AGenericUnionsContainerCase_IsFilledAndMatched_AtAnInstantiation(string caseType, string value, string pattern)
    {
        var reported = All(GenericContainer(caseType, value, pattern));

        Assert.True(reported.Count == 0, Render(reported));
    }

    /// <summary>
    /// The case is the instantiation's, not any container: a list of
    /// strings fills no case of <c>Loaded&lt;Integer&gt;</c>
    /// (<c>TRULIC2147</c>), an arm <c>List&lt;String&gt;</c> names no case of
    /// it (<c>TRULIC2100</c>), a match without the container case misses it
    /// (<c>TRULIC2077</c>), and a second arm for it is redundant
    /// (<c>TRULIC2086</c>).
    /// </summary>
    [Theory]
    [InlineData("List<T>", "[\"a\"]", "List<Integer>", "", DiagnosticCodes.DeclaredTypeMismatch, 17)]
    [InlineData("List<T>", "[n]", "List<String>", "", DiagnosticCodes.UnknownVariantPattern, 11)]
    [InlineData("Option<T>", "Some(\"a\")", "Option<Integer>", "", DiagnosticCodes.DeclaredTypeMismatch, 17)]
    [InlineData("List<List<T>>", "[[n]]", "List<List<String>>", "", DiagnosticCodes.UnknownVariantPattern, 11)]
    [InlineData("List<T>", "[n]", "Card", "", DiagnosticCodes.NonExhaustiveVariantMatch, 10)]
    [InlineData("List<T>", "[n]", "List<Integer>", "    List<Integer> ys => 2\n", DiagnosticCodes.RedundantVariantMatchArm, 12)]
    public void AGenericUnionsContainerCase_IsTheInstantiations(
        string caseType, string value, string pattern, string extraArm, string code, int line)
    {
        var source = GenericContainer(caseType, value, pattern);
        if (extraArm.Length > 0)
            source = source.Replace("    Card c => c.Number\n", extraArm + "    Card c => c.Number\n", StringComparison.Ordinal);
        if (pattern == "Card")
            source = source.Replace("    Card xs => 1\n", "", StringComparison.Ordinal);

        var reported = All(source).Where(d => d.Code == code).ToList();

        Assert.True(reported.Count == 1 && reported[0].Location.Line == line, Render(All(source)));
    }

    private static string GenericContainer(string caseType, string value, string pattern) => $$"""
        shape Card {
          Number: Integer
        }

        union Loaded<T>({{caseType}}, Card)

        pure Loads(l: Loaded<Integer>): Integer {
          return match l {
            {{pattern}} xs => 1
            Card c => c.Number
          };
        }

        pure Of(n: Integer): Integer {
          return Loads({{value}});
        }
        """;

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
