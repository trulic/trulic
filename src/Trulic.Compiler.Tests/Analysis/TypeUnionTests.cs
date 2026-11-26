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

    /// <summary>A stored list of a case fills a list of the union element
    /// by element (§3.5.3); a list of a shape that is no case does not.</summary>
    [Fact]
    public void AListOfACase_FillsAListOfTheUnion()
    {
        var errors = Errors(Shapes + """
            pure Use(ps: List<Pay>): Integer {
              return ps.Length;
            }

            pure F(cards: List<Card>): Integer {
              return Use(cards);
            }
            """);

        Assert.Empty(errors);
    }

    [Fact]
    public void AListOfNoCase_DoesNotFillAListOfTheUnion()
    {
        var errors = Errors(Shapes + """
            shape Coupon {
              Code: String
            }

            pure Use(ps: List<Pay>): Integer {
              return ps.Length;
            }

            pure F(coupons: List<Coupon>): Integer {
              return Use(coupons);
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(21, error.Location.Line);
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
                List<Integer> xs => xs.Length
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
                List<Integer> xs => xs.Length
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
    /// factory would sit beside the member of that name. A case without a
    /// payload is a static member, so the struct's methods are refused too;
    /// with a payload it overloads them. Nor may a case take a member
    /// of <c>object</c> its record would hide (CS0108). The declaration is
    /// refused at the case, naming the member.
    /// </summary>
    [Theory]
    [InlineData("Value", true)]
    [InlineData("Case", true)]
    [InlineData("Equals", true)]
    [InlineData("GetHashCode", true)]
    [InlineData("ToString", true)]
    [InlineData("TryGet", false)]
    [InlineData("Parse", false)]
    [InlineData("ParseDraft", false)]
    [InlineData("ParseAt", false)]
    [InlineData("GetType", true)]
    [InlineData("MemberwiseClone", false)]
    [InlineData("ReferenceEquals", true)]
    public void AnInlineCaseNamedAfterAWrapperMember_IsRefused(string name, bool payload)
    {
        var errors = Errors($$"""
            union Boxed(Integer) {
              {{name}}{{(payload ? "(N: Integer)" : "")}}
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(4, error.Location.Line);
        Assert.Contains($"`{name}`", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The struct implements <c>IComparable&lt;T&gt;.CompareTo</c>
    /// explicitly, so an inline case <c>CompareTo</c> sits beside no member of
    /// that name. A case with a payload overloads the struct's methods.</summary>
    [Theory]
    [InlineData("CompareTo")]
    [InlineData("TryGet")]
    [InlineData("Parse")]
    [InlineData("ParseDraft")]
    [InlineData("ParseAt")]
    public void AnInlineCaseThatMeetsNoStructMember_IsAccepted(string name)
    {
        var errors = Errors($$"""
            union Boxed(Integer) {
              {{name}}(N: Integer)
            }
            """);

        Assert.True(errors.Count == 0, string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    /// <summary>
    /// A union with type cases may not take the name of a member its struct
    /// declares, nor <c>Variants</c>, the class its inline cases' records sit
    /// in: inside the struct that member would share the type's name (CS0542),
    /// so the declaration is refused at the union, naming the member. A member
    /// the struct inherits from <c>object</c> is free
    /// (<c>RecordMemberNameGridTests.AUnionNamedLikeAMemberOfObject_CompilesAndRunsItsRows</c>).
    /// </summary>
    [Theory]
    [InlineData("Value")]
    [InlineData("Case")]
    [InlineData("TryGet")]
    [InlineData("Equals")]
    [InlineData("GetHashCode")]
    [InlineData("ToString")]
    [InlineData("Parse")]
    [InlineData("ParseDraft")]
    [InlineData("ParseAt")]
    [InlineData("Variants")]
    public void AUnionNamedAfterAMemberOfItsStruct_IsRefused(string name)
    {
        var errors = Errors($$"""
            shape Card {
              Number: Integer
            }

            union {{name}}(Card) {
              Cash(Amount: Integer)
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(7, error.Location.Line);
        Assert.Contains($"`{name}`", error.Message, StringComparison.Ordinal);
        Assert.Contains("Rename the union", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The happy path: a union that lists no type keeps those
    /// names, and so does a name the struct implements explicitly
    /// (<c>CompareTo</c>).</summary>
    [Theory]
    [InlineData("union Value {\n  Cash(Amount: Integer)\n  Empty\n}")]
    [InlineData("union Case {\n  Cash(Amount: Integer)\n  Empty\n}")]
    [InlineData("shape Card {\n  Number: Integer\n}\n\nunion CompareTo(Card) {\n  Cash(Amount: Integer)\n}")]
    public void AUnionThatEmitsNoSuchMember_KeepsTheName(string declaration)
    {
        var errors = Errors(declaration);
        Assert.True(errors.Count == 0, Render(errors));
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
    [InlineData("one beside an equal key", "union Held<T>(Map<String, T>, Map<String, Integer>)", 10)]
    [InlineData("one a level down", "union Deep<T>(List<List<T>>, List<List<Integer>>)", 10)]
    [InlineData("one parameter twice, one type twice", "union Same<T>(Map<T, T>, Map<Integer, Integer>)", 10)]
    [InlineData("two parameters made one", "union Swap<T, U>(Map<T, U>, Map<U, T>)", 10)]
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

            union Keyed<T>(Map<String, T>, Map<Integer, T>)

            union Tender(Card, Invoice) {
              Cash(Amount: Integer)
            }
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    /// <summary>
    /// A parameter written twice in one case stands for one type (#1241,
    /// D8): no instantiation makes <c>Map&lt;T, T&gt;</c> the type
    /// <c>Map&lt;Integer, String&gt;</c>, and no finite type makes
    /// <c>Map&lt;T, List&lt;T&gt;&gt;</c> and <c>Map&lt;List&lt;U&gt;, U&gt;</c>
    /// one (<c>T</c> would have to contain itself), so the cases are told
    /// apart and the union is accepted.
    /// </summary>
    [Theory]
    [InlineData("union Held<T>(Map<T, T>, Map<Integer, String>)")]
    [InlineData("union Nested<T>(List<Map<T, T>>, List<Map<String, List<T>>>)")]
    [InlineData("union Knot<T, U>(Map<T, List<T>>, Map<List<U>, U>)")]
    public void CasesNoInstantiationMakesOne_AreAccepted(string union)
    {
        var errors = Errors(union + "\n");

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
            source = source.ReplaceOnce("    Card c => c.Number\n", extraArm + "    Card c => c.Number\n");
        if (pattern == "Card")
            source = source.ReplaceOnce("    Card xs => 1\n", "");

        var reported = All(source).Where(d => d.Code == code).ToList();

        Assert.True(reported.Count == 1 && reported[0].Location.Line == line, Render(All(source)));
    }

    /// <summary>
    /// A case written with its type arguments over a subject that is no
    /// union with type cases names no case (<c>TRULIC2100</c>, the error
    /// path); over a subject that does not type, the subject's own error is
    /// the one reported, and the arm adds none.
    /// </summary>
    [Theory]
    [InlineData("n", "`List<Integer>` is no case of `Integer`")]
    [InlineData("missing", null)]
    public void ACaseWithTypeArguments_OverASubjectWithNoSuchCase_NamesNone(string subject, string? message)
    {
        var source = $$"""
            pure F(n: Integer): Integer {
              return match {{subject}} {
                List<Integer> xs => 1
                _ => 0
              };
            }
            """;

        var reported = All(source).Where(d => d.Code == DiagnosticCodes.UnknownVariantPattern).ToList();

        if (message is null)
        {
            Assert.True(reported.Count == 0, Render(All(source)));
            Assert.Contains(Errors(source), d => d.Message.Contains("missing", StringComparison.Ordinal));
        }
        else
            Assert.True(reported.Count == 1 && reported[0].Message.Contains(message, StringComparison.Ordinal), Render(All(source)));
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
        Assert.Equal("Pay", Table(result).TypeOf(let.Value)!.Type.Name);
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

    /// <summary>The traits and declarations of the subtype cells below: a
    /// shape, an entity and a generic shape that declare <c>Totalled</c>, a
    /// shape that declares nothing, and one that declares both traits.</summary>
    private const string Traits = """
        trait Totalled {
          Number: Integer
        }

        trait Named {
          Label: String
        }

        shape Card : Totalled {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        entity Account : Totalled {
          Id: Uuid
          Number: Integer
        }

        shape Box<T> : Totalled {
          Number: Integer
          Item: T
        }

        shape Badge : Named {
          Label: String
        }

        """;

    private const string Both = """
        shape Both : Totalled, Named {
          Number: Integer
          Label: String
        }

        """;

    /// <summary>
    /// A case that is a subtype of another case (#1241, D8b): a match reads
    /// the case by the type of the value held, and a card is also a
    /// <c>Totalled</c>, so <c>union Pay(Card, Totalled)</c> could not tell
    /// which case holds it. A shape or an entity beside a trait it declares,
    /// in either order and at any distance, an instantiation of a generic
    /// shape that declares it, and two traits one shape declares both of are
    /// refused at the second case.
    /// </summary>
    [Theory]
    [InlineData("union Pay(Card, Totalled)", "Totalled", "`Card` declares the trait `Totalled`")]
    [InlineData("union Pay(Totalled, Card)", "Card", "`Card` declares the trait `Totalled`")]
    [InlineData("union Pay(Totalled, Invoice, Card)", "Card", "`Card` declares the trait `Totalled`")]
    [InlineData("union Pay(Account, Totalled)", "Totalled", "`Account` declares the trait `Totalled`")]
    [InlineData("union Pay(Box<Integer>, Totalled)", "Totalled", "`Box<Integer>` declares the trait `Totalled`")]
    [InlineData("union Either(Totalled, Named)", "Named", "`Both` declares both `Totalled` and `Named`")]
    public void ACaseThatIsASubtypeOfAnotherCase_IsRefusedAtTheDeclaration(string union, string second, string reason)
    {
        var source = Traits + Both + union + "\n";
        var errors = Errors(source);

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UnionCaseOverlap, error.Code);
        Assert.Equal(LineOf(source, "union ") + 2, error.Location.Line);
        Assert.Equal(union.LastIndexOf(second, StringComparison.Ordinal) + 1, error.Location.Column);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A generic shape over the union's parameter that declares a trait,
    /// beside that trait, is refused by both rules: the boundary parser has
    /// no element parser for <c>T</c> (TRULIC2052 at the case, §3.5.3), and a
    /// value of any instantiation would fill both cases (TRULIC2166 at the
    /// trait).
    /// </summary>
    [Fact]
    public void AGenericShapeOverTheParameterBesideItsTrait_IsRefusedByBothRules()
    {
        const string union = "union Pay<T>(Box<T>, Totalled)";
        var source = Traits + Both + union + "\n";
        var line = LineOf(source, "union ") + 2;
        var errors = Errors(source);

        Assert.Equal(
            [
                $"{DiagnosticCodes.BoundaryParserUnsupportedType}@{line}:{union.IndexOf("Box<T>", StringComparison.Ordinal) + 1}",
                $"{DiagnosticCodes.UnionCaseOverlap}@{line}:{union.LastIndexOf("Totalled", StringComparison.Ordinal) + 1}",
            ],
            errors.Select(e => $"{e.Code}@{e.Location.Line}:{e.Location.Column}").Order(StringComparer.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("`Box<T>` declares the trait `Totalled`", StringComparison.Ordinal));
    }

    /// <summary>
    /// Cases with no subtype relation are accepted (#1241, D8b): a trait
    /// beside a shape that does not declare it, two traits no shape declares
    /// both of, a shape beside a trait it does not declare, an alias over a
    /// shape beside the shape's trait (the alias is a type of its own and
    /// declares nothing), and lists of a shape and of its trait (a container
    /// is invariant, so neither list is the other).
    /// </summary>
    [Fact]
    public void CasesWithNoSubtypeRelation_AreAccepted()
    {
        var errors = Errors(Traits + """
            type Gift: Card

            union Pay(Totalled, Invoice)

            union Either(Totalled, Named)

            union Mixed(Card, Named)

            union Wrapped(Gift, Totalled)

            union Hand(List<Card>, List<Totalled>)
            """);

        Assert.True(errors.Count == 0, Render(errors));
    }

    /// <summary>
    /// Two trait cases that a shape of another module declares both of
    /// (#1241, D8b). The rule reads every module of the compilation. A shape
    /// in a module the union's module imports is refused at the union; a
    /// shape in a module the union cannot see, one that imports it or one
    /// that does not, is refused at that shape, at the second trait it
    /// declares, naming the union.
    /// </summary>
    [Theory]
    [InlineData(true, "Test.Pay", 5, 24)]
    [InlineData(false, "Test.Later", 4, 24)]
    public void TwoTraitCasesAShapeElsewhereDeclaresBothOf_AreRefusedOnce(bool imported, string module, int line, int column)
    {
        var traits = """
            module Test.Traits

            trait Totalled {
              Number: Integer
            }

            trait Named {
              Label: String
            }
            """;
        var pay = (imported ? "module Test.Pay\n\nimport Test.Traits { Totalled, Named }\nimport Test.Later { Both }\n"
                            : "module Test.Pay\n\nimport Test.Traits { Totalled, Named }\n\n")
            + "union Either(Totalled, Named)\n";
        var later = "module Test.Later\n\nimport Test.Traits { Totalled, Named }\nshape Both : Totalled, Named {\n"
            + "  Number: Integer\n  Label: String\n}\n";

        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(traits), TrulicParser.Parse(pay), TrulicParser.Parse(later)]);
        var errors = result.ModuleDiagnostics
            .Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error
                        && d.Diagnostic.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UnionCaseOverlap, error.Diagnostic.Code);
        Assert.Equal(module, error.ModuleName);
        Assert.Equal((line, column), (error.Diagnostic.Location.Line, error.Diagnostic.Location.Column));
        Assert.Contains(imported ? "`Test.Later.Both` declares both" : "union `Test.Pay.Either`",
            error.Diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A case name spelled at an instantiation names the declared case it
    /// instantiates (#1241, D8): each parameter stands for one type wherever
    /// it occurs, and a spelling that does not parse as a type, or has
    /// another arity or text after it, names no case.
    /// </summary>
    [Theory]
    [InlineData("List<Integer>", 0, true)]
    [InlineData("List<List<Integer>>", 0, true)]
    [InlineData("Map<Integer, Integer>", 1, true)]
    [InlineData("Map<Integer, String>", 1, false)]
    [InlineData("Map<Integer>", 1, false)]
    [InlineData("Card", 2, true)]
    [InlineData("Card<Integer>", 2, false)]
    [InlineData("List<Integer", 0, false)]
    [InlineData("List<Integer>x", 0, false)]
    [InlineData("List<>", 0, false)]
    [InlineData("List<Integer,>", 0, false)]
    [InlineData("", 0, false)]
    public void ASpelledCaseName_NamesTheCaseItInstantiates(string spelled, int caseIndex, bool names)
    {
        var union = TrulicParser.Parse("""
            module Test.Spell

            shape Card {
              Number: Integer
            }

            union Held<T>(List<T>, Map<T, T>, Card)
            """).Declarations.OfType<UnionDecl>().Single();

        Assert.Equal(names, UnionCases.Spells(union.TypeCases[caseIndex], spelled, union.TypeParams));
    }

    /// <summary>The formatter keeps a union's type cases in its head, with
    /// no brace where it has no inline case (#1241, D8).</summary>
    [Theory]
    [InlineData("module Test.Fmt\n\nunion Pay(Card, List<Card>)\n")]
    [InlineData("module Test.Fmt\n\nunion Pay(Card) {\n    Cash(Amount: Integer)\n}\n")]
    public void AUnionWithTypeCases_FormatsAsItIsWritten(string source)
    {
        Assert.Equal(source, Trulic.Compiler.Formatting.Formatter.FormatOrThrow(source), StringComparer.Ordinal);
    }

    private static int LineOf(string source, string text) =>
        source[..source.IndexOf(text, StringComparison.Ordinal)].Count(c => c == '\n') + 1;
}
