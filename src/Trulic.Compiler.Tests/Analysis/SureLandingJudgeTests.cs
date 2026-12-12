using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The build's judge of a constant landing (<see cref="CoreJudge"/>) runs the alias's checks on the Core-IR evaluator,
/// over a program of the declared types alone. A value or a check it cannot run, such as a call of a function, gets no
/// answer, and the landing goes to the proof gate. <c>LandingSureFailureTests</c> holds the build's sure failures;
/// this class pins the judge's answer per form, and the constant a quick fix writes for an alias
/// (<see cref="SureLandingAnalyzer.AcceptedConstant"/>).
/// </summary>
public class SureLandingJudgeTests
{
    [Theory]
    [InlineData("0.0000000000000000000000000001 * 0.5", "0.00000000000000000000000000005")]
    [InlineData("79228162514264337593543950335.0 + 0.1", "79228162514264337593543950335.1")]
    [InlineData("0.1234567890123456789012345678901", "0.1234567890123456789012345678901")]
    public void FractionalConstants_RetainTheirExactArithmeticAndDigits(string expression, string expected)
    {
        var subject = Subject("Rational", "value == " + expected, expression);
        Assert.True(subject.Judge.TryConstant(subject.Value, subject.Module, out var constant));
        Assert.Equal(Trulic.Runtime.Rational.ParseExact(expected), constant);
        foreach (var accepted in new[] { true, false })
            Assert.Equal(accepted, Passes(Subject("Rational", "value " + (accepted ? "== " : "!= ") + expected, expression)));
    }

    private const string SureFailure = "TRULIC2173";

    private sealed record Judged(CoreJudge Judge, ModuleDecl Module, TypeAliasDecl Alias, AstNode Value, ModuleAnalysis Analysis);

    /// <summary>A module with the alias <c>Subject</c> over <paramref name="baseType"/>, checked by
    /// <paramref name="check"/>, and a function that returns <paramref name="value"/> as the base.</summary>
    private static Judged Subject(string baseType, string check, string value = "0")
    {
        var module = TrulicParser.Parse($$"""
            module Judge.Test

            type Subject: {{baseType}}
              check {{check}} rejects Bad("bad")

            pure Minus(n: Integer): Integer
            {
              return 0 - n;
            }

            pure C(): {{baseType}}
            {
              return {{value}};
            }
            """);
        var analysis = ModuleAnalysis.Build(module);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "C");
        var returned = function.Body!.TrailingExpr ?? ((ReturnStatement)function.Body.Statements.Single()).Value;
        return new(CoreJudge.For(analysis), module, module.Declarations.OfType<TypeAliasDecl>().Single(), returned!, analysis);
    }

    /// <summary>Whether the constant passes every check (true), fails one (false), or the judge gives no answer (null).</summary>
    private static bool? Passes(Judged subject) =>
        subject.Judge.Alias(subject.Alias, subject.Value, subject.Module) is { } judgement ? judgement.Failed is null : null;

    /// <summary>
    /// The first candidate each base gives that every check accepts: the base's
    /// zero, one and minus one, then each number a check names and its
    /// neighbours, then for a <c>String</c> each text a check names and a run
    /// of letters as long as each number a check names.
    /// </summary>
    [Theory]
    [InlineData("Integer", "value > 0", "1")]
    [InlineData("Integer", "value >= 10 && value <= 20", "10")]
    [InlineData("Integer", "value > 10", "11")]
    [InlineData("Integer", "value < -5", "-6")]
    [InlineData("Integer", "value >= 1_000", "1000")]
    [InlineData("Integer", "value != 0 && value != 1 && value != -1", "2")]
    [InlineData("Integer", "value / 2 == 1", "2")]
    [InlineData("Decimal", "value >= 0.5 && value <= 0.75", "0.5")]
    [InlineData("Decimal", "value > 2.0", "2.01")]
    [InlineData("Decimal", "value > 2", "2.01")]
    [InlineData("Decimal", "value < -1.5", "-1.51")]
    [InlineData("Boolean", "value", "true")]
    [InlineData("Boolean", "!value", "false")]
    [InlineData("Boolean", "value == true || value != true", "false")]
    [InlineData("String", "value.Length >= 3", "\"aaa\"")]
    [InlineData("String", "value.Length == 2 || value.Length == 5", "\"aa\"")]
    [InlineData("String", "value.startsWith(\"ab\")", "\"ab\"")]
    [InlineData("String", "value.endsWith(\"z\")", "\"z\"")]
    [InlineData("String", "value.contains(\"@\")", "\"@\"")]
    [InlineData("String", "value == \"draft\"", "\"draft\"")]
    // A text with an escape is not copied; the run of letters is.
    [InlineData("String", "value.startsWith(\"x\\ty\") || value.Length == 1", "\"a\"")]
    [InlineData("String", "value != \"\" && value.Length <= 3", "\"aaa\"")]
    public void AnAcceptedConstant_IsTheFirstCandidateEveryCheckAccepts(string baseType, string check, string expected)
    {
        var subject = Subject(baseType, check);
        Assert.Equal(expected, SureLandingAnalyzer.AcceptedConstant(subject.Alias, subject.Analysis));
    }

    [Theory]
    // No candidate passes.
    [InlineData("Decimal", "value / 2.0 > 100.0")]
    // A length over 64 is no run the fix writes.
    [InlineData("String", "value.Length > 100")]
    // A check that calls a function gets no answer.
    [InlineData("Integer", "Minus(value) > 0")]
    // A base with no candidates.
    [InlineData("Date", "value > value")]
    // A number too large for the host: no candidate comes from it.
    [InlineData("Integer", "value > 99999999999999999999")]
    [InlineData("Decimal", "value > 99999999999999999999999999999999.0")]
    // A length that is no whole number gives no run.
    [InlineData("String", "value.Length == 2.5")]
    public void NoAcceptedConstant_WhereTheJudgeFindsNone(string baseType, string check)
    {
        var subject = Subject(baseType, check);
        Assert.Null(SureLandingAnalyzer.AcceptedConstant(subject.Alias, subject.Analysis));
    }

    /// <summary>
    /// The judge's three answers on one constant: it passes (true), it fails
    /// (false), or it gives no answer (null). An answer tells the gate it owes
    /// no proof.
    /// </summary>
    [Theory]
    [InlineData("Integer", "value >= 0", "5", true)]
    [InlineData("Integer", "value >= 0", "-5", false)]
    [InlineData("Integer", "value >= 0", "2 * -3", false)]
    [InlineData("Integer", "value >= 0", "1 - 5", false)]
    [InlineData("Integer", "value >= 0", "1 + 5", true)]
    [InlineData("Integer", "value >= 0 && value <= 10", "11", false)]
    [InlineData("Integer", "value < 0 || value > 10", "5", false)]
    [InlineData("Integer", "value < 0 || value > 10", "-1", true)]
    [InlineData("Integer", "!(value < 0)", "-1", false)]
    [InlineData("Integer", "(value > 0) == true", "1", true)]
    [InlineData("Integer", "(value > 0) != true", "1", false)]
    [InlineData("Integer", "value == 3", "3", true)]
    [InlineData("Integer", "value != 3", "3", false)]
    [InlineData("Integer", "value < 3", "3", false)]
    [InlineData("Integer", "value <= 3", "3", true)]
    [InlineData("Integer", "value > 3", "3", false)]
    [InlineData("Integer", "value < 1.5", "1", true)]
    [InlineData("Integer", "value / 2 == 2", "4", true)]
    [InlineData("Integer", "value / 2 == 0 || value > 0", "4", true)]
    [InlineData("Decimal", "value >= 0.0 && value <= 1.0", "0.5 + 0.75", false)]
    [InlineData("Decimal", "value >= 0.0 && value <= 1.0", "0.5 * 2", true)]
    [InlineData("Decimal", "value >= 0.0 && value <= 1.0", "0.5 - 1", false)]
    [InlineData("Decimal", "value >= 0.0", "-0.5", false)]
    [InlineData("Decimal", "value <= 1.0", "2", false)]
    [InlineData("Decimal", "value + 1 == 2.0", "1", true)]
    [InlineData("Boolean", "value", "false", false)]
    [InlineData("String", "value == \"x\"", "\"x\"", true)]
    [InlineData("String", "value.contains(\"@\")", "\"ab\"", false)]
    public void AConstantTheJudgeRuns_PassesOrFails(string baseType, string check, string constant, bool passes) =>
        Assert.Equal(passes, Passes(Subject(baseType, check, constant)));

    [Theory]
    // An overflow the host would throw on is no constant.
    [InlineData("Integer", "value >= 0", "9223372036854775807 + 1")]
    [InlineData("Integer", "value >= 0", "-(0 - 9223372036854775807 - 1)")]
    // A call over constants is the gate's.
    [InlineData("Integer", "value >= 0", "Minus(5)")]
    // A check that calls a function leaves the landing to the gate.
    [InlineData("Integer", "Minus(value) < 0", "4")]
    [InlineData("Integer", "value > 0 && Minus(value) < 0", "4")]
    public void AConstantTheJudgeCannotRun_IsLeftToTheGate(string baseType, string check, string constant) =>
        Assert.Null(Passes(Subject(baseType, check, constant)));

    [Fact]
    public void ADeclaredRejection_IsSpelledByItsOwner()
    {
        // A check that names a declared error member is spelled `Owner.Member`
        // in the message and in the remedy, not under the alias's name.
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Judge.Owner

            error MoneyError {
              Negative
            }

            type Money: Decimal
              check value >= 0.0 rejects MoneyError.Negative

            pure Refund(): Decimal
              verify "rows" { () rejects MoneyError.Negative }
            {
              let m: Money = -2.50;
              return m.Value;
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == SureFailure);
        Assert.Equal(
            "-2.5 is not a valid Money: it fails `value >= 0.0` (MoneyError.Negative). "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            error.Message);
        Assert.Equal(
            "write `reject MoneyError.Negative` where the code means to reject, or land a value the check accepts.",
            error.Help);
    }

    [Fact]
    public void AWholeConstantAtADecimalAlias_IsJudgedAsTheHostsDecimal()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Judge.Widen

            type Rate: Decimal
              check value <= 1.0 rejects OutOfRange("a rate is a share")

            pure Whole(): Decimal
              verify "rows" { () rejects Rate.OutOfRange }
            {
              let r: Rate = 2;
              return r.Value;
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == SureFailure);
        Assert.StartsWith("2 is not a valid Rate: it fails `value <= 1.0` (Rate.OutOfRange).", error.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[1000]")]
    [InlineData("List.Repeat(1000, 2)")]
    public void AListElementTheComparisonConverts_IsNoLanding(string list)
    {
        // As for `Some(1000)` (LandingSureFailureTests): the element takes the
        // other operand's type, and the conversion is not judged again here.
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Judge.Lists

            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Same(n: List<Small>): Boolean
              verify "rows" { ([]) == false }
            {
              return n == {{list}};
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == SureFailure);
    }

    [Fact]
    public void AConstantInALambda_IsJudged()
    {
        // A lambda's body runs on every element: a constant that fails there
        // fails on every run.
        IReadOnlyList<Diagnostic> diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Judge.Lambda

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Wires(xs: List<Integer>): List<WireId>
              verify "rows" { ([]) == [] }
            {
              return xs.map(x => WireId(-3));
            }
            """)]).Diagnostics;

        Assert.StartsWith("-3 is not a valid WireId", Assert.Single(diagnostics, d => d.Code == SureFailure).Message,
            System.StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> SureFailures(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Code == SureFailure).ToList();

    [Fact]
    public void ACheckThatDivides_IsJudgedAsTheRuntimeRunsIt()
    {
        var error = Assert.Single(SureFailures("""
            module Judge.Divide

            type Pair: Integer
              check value / 2 >= 1 rejects TooSmall("a pair holds two")

            pure One(): Integer
              verify "rows" { () rejects Pair.TooSmall }
            {
              let p: Pair = 1;
              return p.Value;
            }
            """));
        Assert.StartsWith("1 is not a valid Pair: it fails `value / 2 >= 1` (Pair.TooSmall).", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AConstantThatFailsItsAliasBase_NamesTheBase()
    {
        // The host lands the value in each alias of the path, the innermost first.
        var error = Assert.Single(SureFailures("""
            module Judge.Chain

            type Positive: Integer
              check value > 0 rejects NotPositive("positive")

            type Small: Positive
              check value < 10 rejects TooBig("small")

            pure Low(): Integer
              verify "rows" { () rejects Positive.NotPositive }
            {
              let s: Small = -1;
              return s.Value.Value;
            }
            """));
        Assert.StartsWith("-1 is not a valid Positive: it fails `value > 0` (Positive.NotPositive).", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnExampleThatReadsAnotherExample_IsJudged()
    {
        var error = Assert.Single(SureFailures("""
            module Judge.Examples

            shape Account {
              Balance: Integer
              Limit: Integer

              check Balance <= Limit rejects OverLimit

              example Over {
                Balance: Account.Base.Limit + 1
                Limit: 10
              }

              example Base {
                Balance: 0
                Limit: 10
              }
            }
            """));
        Assert.StartsWith("example `Over` is not a valid Account: it fails `Balance <= Limit` (Account.OverLimit).", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AListWithAnItemThatIsNoConstant_IsLeftToTheGate()
    {
        // `[n]` has one item whatever `n` is, but a list with an unknown item is no constant.
        Assert.Empty(SureFailures("""
            module Judge.PartList

            type Two: List<Integer>
              check value.Length >= 2 rejects Short("two items")

            pure Wrap(n: Integer): Two
              rejects Two.Short
              verify "rows" { (1) rejects Two.Short }
            {
              return [n];
            }
            """));
    }

    /// <summary>A value lands as the slot gives it: a value of a base alias, a whole number in a decimal list, a
    /// union case, a literal the slot types as the alias, a record with one field that is no constant, and a generic
    /// record. Each failing value is a sure failure; the passing twin is decided too, so the gate owes it no proof.</summary>
    [Theory]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        type AtLeast100: Positive
          check value >= 100 rejects Low("at least 100")
        pure F(): Integer
        {
          let v: AtLeast100 = Positive(5);
          return 0;
        }
        """, "`Positive(5)` is not a valid AtLeast100: it fails `value >= 100`")]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        shape Account {
          Balance: Positive
          Limit: Integer
          check Balance >= Limit rejects OverLimit
        }
        pure F(): Account
        {
          return Account { Balance: Positive(1), Limit: 100 };
        }
        """, "`Account { Balance: Positive(1), Limit: 100 }` is not a valid Account: it fails `Balance >= Limit`")]
    [InlineData("""
        shape Holder {
          Items: List<Integer>
          example One {
            Items: [1]
          }
        }
        shape Account {
          Items: List<Decimal>
          check !Items.contains(1.0) rejects HasOne
        }
        pure F(): Account
        {
          return Account { Items: Holder.One.Items };
        }
        """, "`Account { Items: Holder.One.Items }` is not a valid Account: it fails `!Items.contains(1.0)`")]
    [InlineData("""
        type NonEmpty: List<Integer>
          check value.Length >= 1 rejects Empty("not empty")
        pure F(flag: Boolean): NonEmpty
          rejects NonEmpty.Empty
        {
          if (flag) { return [1]; }
          return [];
        }
        """, "`[]` is not a valid NonEmpty: it fails `value.Length >= 1`")]
    [InlineData("""
        type Present: Option<Integer>
          check value != None rejects Missing("present")
        pure F(flag: Boolean): Present
          rejects Present.Missing
        {
          if (flag) { return Some(1); }
          return None;
        }
        """, "`None` is not a valid Present: it fails `value != None`")]
    [InlineData("""
        shape Order {
          Amount: Integer
          Note: String
          check Amount > 0 rejects NonPositive
        }
        pure F(note: String): Order
          rejects Order.NonPositive
        {
          return Order { Amount: -5, Note: note };
        }
        """, "`Order { Amount: -5, Note: note }` is not a valid Order: it fails `Amount > 0`")]
    [InlineData("""
        union Val(Integer, String)
        shape Box {
          U: Val
          check U != Val.Integer(5) rejects Five
        }
        pure F(): Box
        {
          return Box { U: 5 };
        }
        """, "`Box { U: 5 }` is not a valid Box: it fails `U != Val.Integer(5)`")]
    [InlineData("""
        shape Box<T> {
          Item: T
          Count: Integer
          check Count >= 2 rejects TooSmall
        }
        pure F(): Box<String>
        {
          return Box<String> { Item: "a", Count: 1 };
        }
        """, "`Box<String> { Item: \"a\", Count: 1 }` is not a valid Box: it fails `Count >= 2`")]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        union Val(Positive, String)
        pure F(): Val
          rejects Positive.NotPositive
        {
          return -5;
        }
        """, "-5 is not a valid Positive: it fails `value > 0`")]
    [InlineData("""
        type NonEmpty: String
          check value.Length >= 1 rejects Empty("not empty")
        union Val(NonEmpty, Integer)
        pure F(): Val
          rejects NonEmpty.Empty
        {
          return "";
        }
        """, "\"\" is not a valid NonEmpty: it fails `value.Length >= 1`")]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        type PosList: List<Positive>
          check value.Length >= 2 rejects Short("at least two")
        shape Holder {
          Items: List<Integer>
          example One { Items: [1] }
        }
        pure F(): PosList
          rejects PosList.Short
        {
          return Holder.One.Items;
        }
        """, "`Holder.One.Items` is not a valid PosList: it fails `value.Length >= 2`")]
    [InlineData("""
        type Decimals: List<Decimal>
          check value.contains(1.0) rejects MissingOne("must contain one")
        shape Holder {
          Items: List<Integer>
          example Two { Items: [2] }
        }
        pure F(): Decimals
          rejects Decimals.MissingOne
        {
          return Holder.Two.Items;
        }
        """, "`Holder.Two.Items` is not a valid Decimals: it fails `value.contains(1.0)`")]
    [InlineData("""
        type MaybeDecimal: Option<Decimal>
          check value == Some(1.0) rejects Missing("must hold one")
        shape Holder {
          Maybe: Option<Integer>
          example Two { Maybe: Some(2) }
        }
        pure F(): MaybeDecimal
          rejects MaybeDecimal.Missing
        {
          return Holder.Two.Maybe;
        }
        """, "`Holder.Two.Maybe` is not a valid MaybeDecimal: it fails `value == Some(1.0)`")]
    public void AValueLandsAsItsSlotGivesIt(string declarations, string failure)
    {
        var error = Assert.Single(SureFailures("module Judge.Slots\n\n" + declarations));
        Assert.StartsWith(failure, error.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        type Small: Positive
          check value < 100 rejects Big("small")
        pure F(): Small
        {
          return Positive(5);
        }
        """)]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        shape Account {
          Balance: Positive
          Limit: Integer
          check Balance <= Limit rejects OverLimit
        }
        pure F(): Account
        {
          return Account { Balance: Positive(5), Limit: 100 };
        }
        """)]
    [InlineData("""
        type Short: List<Integer>
          check value.Length <= 2 rejects Long("short")
        pure F(): Short
        {
          return [];
        }
        """)]
    [InlineData("""
        type AnyOpt: Option<Integer>
          check value == None || value == Some(1) rejects Other("none or one")
        pure F(): AnyOpt
        {
          return None;
        }
        """)]
    [InlineData("""
        shape Box<T> {
          Item: T
          Count: Integer
          check Count >= 2 rejects TooSmall
        }
        pure F(): Box<String>
        {
          return Box<String> { Item: "a", Count: 4 };
        }
        """)]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        union Val(Positive, String)
        pure F(): Val
        {
          return 5;
        }
        """)]
    [InlineData("""
        type Positive: Integer
          check value > 0 rejects NotPositive("positive")
        type PosList: List<Positive>
          check value.Length >= 2 rejects Short("at least two")
        shape Holder {
          Items: List<Integer>
          example Two { Items: [1, 2] }
        }
        pure F(): PosList
        {
          return Holder.Two.Items;
        }
        """)]
    [InlineData("""
        type Decimals: List<Decimal>
          check value.contains(1.0) rejects MissingOne("must contain one")
        shape Holder {
          Items: List<Integer>
          example One { Items: [1] }
        }
        pure F(): Decimals
        {
          return Holder.One.Items;
        }
        """)]
    [InlineData("""
        type MaybeDecimal: Option<Decimal>
          check value == Some(1.0) rejects Missing("must hold one")
        shape Holder {
          Maybe: Option<Integer>
          example One { Maybe: Some(1) }
        }
        pure F(): MaybeDecimal
        {
          return Holder.One.Maybe;
        }
        """)]
    public void APassingValue_IsDecided(string declarations)
    {
        var module = TrulicParser.Parse("module Judge.Passes\n\n" + declarations);
        var analysis = ModuleAnalysis.Build(module);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Code == SureFailure));
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var returned = ((ReturnStatement)function.Body!.Statements.Single()).Value!;
        var type = function.ReturnType.Name switch
        {
            _ when module.Declarations.OfType<UnionDecl>().Any() => CheckedType.Of(module.Declarations.OfType<TypeAliasDecl>().First()),
            var name when module.Declarations.OfType<TypeAliasDecl>().FirstOrDefault(a => a.Name == name) is { } alias => CheckedType.Of(alias),
            var name => CheckedType.OfRecord(module.Declarations.Single(d => d is ShapeDecl shape && shape.Name == name))!,
        };
        Assert.True(SureLandingAnalyzer.Decides(returned, type, module, analysis));
    }
}
