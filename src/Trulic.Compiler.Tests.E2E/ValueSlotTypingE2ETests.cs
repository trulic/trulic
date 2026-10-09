using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Four positions where a value takes the type of the slot it fills (#1035):
/// a decision-table row's result at a return slot (#888), a negative literal
/// at the exact minimum of a signed width (#676), the list seed of a
/// <c>fold</c> (#784), and a <c>map</c> callback that gives a whole-number
/// constant (#1075). A legal cell compiles and its rows pass; a refused cell
/// pins the one Trulic diagnostic, so the host never arbitrates.
/// </summary>
public class ValueSlotTypingE2ETests
{
    private static void AssertRowsPass(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    private static void AssertRefused(string source, string code, string? messagePart = null)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Code == code);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        if (messagePart is not null)
            Assert.Contains(messagePart, refusal.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- #888

    /// <summary>The two spellings of one program agree: a wide row result at a
    /// narrow return is refused in a <c>table</c> as it is in a <c>match</c>.</summary>
    [Theory]
    [InlineData("table (s) {\n    (Ready(b)) => b\n    (_) => 0\n  }")]
    [InlineData("match s {\n    Ready(b) => b\n    Idle => 0\n  }")]
    public void AWideRowResultAtANarrowReturn_IsRefusedInBothSpellings(string value)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.RowSlot
            union Signal {
              Idle
              Ready(Amount: Int64)
            }
            pure Rate(s: Signal): Int32
              verify "ready" { (Signal.Ready(2)) == 2 }
              verify "idle" { (Signal.Idle) == 0 }
            {
              return {{value}};
            }
            """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Contains(DiagnosticCodes.ScalarSlotTypeMismatch, outcome.DiagnosticCodes);
    }

    /// <summary>A plain wide parameter in a row is the same slot: the rule
    /// reads the position, not the binder.</summary>
    [Fact]
    public void AWideParameterInARowResult_IsRefused() =>
        AssertRefused("""
            module Test.RowSlot
            union Signal {
              Idle
              Ready(Amount: Int64)
            }
            pure Rate(s: Signal, w: Int64): Int32
              verify "ready" { (Signal.Ready(2), 2) == 2 }
              verify "idle" { (Signal.Idle, 2) == 0 }
            {
              return table (s) {
                (Ready(_)) => w
                (_) => 0
              };
            }
            """, DiagnosticCodes.ScalarSlotTypeMismatch, "`Int32` slot");

    /// <summary>A row result that fits stays quiet and runs: a literal, a
    /// narrow binder, and a narrow parameter at an <c>Int32</c> return.</summary>
    [Fact]
    public void ARowResultThatFits_RunsThroughTheTable() =>
        AssertRowsPass("""
            module Test.RowSlot
            union Signal {
              Idle
              Ready(Amount: Int32)
            }
            pure Rate(s: Signal, w: Int32): Int32
              verify "ready" { (Signal.Ready(2), 5) == 2 }
              verify "idle" { (Signal.Idle, 5) == 5 }
            {
              return table (s) {
                (Ready(b)) => b
                (_) => w
              };
            }
            """);

    // ---------------------------------------------------------------- #676

    public static TheoryData<string, string> SignedMinimums() => new()
    {
        { "Int32", "-2147483648" },
        { "Int64", "-9223372036854775808" },
        { "Integer", "-9223372036854775808" },
    };

    /// <summary>Every position a negative literal fills, at the minimum of
    /// each signed width: a return, an annotated <c>let</c>, a match arm, a
    /// table row, a list element, a call argument and a verify row's value.</summary>
    [Theory]
    [MemberData(nameof(SignedMinimums))]
    public void TheSignedMinimum_CompilesAndRunsInEveryPosition(string width, string literal) =>
        AssertRowsPass($$"""
            module Test.Minimum

            pure Smallest(): {{width}}
              verify "a return" { () == {{literal}} }
            {
              return {{literal}};
            }

            pure Bound(): {{width}}
              verify "an annotated let" { () == {{literal}} }
            {
              let x: {{width}} = {{literal}};
              return x;
            }

            pure Arm(n: {{width}}): Integer
              verify "the arm" { ({{literal}}) == 1 }
              verify "the wildcard" { (0) == 0 }
            {
              return match n {
                {{literal}} => 1
                _ => 0
              };
            }

            pure Row(n: {{width}}): Integer
              verify "the row" { ({{literal}}) == 1 }
              verify "the other row" { (0) == 0 }
            {
              return table (n) {
                ({{literal}}) => 1
                (_) => 0
              };
            }

            pure Elements(): List<{{width}}>
              verify "a list element" { () == [{{literal}}, -1] }
            {
              return [{{literal}}, -1];
            }

            pure Echo(n: {{width}}): {{width}}
              verify "an argument" { ({{literal}}) == {{literal}} }
            {
              return n;
            }

            pure Through(): {{width}}
              verify "a body call argument" { () == {{literal}} }
            {
              return Echo({{literal}});
            }
            """);

    /// <summary>One past the minimum is still refused as out of range: the
    /// named constant answers only the exact bound.</summary>
    [Theory]
    [InlineData("Int32", "-2147483649")]
    [InlineData("Integer", "-9223372036854775809")]
    public void OnePastTheSignedMinimum_IsStillRefused(string width, string literal) =>
        AssertRefused($$"""
            module Test.Minimum
            pure Arm(n: {{width}}): Integer
              verify "the wildcard" { (0) == 0 }
            {
              return match n {
                {{literal}} => 1
                _ => 0
              };
            }
            """, DiagnosticCodes.LiteralPatternTypeMismatch);

    /// <summary>An integer literal past <c>ulong</c> at a <c>Decimal</c> is a
    /// representable value and compiles as a decimal constant.</summary>
    [Fact]
    public void AnIntegerLiteralPastUlong_IsADecimalConstant() =>
        AssertRowsPass("""
            module Test.Wide
            pure Pick(v: Decimal): Integer
              verify "the arm" { (20000000000000000000.0) == 1 }
              verify "the wildcard" { (1.5) == 2 }
            {
              return match v {
                20000000000000000000 => 1
                _ => 2
              };
            }

            pure Big(): Decimal
              verify "a return" { () == 20000000000000000000.0 }
            {
              return 20000000000000000000;
            }
            """);

    // ---------------------------------------------------------------- #784

    /// <summary>A <c>fold</c>'s list seed fills the slot the fold fills: a
    /// return, an annotated <c>let</c>, and a user-function argument.</summary>
    [Fact]
    public void AnEmptyListSeed_TakesTheSlotTheFoldFills() =>
        AssertRowsPass("""
            module Test.Seed

            pure Copy(xs: List<Integer>): List<Integer>
              verify "a return" { ([1, 2]) == [1, 2] }
              verify "an empty source" { ([]) == [] }
            {
              return xs.fold([], acc => x => acc.add(x));
            }

            pure Bound(xs: List<Integer>): Integer
              verify "an annotated let" { ([1, 2]) == 2 }
            {
              let copy: List<Integer> = xs.fold([], acc => x => acc.add(x));
              return copy.length;
            }

            pure Count(ys: List<Int32>): Integer
              verify "an argument" { ([1]) == 1 }
            {
              return ys.length;
            }

            pure Through(xs: List<Int32>): Integer
              verify "a user-function argument" { ([1, 2]) == 2 }
            {
              return Count(xs.fold([], acc => x => acc.add(x)));
            }

            pure Typed(xs: List<Integer>): List<Integer>
              verify "the typed spelling" { ([3]) == [3] }
            {
              return xs.fold(List<Integer> { }, acc => x => acc.add(x));
            }
            """);

    /// <summary>A seed with elements takes the slot's element too, so a
    /// literal seed at a narrow slot is the narrow width.</summary>
    [Fact]
    public void ASeedWithElements_TakesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.Seed
            pure Prepend(xs: List<Int32>): List<Int32>
              verify "the seed leads" { ([2]) == [1, 2] }
            {
              return xs.fold([1], acc => x => acc.add(x));
            }
            """);

    /// <summary>The two positions no slot types are refused in Trulic words,
    /// each naming its position and the typed spelling.</summary>
    [Theory]
    [InlineData("let seed = [];\n  return xs.fold(seed, acc => x => acc.add(x)).length;", "the value of a `let` that states no type")]
    [InlineData("let n = xs.fold([], acc => x => acc.add(x));\n  return n.length;", "the seed of a `fold` whose result no declared type targets")]
    public void AnEmptyListNothingTypes_IsRefused(string body, string position)
    {
        var source = $$"""
            module Test.Seed
            pure Count(xs: List<Integer>): Integer
              verify "v" { ([1]) == 1 }
            {
              {{body}}
            }
            """;
        AssertRefused(source, DiagnosticCodes.ListLiteralNeedsElementType, position);
        AssertRefused(source, DiagnosticCodes.ListLiteralNeedsElementType, "`List<T> { }`");
    }

    /// <summary>The silence corpus: every position that types an empty list
    /// stays quiet and runs. A return, an argument, a verify row's input, an
    /// annotated <c>let</c>, a field, an <c>example</c>, a <c>with</c> update,
    /// a typed <c>let</c> over the typed spelling, and <c>==</c> against a
    /// declared operand.</summary>
    [Fact]
    public void AnEmptyListASlotTypes_StaysQuietAndRuns() =>
        AssertRowsPass("""
            module Test.Seed

            shape Bag {
              Items: List<Integer>

              example Empty {
                Items: []
              }
            }

            pure Count(xs: List<Integer>): Integer
              verify "a verify row input" { ([]) == 0 }
              verify "a non-empty input" { ([4]) == 1 }
            {
              return xs.length;
            }

            pure Nothing(): List<Integer>
              verify "a return" { () == [] }
            {
              return [];
            }

            pure Through(): Integer
              verify "an argument" { () == 0 }
            {
              return Count([]);
            }

            pure Bound(): Integer
              verify "an annotated let" { () == 0 }
            {
              let xs: List<Integer> = [];
              let typed = List<Integer> { };
              return xs.length + typed.length;
            }

            pure Cleared(b: Bag): Integer
              verify "a with update" { (Bag.Empty with { Items: [1] }) == 0 }
            {
              let cleared = b with { Items: [] };
              return cleared.Items.length;
            }

            pure IsEmpty(xs: List<Integer>): Boolean
              verify "an operand" { ([]) == true }
              verify "a non-empty operand" { ([1]) == false }
            {
              return xs == [];
            }
            """);

    // ---------------------------------------------------------------- #1075

    /// <summary>A constant callback gives the slot's element: <c>Integer</c>,
    /// <c>Int32</c> and <c>Decimal</c> returns, a <c>table</c> and a
    /// <c>match</c> of literals, and an untargeted <c>let</c>.</summary>
    [Fact]
    public void AConstantMapCallback_GivesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.Callback

            pure Ones(xs: List<Integer>): List<Integer>
              verify "an Integer slot" { ([6, 7]) == [1, 1] }
            {
              return xs.map(x => 1);
            }

            pure Twos(xs: List<Integer>): List<Int32>
              verify "an Int32 slot" { ([6, 7]) == [2, 2] }
            {
              return xs.map(x => 2);
            }

            pure Threes(xs: List<Integer>): List<Decimal>
              verify "a Decimal slot" { ([6]) == [3.0] }
            {
              return xs.map(x => 3);
            }

            pure Flags(xs: List<Integer>): List<Integer>
              verify "a table of literals" { ([6, 1]) == [1, 0] }
              verify "the other row" { ([1, 2]) == [0, 0] }
            {
              return xs.map(x => table (x) {
                (> 5) => 1
                (_) => 0
              });
            }

            pure Signs(xs: List<Integer>): List<Integer>
              verify "a match of literals" { ([6, 1]) == [-1, 1] }
              verify "the other arm" { ([1]) == [1] }
            {
              return xs.map(x => match x {
                6 => -1
                _ => 1
              });
            }

            pure Counted(xs: List<Integer>): Integer
              verify "an untargeted let" { ([6, 7]) == 2 }
            {
              let ones = xs.map(x => 1);
              return ones.length;
            }

            pure Same(xs: List<Integer>): List<Integer>
              verify "a callback that is no constant" { ([6, 7]) == [6, 7] }
            {
              return xs.map(x => x);
            }
            """);
}
