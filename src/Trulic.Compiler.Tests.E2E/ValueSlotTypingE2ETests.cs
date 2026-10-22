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
/// <para>
/// <b>The set of positions is derived; the cells sample it.</b> Each cell
/// writes the positions its fix touched, by hand. Which value positions the AST
/// declares, and which owner types each, is
/// <see cref="EveryValuePosition_IsTypedByItsSlotOwnerOrDeclined"/>'s claim: it
/// reflects the positions off the AST and reads the typed ones out of
/// <c>NumericNarrowingAnalyzer.CheckValue</c>'s and
/// <c>ExpressionEmitter.EmitCoerced</c>'s IL, so a position the language adds
/// fails there until an owner types it or it is declined with a reason.
/// </para>
/// </summary>
public partial class ValueSlotTypingE2ETests
{
    /// <summary>Every verify row the module writes runs and passes: the row
    /// count is read off the source, so a row that disappears from the output
    /// fails as a row that fails does.</summary>
    private static void AssertRowsPass(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        var written = System.Text.RegularExpressions.Regex.Count(source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    /// <summary>The refusal is the only error, its message is
    /// <paramref name="message"/> whole where one is given, and it points
    /// <paramref name="at"/> (line, column) where one is given.</summary>
    private static void AssertRefused(
        string source, string code, string? message = null, (int Line, int Column)? at = null)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, refusal.Code);
        if (message is not null)
            Assert.Equal(message, refusal.Message);
        if (at is { } location)
            Assert.Equal(location, (refusal.Location.Line, refusal.Location.Column));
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
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "an `Int64` cannot fill the `Int32` slot required here: an `Int64` holds values an `Int32` cannot. "
            + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
            + "or widen the slot.");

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

    /// <summary>A negative literal at the minimum of each signed width, in
    /// each position #676 touched: a return, an annotated <c>let</c>, a match
    /// arm, a table row, a list element, a call argument, a verify row's value,
    /// and the result of an <c>if</c>, a <c>match</c> and a <c>table</c>
    /// returned at the width. The positions are a sample; the set is
    /// <see cref="EveryValuePosition_IsTypedByItsSlotOwnerOrDeclined"/>'s.</summary>
    [Theory]
    [MemberData(nameof(SignedMinimums))]
    public void TheSignedMinimum_CompilesAndRunsInTheSampledPositions(string width, string literal) =>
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

            pure Chosen(c: Boolean): {{width}}
              verify "an if result" { (true) == {{literal}} }
              verify "the other if result" { (false) == 0 }
            {
              return if (c) { {{literal}} } else { 0 };
            }

            pure Matched(c: Boolean): {{width}}
              verify "a match result" { (true) == {{literal}} }
              verify "the other match result" { (false) == 0 }
            {
              return match c {
                true => {{literal}}
                false => 0
              };
            }

            pure Tabled(c: Boolean): {{width}}
              verify "a table result" { (true) == {{literal}} }
              verify "the other table result" { (false) == 0 }
            {
              return table (c) {
                (true) => {{literal}}
                (false) => 0
              };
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

    /// <summary>Where nothing types the negation, the minimum keeps the
    /// binder's <c>Integer</c> width: an untargeted <c>let</c>, arithmetic
    /// over it, and a constant-folded expression all stay 64-bit, and an
    /// <c>Int32</c> slot's minimum takes part in <c>int</c> arithmetic. Before
    /// the untargeted spelling was named <c>int.MinValue</c>, the first two
    /// threw <c>OverflowException</c> and the third was CS0220.</summary>
    [Fact]
    public void TheSignedMinimum_KeepsTheIntegerWidthWhereNothingTypesIt() =>
        AssertRowsPass("""
            module Test.Minimum

            pure Negated(): Integer
              verify "a negated untargeted let" { () == 2147483648 }
            {
              let x = -2147483648;
              return -x;
            }

            pure Below(): Integer
              verify "one below the minimum" { () == -2147483649 }
            {
              return -2147483648 - 1;
            }

            pure Twice(): Integer
              verify "negated twice" { () == 2147483648 }
            {
              return -(-2147483648);
            }

            pure Narrow(): Int32
              verify "Int32 arithmetic over the minimum" { () == -2147483647 }
            {
              let x: Int32 = -2147483648;
              return x + 1;
            }
            """);

    /// <summary>The analyzer reads an untargeted minimum at the same width:
    /// a <c>let</c> that states no type binds <c>Integer</c>, and its known
    /// value fits an <c>Int32</c>, so returning it there narrows (#1211), as
    /// the literal at the slot does.</summary>
    [Fact]
    public void AnUntargetedMinimum_IsTheIntegerWidthToTheAnalyzerToo() =>
        AssertRowsPass("""
            module Test.Minimum
            pure Narrow(): Int32
              verify "v" { () == -2147483648 }
            {
              let n = -2147483648;
              return n;
            }
            """);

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

    /// <summary>Every constant the slot owner target-types lands at the
    /// list's element in a <c>map</c> callback, not only a whole number: a
    /// string literal that spells a <c>Date</c>, a decimal literal, a string
    /// built by <c>+</c>, and a constant each result of an <c>if</c> gives.</summary>
    [Fact]
    public void AConstantCallbackOfAnyKind_GivesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.Kinds
            pure Days(xs: List<Integer>): List<Date>
              verify "a date spelled by a string" { ([5]) == [Date("2026-01-01")] }
            {
              return xs.map(x => "2026-01-01");
            }

            pure Halves(xs: List<Integer>): List<Decimal>
              verify "a decimal literal" { ([5]) == [1.5] }
            {
              return xs.map(x => 1.5);
            }

            pure Names(xs: List<Integer>): List<String>
              verify "a string built by +" { ([5]) == ["ab"] }
            {
              return xs.map(x => "a" + "b");
            }

            pure Flags(xs: List<Integer>): List<Boolean>
              verify "a branch each" { ([5, -5]) == [true, false] }
            {
              return xs.map(x => if (x > 0) { true } else { false });
            }
            """);

    /// <summary>A variant payload is a slot with its element: a constant
    /// <c>map</c> callback and a <c>fold</c> seed element at a payload the
    /// variant declares as a list are checked against that element, as at a
    /// return.</summary>
    [Theory]
    [InlineData("List<Integer>", "List<Integer>, w: Integer", "xs.map(x => true)",
        "a `Boolean` cannot fill the `Integer` slot required here by payload 1 of variant 'Held.Full': "
        + "a `Boolean` is not an `Integer`, and this language defines no conversion between them.")]
    [InlineData("List<Int32>", "List<Int32>, w: Int64", "xs.fold([w], acc => x => acc.add(x))",
        "an `Int64` cannot fill the `Int32` slot required here by payload 1 of variant 'Held.Full': "
        + "an `Int64` holds values an `Int32` cannot. Narrowing is never implicit here \u2014 declare the value "
        + "as an `Int32` (a `let` takes an annotation), or widen the slot.")]
    public void AListValueAtAVariantPayload_TakesThePayloadsElement(
        string payload, string parameters, string value, string message) =>
        AssertRefused($$"""
            module Test.Payload
            union Held {
              Empty
              Full(Items: {{payload}})
            }
            pure Wrap(xs: {{parameters}}): Held
              verify "v" { ([5], 9) == Held.Empty }
            {
              return Held.Full({{value}});
            }
            """, DiagnosticCodes.ScalarSlotTypeMismatch, message);

    /// <summary>A constant <c>map</c> callback at a <c>List&lt;Decimal&gt;</c>
    /// spells a whole number past <c>ulong</c> as the element does, direct or
    /// as a result of its <c>if</c>, negated or not.</summary>
    [Fact]
    public void AWholeNumberPastUlongInACallback_IsTheDecimalElement() =>
        AssertRowsPass("""
            module Test.Wide
            pure Direct(xs: List<Integer>): List<Decimal>
              verify "direct" { ([5]) == [20000000000000000000.0] }
            {
              return xs.map(x => 20000000000000000000);
            }

            pure Branched(xs: List<Integer>): List<Decimal>
              verify "then" { ([5]) == [20000000000000000000.0] }
              verify "else" { ([-5]) == [-20000000000000000000.0] }
            {
              return xs.map(x => if (x > 0) { 20000000000000000000 } else { -20000000000000000000 });
            }
            """);

    /// <summary>A leading comparison pattern compares its operand at the
    /// subject's width as a bare literal pattern does: the <c>Int32</c>
    /// minimum is named, and a literal past <c>ulong</c> over a
    /// <c>Decimal</c> subject is a decimal constant.</summary>
    [Fact]
    public void ALeadingComparisonPattern_ComparesAtTheSubjectsWidth() =>
        AssertRowsPass("""
            module Test.Leading
            pure Low(n: Int32): Integer
              verify "the minimum" { (-2147483648) == 1 }
              verify "above it" { (5) == 2 }
            {
              return match n {
                <= (-2147483648) => 1
                _ => 2
              };
            }

            pure Wide(d: Decimal): Integer
              verify "past ulong" { (20000000000000000000.0) == 1 }
              verify "below it" { (1.5) == 2 }
            {
              return match d {
                >= (20000000000000000000) => 1
                _ => 2
              };
            }
            """);

    /// <summary>A <c>match</c> staged inside a verify expectation (an alias
    /// over a list in a shape field) emits each pattern over its subject as
    /// the ordinary <c>match</c> does: the <c>Int32</c> minimum is named and a
    /// literal past <c>ulong</c> over a <c>Decimal</c> subject is a decimal
    /// constant.</summary>
    [Fact]
    public void APatternInAStagedExpectationMatch_IsEmittedOverItsSubject() =>
        AssertRowsPass("""
            module Test.Staged
            type Integers: List<Integer>
            shape Box { Values: Integers }

            pure Narrow(): Int32
              verify "the minimum" { () == -2147483648 }
            {
              return -2147483648;
            }

            pure Wide(): Decimal
              verify "past ulong" { () == 20000000000000000000.0 }
            {
              return 20000000000000000000;
            }

            pure Build(): Box
              verify "the Int32 minimum arm" { () == Box { Values: match Narrow() {
                -2147483648 => [1]
                _ => []
              } } }
              verify "the wide decimal arm" { () == Box { Values: match Wide() {
                20000000000000000000 => [1]
                _ => []
              } } }
            {
              return Box { Values: [1] };
            }
            """);

    /// <summary>An integer literal past <c>ulong</c> that no <c>Decimal</c>
    /// slot types is the binder's <c>Integer</c>, and a value past that width
    /// is refused in Trulic words rather than reaching the host as no literal
    /// at all (CS1021). The refusal points at the literal and names the
    /// annotation that holds it.</summary>
    [Fact]
    public void AnUntargetedIntegerLiteralPastUlong_IsRefused() =>
        AssertRefused("""
            module Test.Wide
            pure Big(): Boolean
              verify "v" { () == true }
            {
              let n = 20000000000000000000;
              return n > 0;
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`20000000000000000000` cannot fill the `Integer` slot required here by a `let` that states no type, "
            + "which binds a whole number as an `Integer`: an `Integer` holds -9223372036854775808 to "
            + "9223372036854775807. Write a value in that range, or annotate the `let` as a `Decimal`, which holds it.",
            at: (5, 11));

    // ------------------------------------------------- the range rule (#1035)

    /// <summary>A whole-number constant is judged by its value against the
    /// width of the slot it fills, at every position the slot owner walks: an
    /// annotated <c>let</c>, a return, a verify row input, a <c>Some</c>
    /// payload and constant arithmetic, whose folded value the message
    /// states. The host refused each as a constant the type cannot hold
    /// (CS0031, CS0266, CS0220, CS1503) or no literal at all (CS1021); the
    /// refusal is the one error, points at the constant and names the width
    /// that holds it.</summary>
    [Theory]
    [InlineData("Byte", "let b: Byte = 256;\n  return b;", 17, "Byte", "`256`", "a `Byte` holds 0 to 255",
        "Write a value in that range, or widen the slot to an `Int32`, which holds it")]
    [InlineData("Int32", "return 2147483647 + 1;", 10, "Int32", "`2147483647 + 1` (its value is 2147483648)",
        "an `Int32` holds -2147483648 to 2147483647",
        "Write a value in that range, or widen the slot to an `Integer`, which holds it")]
    [InlineData("Decimal", "return 100000000000000000000000000000;", 10, "Decimal", "`100000000000000000000000000000`",
        "a `Decimal` holds -79228162514264337593543950335 to 79228162514264337593543950335",
        "Write a value in that range; no built-in number holds this one")]
    [InlineData("Option<Byte>", "return Some(300);", 10, "Option<Byte>", "`Some(300)`", "a `Byte` holds 0 to 255",
        "Write a value in that range, or widen the slot to an `Int32`, which holds it")]
    public void AWholeNumberConstantPastItsSlotsRange_IsRefused(
        string result, string body, int column, string slot, string spelled, string holds, string remedy) =>
        AssertRefused($$"""
            module Test.Range
            pure Past(): {{result}}
              verify "v" { () == 1 }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"{spelled} cannot fill the `{slot}` slot required here: {holds}. {remedy}.",
            at: (5, column));

    /// <summary>A verify row input is a slot the owner walks, so a constant
    /// past the parameter's width is refused there too, naming the
    /// parameter.</summary>
    [Fact]
    public void AVerifyRowInputPastItsParametersRange_IsRefused() =>
        AssertRefused("""
            module Test.Range
            pure Same(b: Byte): Byte
              verify "row" { (300) == 300 }
            {
              return b;
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`300` cannot fill the `Byte` slot required here by parameter 'b' of function 'Same': a `Byte` holds "
            + "0 to 255. Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (3, 19));

    /// <summary>Constant arithmetic in range is spelled as its folded value
    /// at the slot's width, so the host folds nothing: <c>2147483647 + 1</c>
    /// at an <c>Integer</c> was CS0220 (folded at <c>int</c>), a sum past
    /// <c>ulong</c> at a <c>Decimal</c> was CS1021, a sum whose intermediate
    /// leaves the width and whose value does not was CS0220 at every width,
    /// and a negated sum and a <c>Byte</c> sum in range convert as a constant
    /// does.</summary>
    [Fact]
    public void ConstantArithmeticInRange_FoldsAtTheSlotsWidth() =>
        AssertRowsPass("""
            module Test.Range
            pure PastInt(): Integer
              verify "past int at an Integer" { () == 2147483648 }
            {
              return 2147483647 + 1;
            }
            pure ExactWide(): Integer
              verify "an intermediate past long, a value within it" { () == 9223372036854775807 }
            {
              return (9223372036854775807 + 1) - 1;
            }
            pure ExactNarrow(): Int32
              verify "an intermediate past int, a value within it" { () == 2147483647 }
            {
              return (2147483647 + 1) - 1;
            }
            pure ExactMinimum(): Int32
              verify "a fold to the Int32 minimum" { () == -2147483648 }
            {
              return (-2147483647 - 2) + 1;
            }
            pure NegatedPastInt(): Integer
              verify "negated past int" { () == -2147483648 }
            {
              return -(2147483647 + 1);
            }
            pure PastUlong(): Decimal
              verify "past ulong at a Decimal" { () == 20000000000000000001 }
            {
              return 20000000000000000000 + 1;
            }
            pure Narrow(): Int32
              verify "a negated sum at an Int32" { () == -5 }
            {
              return -(2 + 3);
            }
            pure Small(): Byte
              verify "a sum at a Byte" { () == 250 }
            {
              return 200 + 50;
            }
            """);

    /// <summary>Constant arithmetic nothing types folds at the binder's
    /// <c>Integer</c> once its value is past <c>int</c>, as a single literal
    /// past <c>int</c> does: the binding runs where the host folded it at
    /// <c>int</c> (CS0220), and returned at an <c>Int32</c> it is the
    /// <c>Integer</c> the binder says, refused as a bare <c>Integer</c> is.</summary>
    [Fact]
    public void UntargetedConstantArithmeticPastInt_IsTheBindersInteger()
    {
        AssertRowsPass("""
            module Test.Range
            pure Wide(): Integer
              verify "an untargeted sum past int" { () == 2147483648 }
            {
              let n = 2147483647 + 1;
              return n;
            }
            pure Narrow(): Int32
              verify "an untargeted sum within int" { () == 3 }
            {
              let n = 1 + 2;
              return n;
            }
            pure ExactNarrow(): Int32
              verify "an untargeted intermediate past int, a value within it" { () == 2147483647 }
            {
              let n = (2147483647 + 1) - 1;
              return n;
            }
            pure ExactWide(): Integer
              verify "an untargeted intermediate past long, a value within it" { () == 9223372036854775807 }
            {
              let n = (9223372036854775807 + 1) - 1;
              return n;
            }
            """);
        AssertRefused("""
            module Test.Range
            pure Wide(): Int32
              verify "v" { () == 1 }
            {
              let n = 2147483647 + 1;
              return n;
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
            + "Narrowing is never implicit here \u2014 declare the value as an `Int32` (a `let` takes an annotation), "
            + "or widen the slot.",
            at: (6, 10));
    }

    /// <summary>The untargeted range checks read the host's width, so a
    /// <c>verify … forall</c> row, which is not lowered and whose whole numbers are
    /// unbounded, is not refused: a <c>map</c> callback past <c>Integer</c>
    /// there is quiet, while the same callback in the body is refused.</summary>
    [Fact]
    public void AnUntargetedCallbackPastIntegerInAProof_IsNotRefused()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.ProofRange
            pure Count(xs: List<Integer>): Integer
              verify "two" { ([1, 2]) == 2 }
              verify "a wide callback has a length" forall (xs: List<Integer>) {
                (xs) == xs.map(x => 9223372036854775808).length
              }
            {
              return xs.length;
            }
            """)]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.WholeNumberConstantOutsideSlotRange);
    }

    /// <summary>A <c>Some</c> inside a <c>Some</c> is judged at the inner
    /// payload's width, layer by layer, as the emitter writes it.</summary>
    [Fact]
    public void ANestedSomeConstant_IsJudgedAtTheInnerPayload()
    {
        AssertRefused("""
            module Test.NestedSome
            pure Wide(): Option<Option<Byte>>
              verify "one" { () == Some(Some(1)) }
            {
              return Some(Some(300));
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`Some(300)` cannot fill the `Option<Byte>` slot required here: a `Byte` holds 0 to 255. "
            + "Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (5, 15));
        AssertRowsPass("""
            module Test.NestedSome
            pure Fits(): Option<Option<Byte>>
              verify "two hundred" { () == Some(Some(200)) }
            {
              return Some(Some(200));
            }
            """);
    }

    /// <summary>An alias over an <c>Option</c> is a layer too: a nested
    /// <c>Some</c> at an <c>Option</c> of an alias over <c>Option&lt;Byte&gt;</c>
    /// is judged at the alias's payload.</summary>
    [Fact]
    public void ANestedSomeThroughAnOptionAlias_IsJudgedAtThePayload()
    {
        AssertRefused("""
            module Test.NestedAlias
            type Inner: Option<Byte>
            pure Wide(): Option<Inner>
              verify "one" { () == Some(Some(1)) }
            {
              return Some(Some(300));
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`Some(300)` cannot fill the `Inner` slot required here: `Inner` is an `Option<Byte>`, "
            + "and a `Byte` holds 0 to 255. Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (6, 15));
    }

    /// <summary>A constant at an alias over a number takes the base's
    /// spelling: the <c>Int32</c> minimum and a literal past <c>ulong</c> at a
    /// <c>Decimal</c> run through an alias, constrained or not, at a return,
    /// a field and an argument.</summary>
    [Fact]
    public void AConstantAtANumericAlias_TakesTheBasesSpelling()
    {
        AssertRowsPass("""
            module Test.AliasConstant
            type Count: Int32
            type Money: Decimal
            type Neg: Int32
              check value <= 0 rejects NotNeg("must not be positive")
            shape Box {
              N: Count
              M: Money
            }
            pure Smallest(): Count
              verify "min" { () == -2147483648 }
            {
              return -2147483648;
            }
            pure Large(): Money
              verify "big" { () == 20000000000000000000 }
            {
              return 20000000000000000000;
            }
            pure Lowest(): Neg
              verify "min" { () == -2147483648 }
            {
              return -2147483648;
            }
            pure Id(c: Count): Count
              verify "min" { (-2147483648) == -2147483648 }
            {
              return c;
            }
            pure Make(): Box
              verify "box" { () == Box { N: -2147483648, M: 20000000000000000000 } }
            {
              return Box { N: Id(-2147483648), M: 20000000000000000000 };
            }
            """);
    }

    /// <summary>A fold seed that is a <c>map</c> or a nested <c>fold</c> takes
    /// the fold's list slot, so its constant callback lands at the slot's
    /// element: it runs at an <c>Int32</c> and is judged at a <c>Byte</c>.</summary>
    [Fact]
    public void AMapSeededFold_TakesTheSlotsElement()
    {
        AssertRowsPass("""
            module Test.MapSeed
            pure Mapped(xs: List<Int32>, ys: List<Int32>): List<Int32>
              verify "one" { ([1], [2]) == [1] }
            {
              return xs.fold(ys.map(y => 1), acc => x => acc);
            }
            pure Arithmetic(xs: List<Int32>, ys: List<Int32>): List<Int32>
              verify "one" { ([1], [2]) == [1] }
            {
              return xs.fold(ys.map(y => 3000000000 - 2999999999), acc => x => acc);
            }
            pure Nested(xs: List<Int32>, ys: List<Int32>): List<Int32>
              verify "one" { ([1], [2]) == [1] }
            {
              return xs.fold(ys.fold(ys.map(y => 1), acc => x => acc), acc => x => acc);
            }
            """);
        AssertRefused("""
            module Test.MapSeed
            pure Wide(xs: List<Int32>, ys: List<Int32>): List<Byte>
              verify "one" { ([1], [2]) == [1] }
            {
              return xs.fold(ys.map(y => 300), acc => x => acc);
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`300` cannot fill the `Byte` slot required here: a `Byte` holds 0 to 255. "
            + "Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (5, 30));
    }

    /// <summary>A <c>Some</c> payload that branches is each of its results:
    /// a constant past the payload's width in one branch is refused at that
    /// constant, and constants in range run at a <c>Byte</c>, bare or inside
    /// <c>Some</c>, where each branch is cast to the slot.</summary>
    [Fact]
    public void ABranchingConstantAtAByte_IsJudgedAndRunsPerBranch()
    {
        AssertRefused("""
            module Test.ByteBranch
            pure Pick(c: Boolean): Option<Byte>
              verify "zero" { (false) == Some(0) }
            {
              return Some(if (c) { 300 } else { 0 });
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`300` cannot fill the `Option<Byte>` slot required here: a `Byte` holds 0 to 255. "
            + "Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (5, 24));
        AssertRowsPass("""
            module Test.ByteBranch
            pure Wrapped(c: Boolean): Option<Byte>
              verify "one" { (true) == Some(1) }
              verify "zero" { (false) == Some(0) }
            {
              return Some(if (c) { 1 } else { 0 });
            }
            pure Bare(c: Boolean): Byte
              verify "one" { (true) == 1 }
              verify "zero" { (false) == 0 }
            {
              return if (c) { 1 } else { 0 };
            }
            """);
    }

    /// <summary>A negated literal past <c>long</c> at a <c>Decimal</c> has no
    /// signed host literal, so it is spelled as a decimal constant, as a
    /// literal past <c>ulong</c> is (#676).</summary>
    [Fact]
    public void ANegatedLiteralPastLongAtADecimal_Runs() =>
        AssertRowsPass("""
            module Test.WideNegative
            pure Low(): Decimal
              verify "low" { () == -9223372036854775809 }
            {
              return -9223372036854775809;
            }
            """);

    /// <summary>A plain integer literal past an <c>Int32</c>, <c>Int64</c> or
    /// <c>Integer</c> slot is <c>TRULIC2054</c>'s (IntegerRangeAnalyzer), and
    /// the range rule above stays quiet on it, so the literal draws one
    /// refusal, not two.</summary>
    [Theory]
    [InlineData("Int32", "return 2147483648;", "`2147483648`", "[-2147483648, 2147483647]", "Int32")]
    [InlineData("Integer", "return -9223372036854775809;", "`-9223372036854775809`",
        "[-9223372036854775808, 9223372036854775807]", "Integer")]
    public void APlainIntegerLiteralPastItsSlotsRange_IsRefusedOnce(
        string result, string body, string literal, string range, string slot) =>
        AssertRefused($$"""
            module Test.Range
            pure Past(): {{result}}
              verify "v" { () == 1 }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.IntegerCheckOutOfRange,
            $"integer literal {literal} is outside the runtime range {range} of the `{slot}` slot required here",
            at: (5, 10));

    /// <summary>An alias over a width is judged at that width: the slot is
    /// bound by its own declaration, so <c>type Count: Int32</c> resolves
    /// to the <c>Int32</c> range, at a return and at the element of an
    /// aliased list. The host converted an in-range <c>int</c> into the
    /// alias and refused the constant otherwise (CS0031, CS0266).</summary>
    [Fact]
    public void AWholeNumberConstantPastAnAliasedSlotsRange_IsRefused()
    {
        AssertRefused("""
            module Test.Range
            type Count: Int32
            pure Past(): Count
              verify "v" { () == 1 }
            {
              return 2147483648;
            }
            """,
            DiagnosticCodes.IntegerCheckOutOfRange,
            "integer literal `2147483648` is outside the runtime range [-2147483648, 2147483647] "
            + "of the `Count` slot required here",
            at: (6, 10));
        AssertRefused("""
            module Test.Range
            type Count: Int32
            type Counts: List<Count>
            pure Past(): Counts
              verify "v" { () == [1] }
            {
              return [2147483648];
            }
            """,
            DiagnosticCodes.IntegerCheckOutOfRange,
            at: (7, 11));
        AssertRowsPass("""
            module Test.Range
            type Count: Int32
            pure Exact(): Count
              verify "an exact fold at an alias" { () == 2147483647 }
            {
              return (2147483647 + 1) - 1;
            }
            pure Small(): Count
              verify "a constant in range at an alias" { () == 5 }
            {
              return 5;
            }
            """);
    }

    /// <summary>A scalar fills no list and a list fills no scalar, at the
    /// element a <c>map</c> callback gives: the body of a callback at a list
    /// element lands at that element, so <c>true</c> or <c>1</c> at a
    /// <c>List&lt;List&lt;Integer&gt;&gt;</c> is refused as a scalar at a
    /// list, a literal's element is judged at the inner element, and a
    /// literal at a scalar element is refused as a list at a scalar. The host
    /// cast a <c>bool</c> or an <c>int</c> to a <c>TrulicList&lt;long&gt;</c>
    /// before (CS0030), or converted no list to a <c>long</c> (CS0029).</summary>
    [Theory]
    [InlineData("List<List<Integer>>", "return xs.map(x => true);", 22,
        "A `Boolean` cannot fill the `List<Integer>` slot required here: a `Boolean` is not a list, and this "
        + "language defines no conversion between them. Write a list, or declare the slot as a `Boolean`.")]
    [InlineData("List<List<Integer>>", "return xs.map(x => 1);", 22,
        "An `Integer` cannot fill the `List<Integer>` slot required here: an `Integer` is not a list, and this "
        + "language defines no conversion between them. Write a list, or declare the slot as an `Integer`.")]
    [InlineData("List<List<Integer>>", "return xs.map(x => [true]);", 23,
        "a `Boolean` cannot fill the `Integer` slot required here: a `Boolean` is not an `Integer`, and this "
        + "language defines no conversion between them.")]
    [InlineData("List<Integer>", "return xs.map(x => [1]);", 22,
        "a value of type `List<Integer>` cannot fill the `Integer` slot required here: a value of type "
        + "`List<Integer>` is not an `Integer`, and this language defines no conversion between them.")]
    public void AValueOfTheWrongShapeAtACallbacksElement_IsRefused(string result, string body, int column, string message) =>
        AssertRefused($$"""
            module Test.Nested
            pure Nested(xs: List<Integer>): {{result}}
              verify "v" { ([1]) == [] }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            message,
            at: (5, column));

    /// <summary>A list the callback builds at a list element takes that
    /// element, so its own elements take the inner element.</summary>
    [Fact]
    public void AListCallbackAtAListElement_TakesTheElement() =>
        AssertRowsPass("""
            module Test.Nested
            pure Ones(xs: List<Integer>): List<List<Integer>>
              verify "a literal at the element" { ([6, 7]) == [[1], [1]] }
            {
              return xs.map(x => [1]);
            }
            pure Each(xs: List<Integer>): List<List<Integer>>
              verify "the parameter at the inner element" { ([6]) == [[6]] }
            {
              return xs.map(x => [x]);
            }
            pure Summed(xs: List<Integer>): List<List<Int32>>
              verify "constant arithmetic at the inner element" { ([6]) == [[3]] }
            {
              return xs.map(x => [1 + 2]);
            }
            """);

    /// <summary>An alias over an <c>Option</c> is judged at the payload
    /// width the <c>Option</c> carries, as the direct spelling is; the host
    /// resolved the alias and refused the payload (CS1503).</summary>
    [Fact]
    public void AWholeNumberPayloadPastAnAliasedOptionsRange_IsRefused() =>
        AssertRefused("""
            module Test.Range
            type Small: Option<Byte>
            pure Past(): Small
              verify "v" { () == Some(1) }
            {
              return Some(300);
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`Some(300)` cannot fill the `Small` slot required here: `Small` is an `Option<Byte>`, and a `Byte` holds "
            + "0 to 255. Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (6, 10));

    /// <summary>An alias over a <c>List</c> takes the list's element rule:
    /// a declared list of another element at it is refused as it is at the
    /// spelled <c>List</c>, and the remedy names the list the alias is. The
    /// alias conversion received the wrong <c>TrulicList</c> before (CS0029).</summary>
    [Fact]
    public void ADeclaredListAtAnAliasOverAList_IsRefusedAtTheElement() =>
        AssertRefused("""
            module Test.Range
            type Items: List<Integer>
            pure Same(xs: List<Int32>): Items
              verify "v" { ([1]) == [1] }
            {
              return xs;
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "A value of type `List<Int32>` cannot fill the `Items` slot required here: a list converts none of its "
            + "elements, and an `Int32` element is not an `Integer` one. Declare the value as a `List<Integer>` "
            + "(a `let` takes an annotation), or declare the slot as a `List<Int32>`.",
            at: (6, 10));

    /// <summary>A <c>map</c> callback whose results are a <c>Some</c>, a
    /// <c>None</c>, or an <c>if</c> of both takes the slot's <c>Option</c>
    /// element, so the payload is judged and spelled there; the host inferred
    /// an <c>Option&lt;int&gt;</c> lambda (CS0029) or nothing at all for a
    /// bare <c>None</c> (CS0411) before.</summary>
    [Fact]
    public void AnOptionCallback_TakesTheSlotsElement()
    {
        AssertRowsPass("""
            module Test.Options
            pure Somes(xs: List<Integer>): List<Option<Integer>>
              verify "a Some at the element" { ([1]) == [Some(1)] }
            {
              return xs.map(x => Some(1));
            }
            pure Nones(xs: List<Integer>): List<Option<Integer>>
              verify "a None at the element" { ([1]) == [None] }
            {
              return xs.map(x => None);
            }
            pure Mixed(xs: List<Integer>): List<Option<Int32>>
              verify "both branches at the element" { ([1, 0]) == [Some(1), None] }
            {
              return xs.map(x => if (x > 0) { Some(1) } else { None });
            }
            """);
        AssertRefused("""
            module Test.Options
            pure Wide(xs: List<Integer>): List<Option<Byte>>
              verify "v" { ([1]) == [Some(1)] }
            {
              return xs.map(x => Some(300));
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`Some(300)` cannot fill the `Option<Byte>` slot required here: a `Byte` holds 0 to 255. "
            + "Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (5, 22));
    }

    // ------------------------------- a list at a list slot (#1035, #1075)

    /// <summary>An <c>add</c> onto a value whose results are list builders, an
    /// <c>if</c> or <c>match</c> of list literals, builds the slot's list as
    /// an <c>add</c> onto a bare literal does: the analyzer and the emitter
    /// ask the same result flow, so the chain runs at a <c>List&lt;Int32&gt;</c>.</summary>
    [Fact]
    public void AnAddOntoABranchingListBuilder_TakesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.AddChain
            pure Pick(c: Boolean): List<Int32>
              verify "then" { (true) == [1, 3] }
              verify "else" { (false) == [2, 3] }
            {
              return (if (c) { [1] } else { [2] }).add(3);
            }
            pure Arm(n: Integer): List<Int32>
              verify "one" { (1) == [1, 3] }
              verify "other" { (5) == [2, 3] }
            {
              return (match n {
                1 => [1]
                _ => [2]
              }).add(3);
            }
            """);


    /// <summary>A constant <c>map</c> callback no slot reaches takes the
    /// binder's <c>Integer</c> element, so the binding returned at a
    /// <c>List&lt;Integer&gt;</c> runs; it was CS0029 (a
    /// <c>TrulicList&lt;int&gt;</c>) before.</summary>
    [Fact]
    public void AnUntargetedConstantCallback_IsTheBindersElement() =>
        AssertRowsPass("""
            module Test.Untargeted
            pure Ones(xs: List<Integer>): List<Integer>
              verify "an untargeted let" { ([6, 7]) == [1, 1] }
            {
              let ones = xs.map(x => 1);
              return ones;
            }
            pure Sums(xs: List<Integer>): List<Integer>
              verify "constant arithmetic past int" { ([6]) == [2147483648] }
            {
              let wide = xs.map(x => 2147483647 + 1);
              return wide;
            }
            """);

    /// <summary>The binder's <c>Integer</c> element of an untargeted constant
    /// callback is a slot the owner judges by value, so a constant past
    /// <c>Integer</c> is refused there, as it is at a declared element; the
    /// host refused the emitted <c>long</c> constant (CS0031) before.</summary>
    [Fact]
    public void AnUntargetedConstantCallbackPastInteger_IsRefused() =>
        AssertRefused("""
            module Test.Untargeted
            pure Big(xs: List<Integer>): List<Integer>
              verify "v" { ([1]) == [1] }
            {
              return xs.map(x => 9223372036854775808).reverse();
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`9223372036854775808` cannot fill the `Integer` slot required here by a `map` callback that no "
            + "declared list reaches, which gives a whole number as an `Integer`: an `Integer` holds "
            + "-9223372036854775808 to 9223372036854775807. Write a value in that range, or fill a declared `List` "
            + "whose element is a `Decimal`, which holds it.",
            at: (5, 22));

    /// <summary>The value of a <c>let</c> that states no type is each of its
    /// results where it branches, so a constant past <c>Integer</c> in one
    /// branch is refused as the bare constant is; the host refused the
    /// literal of that branch (CS1021) before. A branch in range runs.</summary>
    [Fact]
    public void ABranchingUnannotatedLetPastInteger_IsRefused()
    {
        AssertRefused("""
            module Test.Range
            pure Branch(c: Boolean): Integer
              verify "v" { (false) == 0 }
            {
              let n = if (c) { 20000000000000000000 } else { 0 };
              return n;
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`20000000000000000000` cannot fill the `Integer` slot required here by a `let` that states no type, "
            + "which binds a whole number as an `Integer`: an `Integer` holds -9223372036854775808 to "
            + "9223372036854775807. Write a value in that range, or annotate the `let` as a `Decimal`, which holds it.",
            at: (5, 20));
        AssertRowsPass("""
            module Test.Range
            pure Branch(c: Boolean): Integer
              verify "the branch past int" { (true) == 2147483648 }
              verify "the other branch" { (false) == 0 }
            {
              let n = if (c) { 2147483647 + 1 } else { 0 };
              return n;
            }
            """);
    }

    /// <summary>A declared list at a <c>List</c> slot of another built-in
    /// element is refused at the element, in both directions, for the
    /// binding of an untargeted constant callback and for a chain whose
    /// receiver is one: the emitter converts no element of a value it did not
    /// build, so the host refused each (CS0029).</summary>
    [Theory]
    [InlineData("List<Integer>", "List<Int32>", "return xs;", 5, 10)]
    [InlineData("List<Int32>", "List<Integer>", "return xs;", 5, 10)]
    [InlineData("List<Integer>", "List<Int32>", "let ones = xs.map(x => 1);\n  return ones;", 6, 10)]
    [InlineData("List<Integer>", "List<Int32>", "return xs.map(x => 1).reverse();", 5, 10)]
    [InlineData("List<Integer>", "List<Decimal>", "return xs.map(x => 1).reverse();", 5, 10)]
    public void ADeclaredListAtAListSlotOfAnotherElement_IsRefused(
        string parameter, string result, string body, int line, int column)
    {
        var valueElement = parameter[5..^1];
        var slotElement = result[5..^1];
        AssertRefused($$"""
            module Test.Lists
            pure Same(xs: {{parameter}}): {{result}}
              verify "v" { ([1]) == [1] }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"A value of type `{parameter}` cannot fill the `{result}` slot required here: a list converts none of "
            + $"its elements, and {ScalarSlotFit.Describe(valueElement)} element is not {ScalarSlotFit.Describe(slotElement)} one. "
            + $"Declare the value as a `{result}` (a `let` takes an annotation), or declare the slot as a `{parameter}`.",
            at: (line, column));
    }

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

            pure Branched(xs: List<Integer>, keep: Boolean): List<Integer>
              verify "a seed under an if" { ([1], true) == [1] }
              verify "the other branch" { ([1], false) == [0, 1] }
            {
              return xs.fold(if (keep) { [] } else { [0] }, acc => x => acc.add(x));
            }

            pure Tabled(xs: List<Integer>, keep: Boolean): List<Integer>
              verify "a seed under a table" { ([1], true) == [1] }
              verify "the other row" { ([1], false) == [0, 1] }
            {
              return xs.fold(table (keep) {
                (true) => []
                (false) => [0]
              }, acc => x => acc.add(x));
            }

            pure Matched(xs: List<Integer>, keep: Boolean): List<Integer>
              verify "a seed under a match" { ([1], true) == [1] }
              verify "the other arm" { ([1], false) == [0, 1] }
            {
              return xs.fold(match keep {
                true => []
                false => [0]
              }, acc => x => acc.add(x));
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

    /// <summary>A <c>List.Repeat</c> seed is a list builder as a literal is,
    /// so its item takes the slot's element: a narrowing item is refused as
    /// a literal's element is, and a widening one runs.</summary>
    [Fact]
    public void AListRepeatSeed_TakesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.Seed
            pure Widened(xs: List<Int32>, n: Int32): List<Int64>
              verify "the seed widens" { ([2], 1) == [1, 2] }
            {
              return xs.fold(List.Repeat(n, 1), acc => x => acc.add(x));
            }
            pure Seeded(xs: List<Int32>): List<Int32>
              verify "a literal item" { ([2]) == [1, 2] }
            {
              return xs.fold(List.Repeat(1, 1), acc => x => acc.add(x));
            }
            """);

    /// <summary>The item of a <c>List.Repeat</c> at a list slot is refused
    /// in Trulic words where the slot's element cannot hold it, as a fold's
    /// seed and at a return; the host refused both before (CS1503). The
    /// refusal points at the item.</summary>
    [Theory]
    [InlineData("List<Int32>, w: Int64", "List<Int32>", "return xs.fold(List.Repeat(w, 1), acc => x => acc.add(x));", 30,
        "an `Int64` cannot fill the `Int32` slot required here: an `Int64` holds values an `Int32` cannot. "
        + "Narrowing is never implicit here \u2014 declare the value as an `Int32` (a `let` takes an annotation), or widen the slot.")]
    [InlineData("List<Integer>", "List<Integer>", "return List.Repeat(true, 1);", 22,
        "a `Boolean` cannot fill the `Integer` slot required here: a `Boolean` is not an `Integer`, "
        + "and this language defines no conversion between them.")]
    public void AListRepeatItemTheElementRefuses_IsRefused(string parameters, string result, string body, int column, string message) =>
        AssertRefused($$"""
            module Test.Seed
            pure Build(xs: {{parameters}}): {{result}}
              verify "v" { ([1]) == [1] }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            message,
            at: (5, column));

    /// <summary>The two positions no slot types are refused in Trulic words,
    /// each naming its position and the typed spelling: the value of an
    /// unannotated <c>let</c> (a result of its <c>if</c> beside one that
    /// types as a list joins at that list, #1216), and the seed of an
    /// untargeted <c>fold</c>, direct or a result of its <c>if</c>. The refusal points at the empty
    /// list itself (<paramref name="column"/> on the body's first line), not
    /// at the <c>let</c>, the <c>if</c> or the call around it.</summary>
    [Theory]
    [InlineData("let seed = [];\n  return xs.fold(seed, acc => x => acc.add(x)).length;", "the value of a `let` that states no type", 14)]
    [InlineData("let n = xs.fold([], acc => x => acc.add(x));\n  return n.length;", "the seed of a `fold` whose result no declared list type targets", 19)]
    [InlineData("let n = xs.fold(if (xs.length > 0) { [] } else { [0] }, acc => x => acc.add(x));\n  return n.length;", "the seed of a `fold` whose result no declared list type targets", 40)]
    [InlineData("return xs.fold([], acc => x => acc.add(x)).length;", "the seed of a `fold` whose result no declared list type targets", 18)]
    public void AnEmptyListNothingTypes_IsRefused(string body, string position, int column)
    {
        var source = $$"""
            module Test.Seed
            pure Count(xs: List<Integer>): Integer
              verify "v" { ([1]) == 1 }
            {
              {{body}}
            }
            """;
        AssertRefused(
            source,
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"An empty list literal here is {position}, so it has no element type. "
            + "Write the typed empty list `List<T> { }`, or declare the type the value fills.",
            at: (5, column));
    }

    /// <summary>The silence corpus: every position that types an empty list
    /// stays quiet and runs. A return, an argument, a verify row's input, an
    /// annotated <c>let</c>, a field, an <c>example</c>, a <c>with</c> update,
    /// a typed <c>let</c> over the typed spelling, <c>==</c> against a
    /// declared operand, a <c>fold</c> seed at an alias over a list and
    /// at a variant payload — two slots that reach the fold without being a
    /// direct <c>List&lt;T&gt;</c> — and a <c>table</c> row result at a
    /// return and at an annotated <c>let</c>.</summary>
    [Fact]
    public void AnEmptyListASlotTypes_StaysQuietAndRuns() =>
        AssertRowsPass("""
            module Test.Seed

            type Items: List<Integer>

            union Held {
              Nothing
              Full(Items: List<Integer>)
            }

            shape Bag {
              Items: List<Integer>

              example Empty {
                Items: []
              }
            }

            pure Aliased(xs: List<Integer>): Items
              verify "a fold seed at an alias over a list" { ([1, 2]) == [1, 2] }
            {
              return xs.fold([], acc => x => acc.add(x));
            }

            pure Wrapped(xs: List<Integer>): Integer
              verify "a fold seed at a variant payload" { ([1, 2]) == 2 }
            {
              let held = Held.Full(xs.fold([], acc => x => acc.add(x)));
              return match held {
                Full(items) => items.length
                Nothing => 0
              };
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

            pure Rowed(c: Boolean): List<Integer>
              verify "a table row result at a return" { (true) == [] }
              verify "the other row" { (false) == [1] }
            {
              return table (c) {
                (true) => []
                (false) => [1]
              };
            }

            pure RowedLet(c: Boolean): Integer
              verify "a table row result at an annotated let" { (true) == 0 }
              verify "the other row at the let" { (false) == 1 }
            {
              let xs: List<Integer> = table (c) {
                (true) => []
                (false) => [1]
              };
              return xs.length;
            }
            """);

    /// <summary>A constant <c>map</c> callback takes the slot's element in
    /// analysis as it does in the emitter: a constant the element cannot hold
    /// is refused at the callback as at the element itself, directly and as
    /// the one leaf of a branching body that does not fit.</summary>
    [Theory]
    [InlineData("xs.map(x => true)")]
    [InlineData("xs.map(x => if (x > 0) { true } else { 0 })")]
    [InlineData("xs.map(x => table (x) {\n    (0) => 0\n    (_) => true\n  })")]
    public void AConstantMapCallbackTheElementRefuses_IsRefused(string value) =>
        AssertRefused($$"""
            module Test.Callback
            pure Flags(xs: List<Integer>): List<Integer>
              verify "v" { ([1]) == [1] }
              verify "w" { ([0]) == [0] }
            {
              return {{value}};
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `Boolean` cannot fill the `Integer` slot required here: a `Boolean` is not an `Integer`, "
            + "and this language defines no conversion between them.");

    /// <summary>A seed element the slot's element refuses is refused where
    /// the slot is an alias over a list, as at the list itself: the alias
    /// resolves to its base list before the elements are checked.</summary>
    [Fact]
    public void AWideSeedElementAtAnAliasOverAList_IsRefused() =>
        AssertRefused("""
            module Test.Seed
            type Items: List<Integer>
            pure Keep(xs: List<Integer>): Items
              verify "v" { ([1]) == [1] }
            {
              return xs.fold([true], acc => x => acc);
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `Boolean` cannot fill the `Integer` slot required here: a `Boolean` is not an `Integer`, "
            + "and this language defines no conversion between them.");

    /// <summary>An annotated <c>let</c> in a projection handler is a slot the
    /// function walk does not see: its value takes the annotation's check, so
    /// a seed element the element type refuses is refused there too.</summary>
    [Fact]
    public void AWideSeedElementInAHandlersAnnotatedLet_IsRefused() =>
        AssertRefused("""
            module Test.Seed

            union Ev {
              Bump(N: Integer)
            }

            shape Tally {
              Items: List<Integer>
            }

            projection Tally handles Ev {
              init {
                Items: [],
              }

              when Bump(e) {
                let items: List<Integer> = state.Items.fold([true], acc => x => acc);
                return state with { Items: items.add(e.N) };
              }

              verify "one bump" {
                [Ev.Bump(1)] is { Items: [1] }
              }
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `Boolean` cannot fill the `Integer` slot required here: a `Boolean` is not an `Integer`, "
            + "and this language defines no conversion between them.");

    /// <summary>An annotated <c>let</c> in a projection handler declares the
    /// type its fold fills, and the handler is a root the function walk does
    /// not see. The seed is targeted, under an <c>if</c> branch too, so the
    /// module is clean and compiles.</summary>
    [Fact]
    public void AFoldSeedInAHandlersAnnotatedLet_IsTargeted()
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Test.Seed

            union Ev {
              Bump(N: Integer)
            }

            shape Tally {
              Items: List<Integer>
            }

            projection Tally handles Ev {
              init {
                Items: [],
              }

              when Bump(e) {
                let items: List<Integer> = state.Items.fold([], acc => x => acc.add(x));
                let kept: List<Integer> = if (e.N > 0) { items.fold([], acc => x => acc.add(x)) } else { [] };
                return state with { Items: kept.add(e.N) };
              }

              verify "one bump" {
                [Ev.Bump(1)] is { Items: [1] }
              }
            }
            """)]);

        Assert.Equal("clean", outcome.Status);
    }

    /// <summary>A <c>verify … forall</c> row never reaches the host, and the host is the
    /// rule's reason, so an empty seed in one is not refused.</summary>
    [Fact]
    public void AnEmptySeedInAProofRow_IsNotRefused()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Seed
            pure Copy(xs: List<Integer>): List<Integer>
              verify "v" { ([1]) == [1] }
              verify "a copy is the list" forall (xs: List<Integer>) where xs.length <= 3 {
                (xs) == xs.fold([], acc => x => acc.add(x))
              }
            {
              return xs;
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ListLiteralNeedsElementType);
    }

    // ---------------------------------------------------------------- #1075

    /// <summary>A constant callback gives the slot's element: <c>Integer</c>,
    /// <c>Int32</c>, <c>Byte</c> and <c>Decimal</c> returns, an alias over a
    /// list and a chain of two, an alias element, a <c>table</c> and a
    /// <c>match</c> of literals, and constant arithmetic. Where no slot reaches the callback — the
    /// receiver of another call — it is the binder's <c>Integer</c>, so the
    /// chain fills a <c>List&lt;Integer&gt;</c> (and a <c>List&lt;Int32&gt;</c>
    /// slot refuses it, see
    /// <see cref="ADeclaredListAtAListSlotOfAnotherElement_IsRefused"/>); a
    /// nested <c>map</c> takes the outer slot's element as its own slot.</summary>
    [Fact]
    public void AConstantMapCallback_GivesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.Callback

            type Items: List<Integer>
            type Count: Int32
            type Base: List<Integer>
            type Outer: Base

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

            pure Aliased(xs: List<Integer>): Items
              verify "an alias over a list" { ([6, 7]) == [1, 1] }
            {
              return xs.map(x => 1);
            }

            pure Bytes(xs: List<Integer>): List<Byte>
              verify "a Byte slot" { ([6, 7]) == [1, 1] }
            {
              return xs.map(x => 1);
            }

            pure Counts(xs: List<Integer>): List<Count>
              verify "an alias element" { ([6, 7]) == [1, 1] }
            {
              return xs.map(x => 1);
            }

            pure Reversed(xs: List<Integer>): List<Integer>
              verify "a chained receiver" { ([6, 7]) == [1, 1] }
            {
              return xs.map(x => 1).reverse();
            }

            pure Nested(xss: List<List<Integer>>): List<List<Int32>>
              verify "a nested map" { ([[6], [7, 8]]) == [[0], [0, 0]] }
            {
              return xss.map(xs => xs.map(x => 0));
            }

            pure Same(xs: List<Integer>): List<Integer>
              verify "a callback that is no constant" { ([6, 7]) == [6, 7] }
            {
              return xs.map(x => x);
            }

            pure Summed(xs: List<Integer>): List<Integer>
              verify "a constant arithmetic callback" { ([6, 7]) == [3, 3] }
            {
              return xs.map(x => 1 + 2);
            }

            pure Chained(xs: List<Integer>): Outer
              verify "a chained alias over a list" { ([6, 7]) == [1, 1] }
            {
              return xs.map(x => 1);
            }
            """);

    // ---------------------------------------------------------------- #1197

    /// <summary>A <c>Some</c> at an <c>Option</c> of a list or of an
    /// <c>Option</c> lowers its payload at the payload type, so the payload is
    /// judged there as a bare value is: an empty fold seed is targeted, and
    /// each result, element and callback body the emitter writes at the
    /// payload is judged at it.</summary>
    [Fact]
    public void AContainerValuedSomePayload_RunsAtThePayloadType() =>
        AssertRowsPass("""
            module Test.ContainerSome
            pure Folded(xs: List<Integer>): Option<List<Integer>>
              verify "an empty fold seed" { ([1, 2]) == Some([1, 2]) }
            {
              return Some(xs.fold([], acc => x => acc.add(x)));
            }
            pure Branching(c: Boolean): Option<Option<Byte>>
              verify "a branching Option payload" { (true) == Some(Some(200)) }
            {
              return Some(if (c) { Some(200) } else { Some(0) });
            }
            pure Mapped(xs: List<Integer>): Option<List<Byte>>
              verify "a constant callback" { ([6, 7]) == Some([3, 3]) }
            {
              return Some(xs.map(x => 3));
            }
            """);

    [Theory]
    [InlineData("c: Boolean", "true", "Option<Option<Byte>>", "Some(if (c) { Some(300) } else { Some(0) })", 24,
        "`Some(300)` cannot fill the `Option<Byte>` slot required here: a `Byte` holds 0 to 255. "
        + "Write a value in that range, or widen the slot to an `Int32`, which holds it.")]
    [InlineData("xs: List<Integer>", "[1]", "Option<List<Byte>>", "Some([300])", 16,
        "`300` cannot fill the `Byte` slot required here: a `Byte` holds 0 to 255. "
        + "Write a value in that range, or widen the slot to an `Int32`, which holds it.")]
    [InlineData("xs: List<Integer>", "[1]", "Option<List<Byte>>", "Some(xs.map(x => 300))", 27,
        "`300` cannot fill the `Byte` slot required here: a `Byte` holds 0 to 255. "
        + "Write a value in that range, or widen the slot to an `Int32`, which holds it.")]
    [InlineData("xs: List<Integer>", "[1]", "Option<List<Int32>>", "Some(xs)", 15,
        "A value of type `List<Integer>` cannot fill the `List<Int32>` slot required here: a list converts none "
        + "of its elements, and an `Integer` element is not an `Int32` one. Declare the value as a `List<Int32>` "
        + "(a `let` takes an annotation), or declare the slot as a `List<Integer>`.")]
    public void AContainerValuedSomePayloadThePayloadRefuses_IsRefused(
        string parameters, string input, string result, string body, int column, string message) =>
        AssertRefused($$"""
            module Test.ContainerSome
            pure Wide({{parameters}}): {{result}}
              verify "none" { ({{input}}) == None }
            {
              return {{body}};
            }
            """,
            message.StartsWith('A')
                ? DiagnosticCodes.ScalarSlotTypeMismatch
                : DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            message,
            at: (5, column));

    /// <summary>An item a targeted fold's step adds to its accumulator takes
    /// the slot's element, at a bare list slot and inside a <c>Some</c>
    /// alike, each item of an <c>add</c> chain and each result of a branching
    /// step among them.</summary>
    [Fact]
    public void AnItemAFoldStepAdds_TakesTheSlotsElement() =>
        AssertRowsPass("""
            module Test.FoldStepItem
            pure Widened(xs: List<Int32>): List<Integer>
              verify "a chain in a branching step" { ([1, 2]) == [1, 2, 7] }
            {
              return xs.fold([], acc => x => if (x > 1) { acc.add(x).add(7) } else { acc.add(x) });
            }
            pure InSome(xs: List<Int32>): Option<List<Byte>>
              verify "a constant item" { ([1]) == Some([3]) }
            {
              return Some(xs.fold([], acc => x => acc.add(3)));
            }
            """);

    [Theory]
    [InlineData("List<Int32>", "xs.fold([], acc => x => acc.add(x))", 42,
        "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
        + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
        + "or widen the slot.")]
    [InlineData("Option<List<Int32>>", "Some(xs.fold([], acc => x => acc.add(x)))", 47,
        "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
        + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
        + "or widen the slot.")]
    [InlineData("List<Byte>", "xs.fold([], acc => x => acc.add(1).add(300))", 49,
        "`300` cannot fill the `Byte` slot required here: a `Byte` holds 0 to 255. "
        + "Write a value in that range, or widen the slot to an `Int32`, which holds it.")]
    [InlineData("Option<List<Byte>>", "Some(xs.fold([], acc => x => if (x > 0) { acc.add(300) } else { acc }))", 60,
        "`300` cannot fill the `Byte` slot required here: a `Byte` holds 0 to 255. "
        + "Write a value in that range, or widen the slot to an `Int32`, which holds it.")]
    [InlineData("List<Integer>", "xs.fold([], acc => x => acc.add(1.5))", 42,
        "a `Decimal` cannot fill the `Integer` slot required here: a `Decimal` holds values an `Integer` cannot. "
        + "Narrowing is never implicit here — declare the value as an `Integer` (a `let` takes an annotation), "
        + "or widen the slot.")]
    [InlineData("Option<List<Integer>>", "Some(xs.fold([], acc => x => acc.add(1.5)))", 47,
        "a `Decimal` cannot fill the `Integer` slot required here: a `Decimal` holds values an `Integer` cannot. "
        + "Narrowing is never implicit here — declare the value as an `Integer` (a `let` takes an annotation), "
        + "or widen the slot.")]
    [InlineData("List<Integer>", "xs.fold([], acc => x => acc.add(1).add(9223372036854775807 + 1))", 49,
        "`9223372036854775807 + 1` (its value is 9223372036854775808) cannot fill the `Integer` slot required here: an `Integer` holds -9223372036854775808 to 9223372036854775807. "
        + "Write a value in that range, or widen the slot to a `Decimal`, which holds it.")]
    public void AnItemAFoldStepAddsTheElementRefuses_IsRefused(string result, string body, int column, string message) =>
        AssertRefused($$"""
            module Test.FoldStepItem
            pure Wide(xs: List<Integer>): {{result}}
              verify "v" { ([1]) == {{(result.StartsWith("Option", StringComparison.Ordinal) ? "None" : "[]")}} }
            {
              return {{body}};
            }
            """,
            message.StartsWith('`')
                ? DiagnosticCodes.WholeNumberConstantOutsideSlotRange
                : DiagnosticCodes.ScalarSlotTypeMismatch,
            message,
            at: (5, column));

    /// <summary>A stored list inside <c>Option</c> layers converts none of
    /// its elements, as a bare stored list does, so a list of another
    /// built-in element is refused in both directions, a parameter and a
    /// <c>let</c> that states no type alike.</summary>
    [Theory]
    [InlineData("o: Option<List<Integer>>", "None", "Option<List<Int32>>", "return o;", "Option<List<Integer>>", "Integer", "Int32")]
    [InlineData("o: Option<List<Int32>>", "None", "Option<List<Integer>>", "return o;", "Option<List<Int32>>", "Int32", "Integer")]
    [InlineData("o: Option<Option<List<Integer>>>", "None", "Option<Option<List<Int32>>>", "return o;",
        "Option<Option<List<Integer>>>", "Integer", "Int32")]
    [InlineData("xs: List<Int32>", "[1]", "Option<List<Int32>>", "let ys = Some([1, 2]); return ys;",
        "Option<List<Integer>>", "Integer", "Int32")]
    public void AStoredListInAnOptionOfAnotherElement_IsRefused(
        string parameter, string input, string result, string body, string valueType, string valueBase, string slotBase) =>
        AssertRefused($$"""
            module Test.StoredOptionList
            pure Narrow({{parameter}}): {{result}}
              verify "v" { ({{input}}) == None }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"A value of type `{valueType}` cannot fill the `{result}` slot required here: a list converts none of its "
            + $"elements, and an `{valueBase}` element is not an `{slotBase}` one. "
            + $"Declare the value as `{result}` (a `let` takes an annotation), or declare the slot as `{valueType}`.",
            at: (5, body.LastIndexOf("return ", StringComparison.Ordinal) + 10));

    /// <summary>A whole-number constant inside a <c>Some</c> is spelled at the
    /// payload's width as a bare one is at its slot, so a sum whose value or
    /// intermediate the host's literal type cannot hold runs.</summary>
    [Fact]
    public void AConstantSomePayload_IsSpelledAtThePayloadsWidth() =>
        AssertRowsPass("""
            module Test.ConstantSome
            pure PastUlong(): Option<Decimal>
              verify "a sum past ulong" { () == Some(20000000000000000001) }
            {
              return Some(20000000000000000000 + 1);
            }
            pure PastLong(): Option<Decimal>
              verify "a sum past long" { () == Some(9223372036854775808) }
            {
              return Some(9223372036854775807 + 1);
            }
            pure ExactInt(): Option<Int32>
              verify "an intermediate past int" { () == Some(2147483647) }
            {
              return Some((2147483647 + 1) - 1);
            }
            """);

    /// <summary>Constant arithmetic past <c>long</c> beside a <c>Decimal</c>
    /// operand runs as a decimal, in arithmetic and in a comparison, an
    /// alias over <c>Decimal</c> among them.</summary>
    [Fact]
    public void ConstantArithmeticPastLongBesideADecimal_RunsAsADecimal() =>
        AssertRowsPass("""
            module Test.DecimalSibling
            type Money: Decimal
            pure Sum(d: Decimal): Decimal
              verify "a sum beside a decimal" { (0) == 9223372036854775808 }
            {
              return d + (9223372036854775807 + 1);
            }
            pure Above(d: Decimal): Boolean
              verify "a comparison with a decimal" { (0) == false }
            {
              return d > 9223372036854775807 + 1;
            }
            pure AboveMoney(m: Money): Boolean
              verify "a comparison with a decimal alias" { (Money(0)) == false }
            {
              return m > 9223372036854775807 + 1;
            }
            """);

    /// <summary>A negation of constant arithmetic nothing types folds whole,
    /// so no intermediate is the host's: the value takes the width a single
    /// literal of it takes, and the slot owner reads that width. The
    /// <c>int</c> minimum is a <c>long</c>, as the literal <c>-2147483648</c>
    /// is, so arithmetic over it keeps the binder's 64 bits, and a <c>let</c>
    /// over any of them is an <c>Integer</c> (#1211).</summary>
    [Fact]
    public void ANegatedConstantArithmetic_FoldsWhole()
    {
        AssertRowsPass("""
            module Test.NegatedFold
            pure PastInt(): Integer
              verify "a negation past int" { () == 2147483648 }
            {
              let n = -(0 - 2147483648);
              return n;
            }
            pure LongMinimum(): Integer
              verify "a negation to the long minimum" { () == -9223372036854775808 }
            {
              let n = -(9223372036854775807 + 1);
              return n;
            }
            pure NegatedMinimum(): Integer
              verify "a negation of a folded int minimum" { () == 2147483648 }
            {
              let m = -(2147483647 + 1);
              return -m;
            }
            pure BinaryMinimum(): Integer
              verify "a negation of a folded binary int minimum" { () == 2147483648 }
            {
              let n = 0 - 2147483648;
              return -n;
            }
            pure Scaled(k: Int32): Integer
              verify "a product with the int minimum" { (2) == -4294967296 }
            {
              return k * -(2147483647 + 1);
            }
            """);
        // A name of a value past `int` is the `Integer` it binds (#1211).
        foreach (var value in new[] { "-(0 - 2147483648)", "-(0 - 2147483647 - 2)" })
        {
            AssertRefused($$"""
                module Test.NegatedFold
                pure Narrow(): Int32
                  verify "v" { () == 1 }
                {
                  let n = {{value}};
                  return n;
                }
                """,
                DiagnosticCodes.ScalarSlotTypeMismatch,
                "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
                + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
                + "or widen the slot.",
                at: (6, 10));
        }
    }

    /// <summary>A constant the emitter spells as a <c>long</c>, past
    /// <c>int</c> or at the <c>int</c> minimum, makes arithmetic beside an
    /// <c>Int32</c> a <c>long</c> in the host, so the value is an
    /// <c>Integer</c>, and so is a name an unannotated <c>let</c> binds to
    /// it.</summary>
    [Fact]
    public void AConstantSpelledAsALongBesideAnInt32_IsAnInteger()
    {
        AssertRowsPass("""
            module Test.LongBeside
            pure Past(k: Int32): Integer
              verify "a constant past int" { (5) == 3000000005 }
            {
              return k + 3000000000;
            }
            pure Minimum(k: Int32): Integer
              verify "a folded int minimum" { (5) == -2147483643 }
            {
              let n = k + (0 - 2147483648);
              return n + 0;
            }
            pure Within(k: Int32): Int32
              verify "a constant within int" { (5) == 2147483647 }
            {
              let n = k + (2147483641 + 1);
              return n;
            }
            pure Payload(k: Int32): Option<Int32>
              verify "a payload converts" { (5) == Some(-2147483643) }
            {
              return Some(k + (0 - 2147483648));
            }
            """);
        foreach (var body in new[]
                 {
                     "return k + (0 - 2147483648);",
                     "return k + -2147483648;",
                     "return k + -(2147483647 + 1);",
                     "return k + 3000000000;",
                     "let n = k + (0 - 2147483648); return n;",
                     "let m = k + 3000000000; let n = m + 1; return n;",
                     "return xs.fold(k + (0 - 2147483648), acc => x => acc + x);",
                 })
        {
            AssertRefused($$"""
                module Test.LongBeside
                pure Narrow(k: Int32, xs: List<Int32>): Int32
                  verify "v" { (5, [1]) == 5 }
                {
                  {{body}}
                }
                """,
                DiagnosticCodes.ScalarSlotTypeMismatch,
                "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
                + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
                + "or widen the slot.",
                at: (5, body.LastIndexOf("return ", StringComparison.Ordinal) + 10));
        }
        AssertRefused("""
            module Test.LongBeside
            pure Mapped(xs: List<Int32>): List<Int32>
              verify "v" { ([1]) == [1] }
            {
              return xs.map(x => x + (0 - 2147483648));
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "A value of type `List<Integer>` cannot fill the `List<Int32>` slot required here: a list converts none "
            + "of its elements, and an `Integer` element is not an `Int32` one. Declare the value as a `List<Int32>` "
            + "(a `let` takes an annotation), or declare the slot as a `List<Integer>`.",
            at: (5, 10));
    }

    /// <summary>An unannotated <c>let</c> over a branch of plain numbers is
    /// the type the host joins its results at, the widest, with each constant
    /// at the width the emitter spells it: an <c>int</c> minimum beside an
    /// <c>Int32</c> is an <c>Integer</c>, and a constant within <c>int</c> is
    /// not.</summary>
    [Fact]
    public void ALetOverABranchOfNumbers_IsTheHostsJoin()
    {
        AssertRowsPass("""
            module Test.BranchLet
            pure Small(p: Boolean, i32: Int32): Int32
              verify "then" { (true, 5) == 1 }
              verify "else" { (false, 5) == 5 }
            {
              let v = if (p) { 1 } else { i32 };
              return v;
            }
            pure Wide(p: Boolean, i32: Int32): Integer
              verify "then" { (true, 5) == -2147483648 }
              verify "else" { (false, 5) == 5 }
            {
              let v = if (p) { 0 - 2147483648 } else { i32 };
              return v;
            }
            """);
        foreach (var value in new[] { "0 - 2147483648", "-(2147483647 + 1)", "-2147483648", "2147483647 + 1" })
        {
            AssertRefused($$"""
                module Test.BranchLet
                pure Narrow(p: Boolean, i32: Int32): Int32
                  verify "v" { (false, 5) == 5 }
                {
                  let v = if (p) { {{value}} } else { i32 };
                  return v;
                }
                """,
                DiagnosticCodes.ScalarSlotTypeMismatch,
                "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
                + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
                + "or widen the slot.",
                at: (6, 10));
        }
    }

    /// <summary>A fold seed whose results are intrinsic calls takes the fold's
    /// slot in each result, as the emitter threads it.</summary>
    [Fact]
    public void ABranchingIntrinsicSeed_TakesTheSlotInEachResult()
    {
        AssertRowsPass("""
            module Test.BranchSeed
            pure Pick(c: Boolean, xs: List<Int32>, ys: List<Int32>): List<Int32>
              verify "the then branch" { (true, [1], [5]) == [1] }
              verify "the else branch" { (false, [1], [5]) == [2] }
            {
              return xs.fold(if (c) { ys.map(y => 1) } else { ys.map(y => 2) }, acc => x => acc);
            }
            """);
        AssertRefused("""
            module Test.BranchSeed
            pure Wide(c: Boolean, xs: List<Int32>, ys: List<Int32>): List<Byte>
              verify "v" { (true, [1], [5]) == [1] }
            {
              return xs.fold(if (c) { ys.map(y => 300) } else { ys.map(y => 2) }, acc => x => acc);
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`300` cannot fill the `Byte` slot required here: a `Byte` holds 0 to 255. "
            + "Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            at: (5, 39));
    }

    // ---------------------------------------------------------------- #1219

    /// <summary>A folded payload compared with an Option is judged at the
    /// Option's element as a literal payload is: past its range the host
    /// cannot build it, so check refuses it in a body, a nested Option and a
    /// verify row.</summary>
    [Theory]
    [InlineData("Option<Int32>", "o == Some(2147483647 + 1)", "Some(2147483647 + 1)", "an `Int32` holds -2147483648 to 2147483647")]
    [InlineData("Option<Option<Byte>>", "o == Some(Some(200 + 100))", "Some(Some(200 + 100))", "a `Byte` holds 0 to 255")]
    public void AFoldedPayloadOutsideTheElement_IsRefused(string type, string compare, string spelled, string range)
    {
        AssertRefused($$"""
            module Test.FoldedPayload
            pure F(o: {{type}}): Boolean
              verify "v" { (None) == false }
            {
              return {{compare}};
            }
            """,
            DiagnosticCodes.OptionPayloadOutsideElementRange,
            $"`{spelled}` is compared with `{type}`; {range}, so the payload cannot fill it. Write a payload in that range.",
            at: (5, 10));
    }

    /// <summary>A verify row's expected payload is folded and judged too.</summary>
    [Fact]
    public void AFoldedExpectedPayloadOutsideTheElement_IsRefused()
    {
        AssertRefused("""
            module Test.FoldedPayload
            pure F(k: Int32): Option<Int32>
              verify "v" { (1) == Some(2147483647 + 1) }
            {
              return Some(k);
            }
            """,
            DiagnosticCodes.OptionPayloadOutsideElementRange,
            "`Some(2147483647 + 1)` is compared with `Option<Int32>`; an `Int32` holds -2147483648 to 2147483647, "
            + "so the payload cannot fill it. Write a payload in that range.",
            at: (3, 16));
    }

    /// <summary>A folded payload in range runs, on either side of the comparison.</summary>
    [Fact]
    public void AFoldedPayloadInsideTheElement_Runs()
    {
        AssertRowsPass("""
            module Test.FoldedPayload
            pure Right(o: Option<Int32>): Boolean
              verify "equal" { (Some(2)) == true }
              verify "none" { (None) == false }
            {
              return o == Some(1 + 1);
            }
            pure Left(o: Option<Byte>): Boolean
              verify "equal" { (Some(255)) == true }
            {
              return Some(200 + 55) == o;
            }
            """);
    }

    // ---------------------------------------------------------------- #1220

    /// <summary>A stored list or Option of a shape fills a slot of the trait
    /// the shape declares: the host converts its elements to the trait.</summary>
    [Fact]
    public void AStoredContainerOfAShapeAtItsTraitSlot_Runs()
    {
        AssertRowsPass("""
            module Test.StoredTrait
            trait T {
              Total: Integer
            }
            shape C : T {
              Total: Integer
              Tag: String
              example Ex { Total: 7, Tag: "c" }
            }
            pure Stored(xs: List<C>): Integer
              verify "a stored list" { ([C.Ex]) == 7 }
            {
              return Totals(xs);
            }
            pure Totals(ts: List<T>): Integer
              verify "a trait list" { ([C.Ex]) == 7 }
            {
              return ts.fold(0, acc => t => acc + t.Total);
            }
            pure InSome(xs: List<C>): Option<List<T>>
              verify "an empty list" { ([]) == Some([]) }
            {
              return Some(xs);
            }
            pure Mapped(xs: List<Integer>, c: C): Integer
              verify "a mapped list" { ([1, 2], C.Ex) == 14 }
            {
              let ts = xs.map(x => c);
              return Totals(ts);
            }
            pure Seeded(xs: List<Integer>, cs: List<C>): List<T>
              verify "a stored seed" { ([1], [C.Ex]) == [C.Ex] }
            {
              return xs.fold(cs, acc => x => acc);
            }
            pure Filtered(xs: List<Integer>, cs: List<C>): List<T>
              verify "a step over the seed's element" { ([1], [C.Ex]) == [C.Ex] }
            {
              return xs.fold(cs, acc => x => acc.filter(c => c.Tag != ""));
            }
            pure FilteredSeed(xs: List<Integer>, cs: List<C>): List<T>
              verify "a filtered stored seed" { ([1], [C.Ex]) == [C.Ex] }
            {
              return xs.fold(cs.filter(c => c.Total > 0), acc => x => acc.filter(c => c.Tag != ""));
            }
            pure SeededInSome(xs: List<Integer>, cs: List<C>): Option<List<T>>
              verify "a stored seed in a Some" { ([1], [C.Ex]) == Some([C.Ex]) }
            {
              return Some(xs.fold(cs, acc => x => acc));
            }
            pure NestedSeed(xs: List<Integer>, cs: List<C>): List<T>
              verify "a fold seeded by a fold" { ([1], [C.Ex]) == [C.Ex] }
            {
              return xs.fold(xs.fold(cs, a => y => a), acc => x => acc);
            }
            pure Payload(o: Option<C>): Option<T>
              verify "none" { (None) == None }
            {
              return o;
            }
            """);
    }

    // ---------------------------------------------------------------- Byte

    /// <summary>A <c>Byte</c> converts in no list, and a wider value never
    /// narrows into a <c>Byte</c> slot, arithmetic over a <c>Byte</c> among
    /// them, which the host computes as an <c>Int32</c>: check refuses what
    /// the host cannot compile.</summary>
    [Theory]
    [InlineData("xs: List<Byte>", "List<Int32>", "([]) == []", "xs",
        "A value of type `List<Byte>` cannot fill the `List<Int32>` slot required here: a list converts none of its elements, "
        + "and a `Byte` element is not an `Int32` one. Declare the value as a `List<Int32>` (a `let` takes an annotation), "
        + "or declare the slot as a `List<Byte>`.")]
    [InlineData("xs: List<Int32>", "List<Byte>", "([]) == []", "xs",
        "A value of type `List<Int32>` cannot fill the `List<Byte>` slot required here: a list converts none of its elements, "
        + "and an `Int32` element is not a `Byte` one. Declare the value as a `List<Byte>` (a `let` takes an annotation), "
        + "or declare the slot as a `List<Int32>`.")]
    [InlineData("o: Option<List<Byte>>", "Option<List<Int32>>", "(None) == None", "o", null)]
    [InlineData("b: Byte", "Byte", "(1) == 2", "b + 1", null)]
    [InlineData("b: Byte", "Byte", "(1) == 2", "-b", null)]
    [InlineData("xs: List<Byte>", "List<Byte>", "([1]) == [2]", "xs.map(x => x + 1)", null)]
    [InlineData("k: Int32", "Byte", "(1) == 1", "k",
        "an `Int32` cannot fill the `Byte` slot required here: an `Int32` holds values a `Byte` cannot. "
        + "Narrowing is never implicit here — declare the value as a `Byte` (a `let` takes an annotation), or widen the slot.")]
    public void AByteMismatch_IsRefused(string parameter, string result, string row, string value, string? message)
    {
        AssertRefused($$"""
            module Test.ByteSlot
            pure F({{parameter}}): {{result}}
              verify "v" { {{row}} }
            {
              return {{value}};
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            message,
            at: (5, 10));
    }

    /// <summary>A <c>Byte</c> widens into a wider scalar slot, and a literal
    /// in range fills a <c>Byte</c> slot. A hex expected value equals the
    /// <c>Byte</c> result it spells.</summary>
    [Fact]
    public void AByteAtAWiderSlot_Runs()
    {
        AssertRowsPass("""
            module Test.ByteSlot
            pure Wide(k: Byte): Int32
              verify "v" { (1) == 1 }
            {
              return k;
            }
            pure Sum(b: Byte, c: Byte): Int32
              verify "v" { (200, 100) == 300 }
            {
              let n = b + c;
              return n;
            }
            pure Long(b: Byte, k: Int64): Int64
              verify "v" { (1, 2) == 3 }
            {
              return b + k;
            }
            pure Compared(b: Byte, c: Byte): Boolean
              verify "v" { (1, 2) == true }
            {
              return b + 1 == c;
            }
            pure Hex(): Byte
              verify "a hex sum" { () == 17 }
            {
              return 0x10 + 0x01;
            }
            pure Same(k: Byte): Byte
              verify "v" { (1) == 1 }
              verify "hex" { (0xFF) == 0xFF }
              verify "hex expected" { (255) == 0xFF }
            {
              return k;
            }
            """);
    }

    // --------------------------------------------------------------- #1212

    /// <summary>A constant past <c>Int64</c> beside a whole-number operand
    /// has no host spelling, so it is refused at each arithmetic operator and
    /// at a comparison of constant arithmetic; a plain literal in a comparison
    /// stays <c>IntegerRangeAnalyzer</c>'s (<c>TRULIC2054</c>).</summary>
    [Theory]
    [InlineData("n: Integer", "Integer", "1", "n + (9223372036854775807 + 1)", "`9223372036854775807 + 1` (its value is 9223372036854775808)", "+", "an `Integer` operand")]
    [InlineData("n: Integer", "Integer", "1", "n - 9223372036854775808", "`9223372036854775808`", "-", "an `Integer` operand")]
    [InlineData("n: Int32", "Integer", "1", "n * (9223372036854775807 * 2)", "`9223372036854775807 * 2` (its value is 18446744073709551614)", "*", "an `Int32` operand, which the host widens to an `Integer`")]
    [InlineData("n: Byte", "Integer", "1", "n + (9223372036854775807 + 1)", "`9223372036854775807 + 1` (its value is 9223372036854775808)", "+", "a `Byte` operand, which the host widens to an `Integer`")]
    [InlineData("n: Integer", "Boolean", "true", "n < (9223372036854775807 + 1)", "`9223372036854775807 + 1` (its value is 9223372036854775808)", "<", "an `Integer` operand")]
    [InlineData("n: Integer", "Boolean", "true", "(9223372036854775807 + 1) == n", "`9223372036854775807 + 1` (its value is 9223372036854775808)", "==", "an `Integer` operand")]
    public void AConstantPastInt64BesideAWholeNumber_IsRefused(
        string parameter, string result, string expected, string body, string spelled, string op, string beside)
    {
        var source = $$"""
            module P.Over
            pure Over({{parameter}}): {{result}}
              verify "v" { (1) == {{expected}} }
            {
              return {{body}};
            }
            """;
        var constant = spelled.Substring(1, spelled.IndexOf('`', 1) - 1);
        var column = body.IndexOf(constant, StringComparison.Ordinal);
        AssertRefused(source,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"{spelled} cannot fill the `Integer` slot required by `{op}` beside {beside}: an `Integer` holds "
            + "-9223372036854775808 to 9223372036854775807. Write a value in that range, or make the other operand a "
            + "`Decimal`, which holds it.",
            (5, "  return ".Length + column + 1));
    }

    /// <summary>The constants a host operation holds still run: past
    /// <c>int</c> beside an <c>Int32</c>, and past <c>long</c> beside a
    /// <c>Decimal</c>.</summary>
    [Fact]
    public void AConstantTheHostHoldsBesideAnOperand_Runs() =>
        AssertRowsPass("""
            module P.Held
            pure Wide(n: Int32): Integer
              verify "v" { (1) == 2147483649 }
            {
              return n + (2147483647 + 1);
            }
            pure Real(d: Decimal): Decimal
              verify "v" { (1.0) == 9223372036854775809.0 }
            {
              return d + (9223372036854775807 + 1);
            }
            """);

    // --------------------------------------------------------------- #1213

    /// <summary>A <c>None</c> seed takes the <c>Option</c> the fold fills, at
    /// a return, an alias over one, an annotated <c>let</c>, an argument and
    /// in each result of an <c>if</c>, a <c>match</c> or both nested, and the
    /// step reads the element. A branch whose results are all <c>None</c> is
    /// typed by its slot inside another branch too.</summary>
    [Fact]
    public void ANoneSeedTakesTheOptionTheFoldFills() =>
        AssertRowsPass("""
            module P.NoneSeed
            shape Bill {
              Total: Integer
              example B { Total: 1 }
            }
            type MaybeBill: Option<Bill>
            pure G(o: Option<Bill>): Integer
              verify "v" { (None) == 0 }
            {
              return match o { Some(b) => b.Total, None => 0 };
            }
            pure Last(xs: List<Bill>): Option<Bill>
              verify "v" { ([Bill.B]) == Some(Bill.B) }
              verify "empty" { ([]) == None }
            {
              return xs.fold(None, acc => x => Some(x));
            }
            pure Aliased(xs: List<Bill>): MaybeBill
              verify "v" { ([Bill.B]) == MaybeBill(Some(Bill.B)) }
            {
              return xs.fold(None, acc => x => Some(x));
            }
            pure Annotated(xs: List<Bill>): Integer
              verify "v" { ([Bill.B]) == 1 }
            {
              let o: Option<Bill> = xs.fold(None, acc => x => Some(x));
              return G(o);
            }
            pure Argument(xs: List<Bill>): Integer
              verify "v" { ([Bill.B]) == 1 }
            {
              return G(xs.fold(None, acc => x => Some(x)));
            }
            pure Branching(xs: List<Bill>, p: Boolean): Option<Bill>
              verify "v" { ([Bill.B], true) == Some(Bill.B) }
            {
              return xs.fold(if (p) { None } else { None }, acc => x => Some(x));
            }
            pure Matched(xs: List<Bill>, k: Integer): Option<Bill>
              verify "v" { ([Bill.B], 1) == Some(Bill.B) }
              verify "other" { ([], 2) == None }
            {
              return xs.fold(match k { 1 => None, _ => None }, acc => x => Some(x));
            }
            pure Nested(xs: List<Bill>, k: Integer): Option<Bill>
              verify "v" { ([Bill.B], 1) == Some(Bill.B) }
              verify "else" { ([], 0) == None }
            {
              let o: Option<Bill> = xs.fold(if (k > 0) { match k { 1 => None, _ => None } } else { None }, acc => x => Some(x));
              return o;
            }
            pure NestedLet(k: Integer): Option<Bill>
              verify "v" { (1) == None }
              verify "else" { (0) == None }
            {
              let o: Option<Bill> = if (k > 0) { match k { 1 => None, _ => None } } else { None };
              return o;
            }
            pure Totals(xs: List<Bill>): Option<Integer>
              verify "v" { ([Bill.B]) == Some(1) }
            {
              return xs.fold(None, acc => x => Some(x.Total));
            }
            """);

    /// <summary>A <c>None</c> nothing types is refused: the host found no
    /// type for the fold (CS0411) or the <c>let</c>.</summary>
    [Theory]
    [InlineData("let r = None;", "the value of a `let` that states no type", 11)]
    [InlineData("let r = xs.fold(None, acc => x => Some(x));", "the seed of a `fold` whose result no declared `Option` type targets", 19)]
    public void ANoneNothingTypes_IsRefused(string statement, string position, int column) =>
        AssertRefused($$"""
            module P.Untyped
            pure F(xs: List<Integer>): Integer
              verify "v" { ([1]) == 1 }
            {
              {{statement}}
              return 1;
            }
            """,
            DiagnosticCodes.NoneNeedsOptionType,
            $"`None` here is {position}, so it has no payload type. Declare the `Option<T>` type the value fills.",
            (5, column));

    // --------------------------------------------------------------- #1218

    /// <summary>A stored list converts none of its elements, through any
    /// <c>Option</c> or <c>List</c> layer inside it, at a <c>let</c>, an
    /// argument, a field and inside an <c>Option</c>.</summary>
    [Theory]
    [InlineData("let y: List<Option<Integer>> = xs;", "List<Option<Int32>>", "List<Option<Integer>>", "")]
    [InlineData("let y = G(xs);", "List<Option<Int32>>", "List<Option<Integer>>", " by parameter 'ys' of function 'G'")]
    [InlineData("let y = H { Xs: xs };", "List<Option<Int32>>", "List<Option<Integer>>", " by field 'Xs' of 'H'")]
    [InlineData("let y: List<List<Integer>> = xs;", "List<List<Int32>>", "List<List<Integer>>", "")]
    [InlineData("let y: Option<List<Option<Integer>>> = Some(xs);", "List<Option<Int32>>", "List<Option<Integer>>", "")]
    public void AStoredListOfAnotherNestedElement_IsRefused(
        string statement, string value, string slot, string source) =>
        AssertRefused($$"""
            module P.Stored
            shape H {
              Xs: List<Option<Integer>>
            }
            pure G(ys: List<Option<Integer>>): Integer
              verify "v" { ([]) == 0 }
            {
              return ys.length();
            }
            pure F(xs: {{value}}): Integer
              verify "v" { ([]) == 0 }
            {
              {{statement}}
              return 0;
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"A value of type `{value}` cannot fill the `{slot}` slot required here{source}: a list converts none of its "
            + "elements, and an `Int32` element is not an `Integer` one. "
            + $"Declare the value as a `{slot}` (a `let` takes an annotation), or declare the slot as a `{value}`.",
            (13, statement.IndexOf("xs", StringComparison.Ordinal) + 3));

    /// <summary>Each result of the step of a <c>None</c>-seeded fold fills
    /// the <c>Option</c> the fold fills: a constant, a wider number, an alias
    /// element and a shape at an <c>Option</c> of its trait all run.</summary>
    [Fact]
    public void TheStepOfANoneSeedTakesTheOptionTheFoldFills() =>
        AssertRowsPass("""
            module P.NoneStep
            trait T {
              Total: Integer
            }
            shape Bill : T {
              Total: Integer
              example B { Total: 1 }
            }
            type BA: Bill
            pure Constant(xs: List<Integer>): Option<Integer>
              verify "v" { ([5]) == Some(1) }
            {
              return xs.fold(None, acc => x => Some(1));
            }
            pure Wider(xs: List<Int32>): Option<Integer>
              verify "v" { ([1]) == Some(1) }
            {
              return xs.fold(None, acc => x => Some(x));
            }
            pure Aliased(xs: List<BA>): Option<Bill>
              verify "v" { ([BA(Bill.B)]) == Some(Bill.B) }
            {
              return xs.fold(None, acc => x => Some(x));
            }
            pure Trait(xs: List<Bill>): Option<T>
              verify "v" { ([Bill.B]) == Some(Bill.B) }
            {
              return xs.fold(None, acc => x => Some(x));
            }
            pure Branching(xs: List<Integer>): Option<Integer>
              verify "v" { ([0, 7]) == Some(7) }
            {
              return xs.fold(None, acc => x => if (x > 0) { Some(x) } else { acc });
            }
            """);

    /// <summary>A step result the slot refuses is refused at the step.</summary>
    [Fact]
    public void AStepOfANoneSeedTheSlotRefuses_IsRefused() =>
        AssertRefused("""
            module P.NoneStep
            pure F(xs: List<Integer>): Option<Byte>
              verify "v" { ([]) == None }
            {
              return xs.fold(None, acc => x => Some(300));
            }
            """,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            "`Some(300)` cannot fill the `Option<Byte>` slot required here: a `Byte` holds 0 to 255. "
            + "Write a value in that range, or widen the slot to an `Int32`, which holds it.",
            (5, 36));

    // --------------------------------------------------------------- #1211

    /// <summary>An unannotated <c>let</c> over a whole-number constant is an
    /// <c>Integer</c>, as the proof reads it, so arithmetic over it runs at 64
    /// bits; a name of it still fills an <c>Int32</c> slot where its value
    /// fits, at a return, an argument, a field, a list element, a
    /// <c>Some</c> payload and an alias over <c>Int32</c>.</summary>
    [Fact]
    public void ALetOverAWholeNumberConstant_IsAnInteger() =>
        AssertRowsPass("""
            module P.LetConstant
            type Count: Int32
            shape Box {
              N: Int32
            }
            pure Id(x: Int32): Int32
              verify "v" { (1) == 1 }
            {
              return x;
            }
            pure Wide(): Integer
              verify "v" { () == 2147483648 }
            {
              let m = 2147483647;
              return m + 1;
            }
            pure Narrow(): Int32
              verify "v" { () == 1 }
            {
              let n = 1;
              return n;
            }
            pure Argument(): Int32
              verify "v" { () == 1 }
            {
              let n = 1;
              return Id(n);
            }
            pure Field(): Int32
              verify "v" { () == 1 }
            {
              let n = 1;
              let b = Box { N: n };
              return b.N;
            }
            pure Minimum(): Int32
              verify "v" { () == -2147483648 }
            {
              let n = -2147483648;
              return n;
            }
            pure Branch(p: Boolean): Int32
              verify "v" { (true) == 1 }
              verify "w" { (false) == 2 }
            {
              let v = if (p) { 1 } else { 2 };
              return v;
            }
            pure Aliased(): Count
              verify "v" { () == Count(3) }
            {
              let n = 3;
              return n;
            }
            pure Element(): List<Int32>
              verify "v" { () == [4] }
            {
              let n = 4;
              return [n];
            }
            pure Payload(): Option<Int32>
              verify "v" { () == Some(5) }
            {
              let n = 5;
              return Some(n);
            }
            pure Arithmetic(): Int32
              verify "v" { () == 1 }
            {
              let n = -2147483647;
              let m = n - n;
              return m + 1;
            }
            pure BranchArithmetic(p: Boolean): Int32
              verify "v" { (true) == 2 }
              verify "w" { (false) == 6 }
            {
              let n = if (p) { 1 } else { 2 };
              let m = if (p) { 1 } else { 4 };
              return n + m;
            }
            """);

    /// <summary>A branching let, summed 24 times and then reused down a
    /// chain, is judged by the range it spans: the sum, doubled 20 times,
    /// fits an <c>Int32</c> and runs, and the check reads none of the 2^24
    /// combinations of the terms' values one by one.</summary>
    [Fact]
    public void ManyBranchingTerms_AreJudgedByTheirRange()
    {
        var lets = "let a = if (p) { 0 } else { 1 };";
        var sum = string.Join(" + ", Enumerable.Repeat("a", 24));
        var chain = string.Join("\n  ", Enumerable.Range(0, 20).Select(i => $"let c{i + 1} = c{i} + c{i};"));
        AssertRowsPass($$"""
            module P.ManyLets
            pure F(p: Boolean): Int32
              verify "v" { (true) == 0 }
              verify "w" { (false) == 25165824 }
            {
              {{lets}}
              let c0 = {{sum}};
              {{chain}}
              return c20;
            }
            """);
    }

    /// <summary>A name of a constant an <c>Int32</c> cannot hold, arithmetic
    /// beside a value the program does not know, and arithmetic whose step
    /// overflows the <c>long</c> the host computes in, are the
    /// <c>Integer</c> the host computes.</summary>
    [Theory]
    [InlineData("let n = 2147483647;\n  return n + 1;", 10)]
    [InlineData("let n = 1;\n  return k + n;", 10)]
    [InlineData("let n = 9223372036854775807;\n  return (n + 1) - n;", 11)]
    [InlineData("let n = -9223372036854775807 - 1;\n  return -n + n;", 10)]
    [InlineData("let n = if (k > 0) { 1 } else { 2147483647 };\n  return n + 1;", 10)]
    public void ALetOverAConstantPastInt32_IsRefusedAtAnInt32(string body, int column) =>
        AssertRefused($$"""
            module P.LetConstant
            pure F(k: Int32): Int32
              verify "v" { (1) == 2 }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. "
            + "Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), "
            + "or widen the slot.",
            (6, column));

    /// <summary>A stored list of an alias element is its base's list, so it
    /// fills a list of the base and is refused at a list of another width
    /// (#1218).</summary>
    [Theory]
    [InlineData("List<Count>", "List<Integer>", true)]
    [InlineData("List<Option<Count>>", "List<Option<Integer>>", true)]
    [InlineData("List<Count>", "List<Int32>", false)]
    [InlineData("List<Int32>", "List<Count>", false)]
    public void AStoredListOfAnAliasElement_IsItsBasesList(string value, string slot, bool refused)
    {
        var source = $$"""
            module P.AliasElement
            type Count: Int32
            pure G(ys: {{slot}}): Integer
              verify "v" { ([]) == 0 }
            {
              return ys.length();
            }
            pure F(xs: {{value}}): Integer
              verify "v" { ([]) == 0 }
            {
              return G(xs);
            }
            """;
        if (refused)
            AssertRefused(source, DiagnosticCodes.ScalarSlotTypeMismatch, at: (11, 12));
        else
            AssertRowsPass(source);
    }

    /// <summary>Arithmetic over an <c>Int32</c> and an <c>Integer</c> is the
    /// wider <c>Integer</c>, whichever side the wider operand is on, so it
    /// fills no <c>Int32</c> through an inferred <c>let</c> or a <c>map</c>
    /// callback either (the host refused both, CS0266 and CS0029).</summary>
    [Theory]
    [InlineData("Int32", "let m = k + j;\n  return m;", "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), or widen the slot.")]
    [InlineData("Int32", "let n = 1;\n  let m = k + n;\n  return m;", "an `Integer` cannot fill the `Int32` slot required here: an `Integer` holds values an `Int32` cannot. Narrowing is never implicit here — declare the value as an `Int32` (a `let` takes an annotation), or widen the slot.")]
    [InlineData("List<Int32>", "return [k].map(x => x + j);", "A value of type `List<Integer>` cannot fill the `List<Int32>` slot required here: a list converts none of its elements, and an `Integer` element is not an `Int32` one. Declare the value as a `List<Int32>` (a `let` takes an annotation), or declare the slot as a `List<Integer>`.")]
    public void AnInt32BesideAnInteger_IsAnIntegerThroughALetOrACallback(string result, string body, string message) =>
        AssertRefused($$"""
            module P.Wider
            pure F(k: Int32, j: Integer): {{result}}
              verify "v" { (1, 1) == {{(result == "Int32" ? "2" : "[2]")}} }
            {
              {{body}}
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            message);
}
