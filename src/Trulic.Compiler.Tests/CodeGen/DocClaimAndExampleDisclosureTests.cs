using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>A number that a claim or a row compares with a protected value states that value. <c>8193761</c> is the
/// protected number in each source and must not reach a page. <c>5551212</c> stands in the same place beside a public
/// value and must stay.</summary>
public class DocClaimAndExampleDisclosureTests
{
    private const string Declarations = """
        module Vault
        tag Secret redacts
        @Secret
        const Pin: Integer = 8193761
        const Plain: Integer = 5551212
        shape Box {
            Value: Integer
            Name: String
            example Closed { Value: Pin, Name: "box" }
            example Open { Value: Plain, Name: "open" }
        }
        shape Pair {
            First: Box
            Second: Box
            example Mixed { First: Box.Closed, Second: Box.Open }
        }
        shape Shelf {
            Codes: List<Integer>
            example Two { Codes: [1, 2] }
        }
        shape Note {
            Box: Box
            Match: Boolean
            example Hit { Box: Box.Closed, Match: Pin == 8193761 }
            example Miss { Box: Box.Open, Match: Plain == 5551212 }
            example Called { Box: Box.Closed, Match: Equal(Pin, 8193761) }
            example Listed { Box: Box.Closed, Match: [8193761].contains(Pin) }
            example Mapped { Box: Box.Closed, Match: Map<Integer, Integer> { 8193761: Pin }.containsKey(Pin) }
            example Matched { Box: Box.Closed, Match: match Pin { 8193761 => true, _ => false } }
        }
        shape Card {
            @Secret Number: Integer
            Limit: Integer
        }
        const Mine: Card = Card { Number: 1, Limit: Pin }
        const Yours: Card = Card { Number: 1, Limit: Plain }
        union Order {
            Draft
            Paid(Total: Integer)
            transitions {
                init Draft
                Pay(cents: Integer): Draft => Paid(cents)
                {ORDER}
            }
        }
        union Status { Open, Closed }
        entity Sale {
            Id: Integer
            Total: Integer
            Status: Status
            example Big { Id: 1, Total: Pin, Status: Status.Open }
            example Small { Id: 1, Total: Plain, Status: Status.Open }
            transitions on Status {
                init Open
                Close: Open => Closed
                {SALE}
            }
        }
        pure Equal(a: Integer, b: Integer): Boolean {
            return a == b
            verify "plain" { (1, 1) == true }
        }
        pure Not(b: Boolean): Boolean {
            return !b
            verify "plain" { (true) == false }
            {NOT}
        }
        pure Same(n: Integer): Integer {
            return n
            verify "plain" { (1) == 1 }
            {SAME}
        }
        pure Content(box: Box): Integer {
            return box.Value
            verify "plain" { (Box { Value: 1, Name: "a" }) == 1 }
            {CONTENT}
        }
        pure Unlocks(code: @Secret Integer): Boolean {
            return code > 5
            verify "plain" { (6) == true }
            {UNLOCKS}
        }
        pure LimitOf(card: Card): Integer {
            return card.Limit
            verify "plain" { (Card { Number: 1, Limit: 2 }) == 2 }
            {LIMITOF}
        }

        """;

    private static string Build(string place, string block) => Page(
        new[] { "ORDER", "SALE", "SAME", "NOT", "CONTENT", "UNLOCKS", "LIMITOF" }
            .Aggregate(Declarations, (text, name) => text.Replace("{" + name + "}", name == place ? block : "")));

    private static string Page(string source)
    {
        var parsed = TrulicParser.Parse(source);
        Assert.Empty(SemanticAnalyzer.Analyze([parsed]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message));
        var system = DocSystemBuilder.Build([parsed]).System;
        return DocumentationMarkdownEmitter.Emit(system, Assert.Single(system.Modules)) + DocumentationJsonEmitter.Emit(system);
    }

    [Theory]
    [InlineData("SAME", "n: Integer", "n == 8193761 && n == Pin", "(n) == n", null)]
    [InlineData("SAME", "n: Integer", "n > 0 && (n == Pin || n == 8193761)", "(n) == n", null)]
    [InlineData("SAME", "n: Integer", "n == 8193761", "(n) == Pin", null)]
    [InlineData("SAME", "n: Integer", "n == 5551212", "(n) == Plain", "n == 5551212")]
    [InlineData("SAME", "n: Integer", "n == Yours.Limit", "(n) == 5551212", "n == Yours.Limit")]
    [InlineData("SAME", "n: Integer", "n == (Pair.Mixed.Second).Value", "(n) == 5551212", "n == Pair.Mixed.Second.Value")]
    [InlineData("SAME", "n: Integer", "n == 5551212 && n == Plain", "(n) == n", "n == 5551212 && n == Plain")]
    [InlineData("UNLOCKS", "p: Integer", "p > 8193761", "(p) == true", null)]
    [InlineData("UNLOCKS", "code", "code > 8193761", "(code) == true", null)]
    [InlineData("LIMITOF", "card: Card", "card.Number == 8193761", "(card) == card.Limit", null)]
    [InlineData("LIMITOF", "n: Integer", "n == 8193761", "(Card { Number: n, Limit: 1 }) == 1", null)]
    [InlineData("LIMITOF", "card: Card", "card.Limit == 5551212", "(card) == 5551212", "card.Limit == 5551212")]
    [InlineData("ORDER", "cents: Integer", "cents == 8193761 && cents == Pin", "Pay(Order.Draft, cents) == Order.Paid(cents)", null)]
    [InlineData("ORDER", "cents: Integer", "cents == 5551212", "Pay(Order.Draft, cents) == Order.Paid(cents)", "cents == 5551212")]
    public void TheFilterOfAClaim(string place, string binding, string filter, string row, string? shown)
    {
        var text = Build(place, $"verify \"claim\" forall ({binding}) where {filter} {{ {row} }}");
        Assert.Contains($"`forall ({binding}) where {shown ?? "[redacted]"}`", text, StringComparison.Ordinal);
        Assert.DoesNotContain("8193761", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CONTENT", "(Box.Closed) == 8193761", "`Box.Closed` == [redacted]")]
    [InlineData("CONTENT", "(Box.Open) == 5551212", "`Box.Open` == 5551212")]
    [InlineData("SAME", "(Box.Closed.Value) == 8193761", "`Box.Closed.Value` == [redacted]")]
    [InlineData("SAME", "(Pair.Mixed.First.Value) == 8193761", "`Pair.Mixed.First.Value` == [redacted]")]
    [InlineData("SAME", "(Pair.Mixed.Second.Value) == 5551212", "`Pair.Mixed.Second.Value` == 5551212")]
    [InlineData("SAME", "(8193761) == Pin", "`[redacted]` == Pin")]
    [InlineData("SAME", "(8193761) == Box.Closed.Value", "`[redacted]` == Box.Closed.Value")]
    [InlineData("SAME", "(5551212) == Box.Open.Value", "`5551212` == Box.Open.Value")]
    [InlineData("CONTENT", "(Box { Value: 8193761, Name: \"x\" }) == Pin", "`Box { Value: [redacted], Name: [redacted] }` == Pin")]
    [InlineData("SAME", "((Box.Closed).Value) == 8193761", "== [redacted]")]
    [InlineData("SAME", "((Pair.Mixed.Second).Value) == 5551212", "== 5551212")]
    [InlineData("SAME", "(Note.Hit.Box.Value) == 8193761", "`Note.Hit.Box.Value` == [redacted]")]
    [InlineData("SAME", "(Mine.Limit) == 8193761", "`Mine.Limit` == [redacted]")]
    [InlineData("SAME", "(Yours.Limit) == 5551212", "`Yours.Limit` == 5551212")]
    [InlineData("SAME", "(5551212) == Yours.Limit", "`5551212` == Yours.Limit")]
    [InlineData("SAME", "(5551212) == (Pair.Mixed.Second).Value", "`5551212` == Pair.Mixed.Second.Value")]
    [InlineData("SAME", "(Pin - 8193760) == 1", "`Pin - [redacted]` == [redacted]")]
    [InlineData("SAME", "(Plain - 5551212) == 0", "`Plain - 5551212` == 0")]
    [InlineData("NOT", "(Pin == 8193761) == false", "`Pin == [redacted]` == [redacted]")]
    [InlineData("NOT", "(Plain == 5551212) == false", "`Plain == 5551212` == false")]
    [InlineData("NOT", "(false) == (Pin == 8193761)", "`[redacted]` == Pin == [redacted]")]
    [InlineData("NOT", "([8193761].any(x => x == Pin)) == false", "`[redacted].any(x => [redacted] == Pin)` == [redacted]")]
    [InlineData("NOT", "(Equal(Pin, 8193761)) == false", "`Equal(Pin, [redacted])` == [redacted]")]
    [InlineData("NOT", "(Equal(Plain, 5551212)) == false", "`Equal(Plain, 5551212)` == false")]
    [InlineData("NOT", "(Map<Integer, Integer> { 5551212: Plain }.containsKey(Plain)) == false", "Map<Integer, Integer> { 5551212: Plain }.containsKey(Plain)")]
    [InlineData("NOT", "((Shelf.Two with { Codes[8193761 - 8193760]: Pin }) == Shelf.Two) == true", "with { Codes[[redacted]]: Pin }")]
    [InlineData("NOT", "((Shelf.Two with { Codes[5551212 - 5551211]: Plain }) == Shelf.Two) == true", "`(Shelf.Two with { Codes[5551212 - 5551211]: Plain }) == Shelf.Two` == true")]
    [InlineData("SALE", "Close(Sale.Big) is { Total: > Pin - 1 && < 8193762 }", "`Close(Sale.Big)` is { [redacted] }")]
    [InlineData("SALE", "Close(Sale.Small) is { Total: > 5551211, Id: 1 }", "`Close(Sale.Small)` is { Total > 5551211, Id: 1 }")]
    [InlineData("ORDER", "Pay(Order.Draft, 8193761) == Order.Paid(Pin)", "`Pay(Order.Draft, [redacted])` == Order.Paid(Pin)")]
    [InlineData("ORDER", "Pay(Order.Draft, 5551212) == Order.Paid(Plain)", "`Pay(Order.Draft, 5551212)` == Order.Paid(Plain)")]
    [InlineData("SALE", "Close(Sale.Big) is { Total: 8193761 }", "`Close(Sale.Big)` is { Total: [redacted] }")]
    [InlineData("SALE", "Close(Sale.Small) is { Total: 5551212 }", "`Close(Sale.Small)` is { Total: 5551212 }")]
    public void ARowThatReadsANamedValue(string place, string row, string shown)
    {
        var text = Build(place, $"verify \"row\" {{ {row} }}");
        Assert.Contains(shown, text, StringComparison.Ordinal);
        Assert.DoesNotContain("8193761", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SAME", "n: Integer) where n == Pin", "(n) == 8193761", "`n` == [redacted]")]
    [InlineData("SAME", "n: Integer) where n == Plain", "(n) == 5551212", "`n` == 5551212")]
    [InlineData("SAME", "n: Integer) where !(n != Pin)", "(n) == 8193761", "`n` == [redacted]")]
    [InlineData("SAME", "n: Integer) where n == Pin || Pin == n", "(n) == 8193761", "`n` == [redacted]")]
    [InlineData("SAME", "n: Integer) where n >= Pin && n <= Pin", "(n) == 8193761", "`n` == [redacted]")]
    [InlineData("SAME", "n: Integer) where n >= Plain && n <= Plain", "(n) == 5551212", "`n` == 5551212")]
    [InlineData("SAME", "n: Integer) where n >= Pin", "assert it(n) >= 8193761", "law [redacted]")]
    [InlineData("NOT", "n: Integer) where n == Pin", "(n == 8193761) == false", "`n == [redacted]` == [redacted]")]
    [InlineData("NOT", "n: Integer) where n == Pin", "(Equal(n, 8193761)) == false", "`Equal(n, [redacted])` == [redacted]")]
    [InlineData("SAME", "n: Integer, m: Integer) where n == m && m - Pin == 0", "(n) == 8193761", "`n` == [redacted]")]
    [InlineData("CONTENT", "box: Box) where box.Value == Pin", "(box) == 8193761", "`box` == [redacted]")]
    [InlineData("SAME", "n: Integer)", "assert it(n) == 8193761 || n != Pin", "law [redacted]")]
    [InlineData("SAME", "n: Integer)", "assert it(n) == 5551212 || n != Plain", "law `it(n) == 5551212 || n != Plain`")]
    [InlineData("UNLOCKS", "p: Integer)", "assert it(p) == (p > 5) || p == 8193761", "law [redacted]")]
    [InlineData("LIMITOF", "card: Card)", "assert it(card) == card.Limit || card.Number != 8193761", "law [redacted]")]
    [InlineData("ORDER", "cents: Integer) where cents == Pin", "Pay(Order.Draft, cents) == Order.Paid(8193761)", "`Pay(Order.Draft, cents)` == Order.Paid([redacted])")]
    [InlineData("ORDER", "cents: Integer) where cents == Plain", "Pay(Order.Draft, cents) == Order.Paid(5551212)", "`Pay(Order.Draft, cents)` == Order.Paid(5551212)")]
    public void AnAssertionOfAClaim(string place, string scope, string assertion, string shown)
    {
        var text = Build(place, $"verify \"claim\" forall ({scope} {{ {assertion} }}");
        Assert.Contains(shown, text, StringComparison.Ordinal);
        Assert.DoesNotContain("8193761", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACalculationInANamedExample()
    {
        var text = Build("", "");
        foreach (var shown in new[]
        {
            "Match: Pin == [redacted]", "Match: Equal(Pin, [redacted])", "Match: [redacted].contains(Pin)",
            "Match: Map<Integer, Integer> { [redacted]: Pin }.containsKey(Pin)",
            "Match: [redacted]\n", "Match: Plain == 5551212",
        })
            Assert.Contains(shown, text, StringComparison.Ordinal);
        Assert.DoesNotContain("8193761", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pay(cents: Integer): Draft => Paid", "Pay(code: @Secret String): Draft => Paid")]
    [InlineData("Pay(code: @Secret String): Draft => Paid", "Pay(cents: Integer): Draft => Paid")]
    public void ARowHidesTheInputOfTheOverloadItCalls(string first, string second)
    {
        var text = Page($$"""
            module Vault
            tag Secret redacts
            union Order {
                Draft
                Paid
                transitions {
                    init Draft
                    {{first}}
                    {{second}}
                    verify "pay" {
                        Pay(Order.Draft, "8193761") == Order.Paid
                        Pay(Order.Draft, 5551212) == Order.Paid
                    }
                }
            }
            """);
        Assert.Contains("`Pay(Order.Draft, [redacted])` == Order.Paid", text, StringComparison.Ordinal);
        Assert.Contains("`Pay(Order.Draft, 5551212)` == Order.Paid", text, StringComparison.Ordinal);
        Assert.DoesNotContain("8193761", text, StringComparison.Ordinal);
    }
}
