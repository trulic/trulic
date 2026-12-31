using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The build reads each example and each <c>init { … }</c> seed whose value it does not compute, also when the record
/// declares no check: a value it builds on the way can fail a check or throw (ADR-0042). A failed check is
/// <c>TRULIC2173</c> and any other throw is <c>TRULIC3020</c>. A tag that redacts keeps the value out of every surface.
/// </summary>
public sealed class ExampleValueTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-example-value_" + Guid.NewGuid().ToString("N"));

    private const string Common = """
        module Shop.Lines

        tag Secret redacts

        type Positive: Integer
            check value > 0 rejects NotPositive("a count is positive")

            verify "positive" {
                (1) == 1
                (0) rejects NotPositive
            }

        pure Less(n: Integer): Integer {
            return n - 7234568

            verify "less" { (7234569) == 1 }
        }

        pure Huge(n: Integer): Integer {
            return n * 9223372036854775807

            verify "huge" { (1) == 9223372036854775807 }
        }

        pure Same(n: Positive): Integer {
            return n

            verify "same" { (3) == 3 }
        }

        union Payment {
            Paid(Amount: Positive)
            Free
        }

        shape Box { Count: Positive }


        """;

    // The example is on line 42 of the module.
    private const string Example = """
        shape Line {
            TAGItem: TYPE
            Other: Integer

            example Sample { Item: VALUE, Other: 1 }
        }
        """;

    // The seed is on line 43 of the module.
    private const string Seed = """
        shape Line {
            TAGItem: TYPE
            Other: Integer

            transitions {
                init { Item: VALUE, Other: 1 }

                Bump: _ => with { Other: 2 }

                verify "bump" { Bump(Line { Item: VALID, Other: 1 }) is { Other: 2 } }
            }
        }
        """;

    public ExampleValueTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] }, "diagnostics": { "TRULIC9001": "none" } }""");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Positive", "Less(1)")]
    [InlineData("List<Positive>", "[1, Less(1)]")]
    [InlineData("Option<Positive>", "Some(Less(1))")]
    [InlineData("Payment", "Payment.Paid(Less(1))")]
    [InlineData("Box", "Box { Count: Less(1) }")]
    [InlineData("Integer", "Same(Less(1))")]
    public void AnExampleThatBuildsAnInvalidValue_FailsTheBuild(string type, string value)
    {
        Write(Example, type, value);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                "  ERR TRULIC2173 Lines.trulic(42,5): example `Sample` holds no valid Positive: Value '-7234567' is not a valid Positive: a count is positive (Parameter 'value'). "
                    + "The build read it, and it fails on every read, so a declared rejection does not make it valid.",
                "Build failed.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    [Theory]
    [InlineData(false, 42, 5, "example `Sample`")]
    [InlineData(true, 43, 16, "the `init { … }` seed")]
    public void AValueThatThrows_FailsTheBuild(bool seed, int line, int column, string what)
    {
        Write(seed ? Seed : Example, "Integer", "Huge(2)");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                $"  ERR TRULIC3020 Lines.trulic({line},{column}): {what} could not be evaluated when the build ran: Arithmetic operation resulted in an overflow.",
                "Build failed.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public void AGenericSeedWithoutChecks_MustNotOverflow(int input, int expectedExit)
    {
        File.WriteAllText(Path.Combine(_root, "Lines.trulic"), Common + $$"""
            shape Slot<T> {
                Held: Option<T>
                Count: Integer

                transitions {
                    init { Held: None, Count: Huge({{input}}) }

                    Reset: _ => with { Count: 1 }

                    verify "reset" { Reset(Slot<Integer> { Held: None, Count: 3 }) is { Count: 1 } }
                }
            }
            """);

        var (exit, output) = Compile();

        Assert.Equal(expectedExit, exit);
        var page = File.ReadAllLines(Path.Combine(_root, "docs/generated/Shop.Lines.md"));
        Assert.Equal(["- **Create:** A generic record has no `Initial` property. Direct `Parse` and JSON creation return `CreationNotAllowed`."],
            page.Where(line => line.StartsWith("- **Create:**", StringComparison.Ordinal)));
        Assert.Equal(expectedExit == 0 ? ["Build passed."] : new[]
        {
            "  ERR TRULIC3020 Lines.trulic(43,16): `Slot` is generic and has no `Initial` for its `init { … }` seed. "
                + "Z3 cannot rule out overflow, division by zero or an inexact conversion.",
            "Build failed.",
        }, CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    /// <summary>The gate names the field of the seed, so the run does not report the same mistake again.</summary>
    [Fact]
    public void ASeedTheGateRejects_IsOneError()
    {
        Write(Seed, "Positive", "Less(1)");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                "  ERR TRULIC3020 Lines.trulic(43,22): `Less(1)` may not be a valid Positive: Z3 found it can be -7234567, which fails `value > 0` (Positive.NotPositive).",
                "Build failed.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    /// <summary>The run does not say which value failed. Where the gate left a value of the type open, in the seed or in a
    /// function it calls, that value can be the one, so the run's error stays.</summary>
    [Theory]
    [InlineData("Size", "", "TRULIC3020 (52,23)", "TRULIC3020 (52,42)", "TRULIC2173 (52,16)")]
    [InlineData("Made", """


        pure Made(s: String): Positive {
            return Size(s)

            verify "made" { ("x") == 1 }
        }
        """, "TRULIC3020 (61,12)", "TRULIC3020 (52,42)", "TRULIC2173 (52,16)")]
    public void ASeedWithAValueTheGateLeftOpen_KeepsTheErrorOfTheRun(string called, string caller, params string[] errors)
    {
        File.WriteAllText(Path.Combine(_root, "Lines.trulic"), Common + $$"""
            pure Size(s: String): Integer {
                return s.contains("x") ? 1 : 0

                verify "size" {
                    ("x") == 1
                    ("a") == 0
                }
            }

            shape Line {
                First: Positive
                Second: Positive

                transitions {
                    init { First: {{called}}("a"), Second: Less(1) }

                    Bump: _ => with { Second: 2 }

                    verify "bump" { Bump(Line { First: 1, Second: 1 }) is { Second: 2 } }
                }
            }
            """ + caller + "\n");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            errors.Order(StringComparer.Ordinal),
            CliCommandHarness.DiagnosticsAndVerdict(output)
                .Where(line => line.StartsWith("  ERR ", StringComparison.Ordinal))
                .Select(line => line["  ERR ".Length..(line.IndexOf(')', StringComparison.Ordinal) + 1)].Replace("Lines.trulic", "", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal));
        Assert.Contains("the `init { … }` seed holds no valid Positive: Value '0' is not a valid Positive", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "Positive", "Less(7234570)")]
    [InlineData(false, "List<Positive>", "[1, Less(7234570)]")]
    [InlineData(false, "Integer", "Less(1)")]
    [InlineData(true, "Positive", "Less(7234570)")]
    [InlineData(true, "Integer", "Less(1)")]
    public void AComputedValueThatIsValid_IsARowOfTheRun(bool seed, string type, string value)
    {
        Write(seed ? Seed : Example, type, value);

        var (exit, output) = Compile("-v");

        Assert.Equal(["Build passed."], CliCommandHarness.DiagnosticsAndVerdict(output));
        Assert.Equal(0, exit);
        Assert.Contains(seed ? "init_Line" : "example_Line_Sample", output, StringComparison.Ordinal);
    }

    /// <summary>Nothing is left for a run to find in a value the build computed.</summary>
    [Fact]
    public void AConstantExample_IsNoRowOfTheRun()
    {
        Write(Example, "Payment", "Payment.Paid(3)");

        var (exit, output) = Compile("-v");

        Assert.Equal(["Build passed."], CliCommandHarness.DiagnosticsAndVerdict(output));
        Assert.Equal(0, exit);
        Assert.DoesNotContain("example_Line_Sample", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "Less(1)", "example `Sample` holds no valid Positive. "
        + "The build read it, and it fails on every read, so a declared rejection does not make it valid.", "Build failed.")]
    [InlineData(false, "-7234567", "This value is not a valid Positive: it fails `value > 0` (Positive.NotPositive). "
        + "The value fails on every path, so a declared rejection does not make it valid.", "Build aborted due to compilation errors.")]
    [InlineData(true, "-7234567", "This value is not a valid Positive: it fails `value > 0` (Positive.NotPositive). "
        + "The value fails on every path, so a declared rejection does not make it valid.", "Build aborted due to compilation errors.")]
    [InlineData(true, "Less(1)", "This value may not be a valid Positive: [redacted]", "Build failed.")]
    public void AProtectedValue_StaysOutOfEverySurface(bool seed, string value, string message, string verdict)
    {
        Write(seed ? Seed : Example, "Positive", value, tag: "@Secret ");

        var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");

        Assert.Equal(1, exit);
        var lines = CliCommandHarness.DiagnosticsAndVerdict(output);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("  ERR TRULIC", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("): " + message, lines[0], StringComparison.Ordinal);
        Assert.Equal(verdict, lines[1]);
        AssertHidden("-7234567", output);
    }

    /// <summary>A tag hides a constant wherever it goes into the tagged field or parameter, also inside a record the
    /// message quotes. The untagged field beside it keeps its value.</summary>
    [Fact]
    public void AProtectedSlot_HidesTheConstantItTakes()
    {
        File.WriteAllText(Path.Combine(_root, "Cards.trulic"), """
            module Shop.Cards

            tag Secret redacts

            type Pin: Integer
                check value > 0 rejects Bad

            shape Card {
                @Secret Code: Pin
                @Secret Sum: Integer
                Tries: Pin

                check Sum > 0 rejects BadSum
            }

            union Key {
                Empty
                Coded(@Secret Code: Pin)
            }

            shape Wallet {
                Main: Card
                Rest: List<Card>

                example Nested { Main: Card { Code: -701, Sum: 1, Tries: -1 }, Rest: [] }

                transitions {
                    init { Main: Card { Code: -702, Sum: 1, Tries: 1 }, Rest: [] }

                    Path: _ => with { Main.Code: -703 }
                    Rebuild: _ => with { Main.Sum: -704 }
                }
            }

            pure Open(code: @Secret Pin): Boolean {
                return code.Value > 5
            }

            pure Uses(card: Card, cards: List<Card>, n: Integer): Boolean {
                let copied = card with { Code: -705, Tries: -2 }
                let quoted = Card { Code: 1, Sum: -706, Tries: 1 }
                let shown = Card { Code: 1, Sum: n, Tries: -3 }
                let key = Key.Coded(-707)
                let named = Key.Coded { Code: -708 }
                let bare = Coded { Code: -709 }
                return Open(-710)
            }

            pure Late(): Card {
                let step: Pin = -711
                return Card { Code: step, Sum: 1, Tries: 1 }
            }

            pure Issue(): @Secret Pin {
                return -712
            }

            pure Over(n: Integer, limit: @Secret Integer): Boolean {
                return n > limit
            }

            type Big: Integer
                check value > 0 && Over(value, -713) rejects Small

            pure Grow(): Big {
                return -4
            }

            pure Both(code: @Secret Pin, n: Integer): Integer {
                return n

                verify "each" forall (n) { (-714, n) == n }
            }
            """);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        const string Alias = "is not a valid Pin: it fails `value > 0` (Pin.Bad). The value fails";
        const string Record = "is not a valid Card: it fails `Sum > 0` (Card.BadSum). The fields it sets fail";
        Assert.Equal(
            [
                $"(25,41): This value {Alias}",
                $"(25,62): -1 {Alias}",
                $"(28,35): This value {Alias}",
                $"(30,38): This value {Alias}",
                $"(31,30): This value, which `Rebuild`'s `with {{ … }}` rebuilds, {Record}",
                $"(40,36): This value {Alias}",
                $"(40,49): -2 {Alias}",
                $"(41,18): This value {Record}",
                $"(42,48): -3 {Alias}",
                $"(43,25): This value {Alias}",
                $"(44,35): This value {Alias}",
                $"(45,30): This value {Alias}",
                $"(46,17): This value {Alias}",
                $"(50,21): This value {Alias}",
                $"(55,12): This value {Alias}",
                "(66,12): -4 is not a valid Big: it fails `value > 0 && Over(value, [redacted])` (Big.Small). The value fails",
                $"(72,33): This value {Alias}",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output)
                .Where(line => line.Contains("TRULIC2173", StringComparison.Ordinal))
                .Select(line => line[line.IndexOf('(', StringComparison.Ordinal)..].Replace(" on every path, so a declared rejection does not make it valid.", "", StringComparison.Ordinal))
                .OrderBy(line => int.Parse(line[1..line.IndexOf(',', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.DoesNotMatch("-7[01][0-9]", output);
    }

    /// <summary>The landing gate quotes the source of a value that Z3 does not prove. A tag hides that source in the error,
    /// in the claim and in the remedies, also when the claim comes from the proof cache. A bare name states no value, and an
    /// untagged field keeps its text.</summary>
    [Fact]
    public void AProtectedSlot_HidesTheSourceTheGateCannotProve()
    {
        File.WriteAllText(Path.Combine(_root, "Cards.trulic"), """
            module Shop.Cards

            tag Secret redacts

            type Pin: Integer
                check value > 0 rejects Bad

            pure Echo(n: Integer): Integer {
                return n

                verify "echo" { (1) == 1 }
            }

            pure Size(s: String): Integer {
                return s.contains("x") ? 1 : 0

                verify "size" {
                    ("x") == 1
                    ("a") == 0
                }
            }

            shape Card {
                @Secret Code: Pin
                @Secret Sum: Integer
                Tries: Pin

                check Sum > 0 rejects BadSum
            }

            union Key {
                Empty
                Coded(@Secret Code: Pin)
            }

            shape Safe {
                @Secret Code: Pin
                @Secret Sum: Integer
                Main: Card

                check Sum > 0 rejects BadSum

                transitions {
                    init { Code: Echo(-7000000001), Sum: 1, Main: Card { Code: 1, Sum: 1, Tries: 1 } }

                    Change: _ => with { Sum: Echo(-7000000002) }
                    Swap: _ => with { Code: Echo(-7000000003) }
                    Nested: _ => with { Main.Sum: Echo(-7000000004) }
                    Read: _ => with { Sum: Size("7000000005") }

                    verify "swap" { Swap(Safe { Code: 1, Sum: 1, Main: Card { Code: 1, Sum: 1, Tries: 1 } }) is { Sum: 1 } }
                }
            }

            shape Boxed<T> {
                @Secret Sum: Integer
                Item: Option<T>

                check Sum > 0 rejects BadSum

                transitions {
                    init { Sum: Size("7000000006: a"), Item: None }

                    Clear: _ => with { Item: None }
                }
            }

            pure Open(code: @Secret Pin): Boolean {
                return code.Value > 5

                verify "open" { (9) == true }
            }

            pure Field(n: Integer): Card {
                return Card { Code: n - 7000000007, Sum: 1, Tries: Echo(-12) }

                verify "field" { (1) is { Tries: 1 } }
            }

            pure Whole(): Card {
                return Card { Code: 1, Sum: Echo(-7000000008), Tries: 1 }

                verify "whole" { () is { Tries: 1 } }
            }

            pure Payload(): Key {
                return Key.Coded(Echo(-7000000009))

                verify "payload" { () == Empty }
            }

            pure Argument(): Boolean {
                return Open(Echo(-7000000010))

                verify "argument" { () == true }
            }

            pure Unread(): Card {
                return Card { Code: Size("7000000011"), Sum: 1, Tries: 1 }

                verify "unread" { () is { Tries: 1 } }
            }

            pure Local(): Card {
                let step: Pin = Echo(-7000000012)
                return Card { Code: step, Sum: 1, Tries: 1 }

                verify "local" { () is { Tries: 1 } }
            }

            pure Issue(): @Secret Pin {
                return Echo(-7000000013)

                verify "issue" { () == 1 }
            }

            pure Named(n: Integer): Card {
                return Card { Code: n, Sum: 1, Tries: 1 }

                verify "named" { (1) is { Tries: 1 } }
            }

            pure Step(): Card {
                let step = Echo(-7000000014)
                return Card { Code: step, Sum: 1, Tries: 1 }

                verify "step" { () is { Tries: 1 } }
            }
            """);

        var (exit, output) = Compile();
        var (warmExit, warm) = Compile();

        Assert.Equal((1, 1), (exit, warmExit));
        Assert.Equal(
            [
                "(44,22): This value may not be a valid Pin: [redacted]",
                "(46,29): `Change`'s `with { … }` may not be a valid Safe: [redacted]",
                "(47,33): This value may not be a valid Pin: [redacted]",
                "(48,29): This value, which the `with` rebuilds, may not be a valid Card: [redacted]",
                "(49,27): cannot prove that `Read`'s `with { … }` is a valid Safe: [redacted]",
                "(62,16): `Boxed` is generic and has no `Initial` for its `init { … }` seed. [redacted].",
                "(75,25): This value may not be a valid Pin: [redacted]",
                "(75,56): `Echo(-12)` may not be a valid Pin: [redacted]",
                "(81,12): This value may not be a valid Card: [redacted]",
                "(87,22): This value may not be a valid Pin: [redacted]",
                "(93,17): This value may not be a valid Pin: [redacted]",
                "(99,25): cannot prove that this value is a valid Pin: [redacted]",
                "(105,21): This value may not be a valid Pin: [redacted]",
                "(112,12): This value may not be a valid Pin: [redacted]",
                "(118,25): `n` may not be a valid Pin: [redacted]",
                "(125,25): `step` may not be a valid Pin: [redacted]",
            ],
            Landings(output));
        Assert.Equal(WithoutTime(output), WithoutTime(warm));
        AssertHidden("700000", output);
    }

    /// <summary>The remedies of a record name the check that Z3 found failing, also when the claim comes from the proof
    /// cache.</summary>
    [Fact]
    public void ACachedLanding_KeepsItsRemedies()
    {
        File.WriteAllText(Path.Combine(_root, "Cards.trulic"), """
            module Shop.Cards

            shape Card {
                Low: Integer
                High: Integer

                check Low > 0 rejects BadLow
                check High > 0 rejects BadHigh
            }

            pure Make(n: Integer): Card {
                return Card { Low: 1, High: n }

                verify "make" { (1) is { High: 1 } }
            }
            """);

        var (_, output) = Compile();
        var (_, warm) = Compile();

        Assert.Equal(["(12,12): `Card { Low: 1, High: n }` may not be a valid Card: Z3 found that for n = 0 it fails `High > 0` (Card.BadHigh)."], Landings(output));
        Assert.Contains("1) guard the landing with `if (n > 0) { … }`;", output, StringComparison.Ordinal);
        Assert.Equal(WithoutTime(output), WithoutTime(warm));
    }

    private static IEnumerable<string> Landings(string output) =>
        CliCommandHarness.DiagnosticsAndVerdict(output)
            .Where(line => line.Contains("TRULIC3020", StringComparison.Ordinal))
            .Select(line => line[line.IndexOf('(', StringComparison.Ordinal)..])
            .OrderBy(line => int.Parse(line[1..line.IndexOf(',', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The lines of <paramref name="output"/> without the time of the run, which also sets the width of the
    /// summary table.</summary>
    private static IEnumerable<string> WithoutTime(string output) =>
        output.Split('\n').Where(line => !line.Contains("│ Time", StringComparison.Ordinal))
            .Select(line => System.Text.RegularExpressions.Regex.Replace(line, "[ ─]+", " "));

    /// <summary>The tag is on what the function returns, so the untagged field and the row name of the example show no
    /// sign of it.</summary>
    [Fact]
    public void AComputedProtectedValue_StaysOutOfEverySurface()
    {
        File.WriteAllText(Path.Combine(_root, "Tokens.trulic"), """
            module Shop.Tokens

            tag Secret redacts

            type Positive: Integer
                check value > 0 rejects NotPositive

                verify "positive" {
                    (1) == 1
                    (0) rejects NotPositive
                }

            pure Token(n: Integer): @Secret Integer {
                return n - 7234568

                verify "token" { (7234569) == 1 }
            }

            shape Line {
                Item: Positive

                example Sample { Item: Token(1) }
            }
            """);

        var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                "  ERR TRULIC2173 Tokens.trulic(22,5): example `Sample` holds no valid Positive. "
                    + "The build read it, and it fails on every read, so a declared rejection does not make it valid.",
                "Build failed.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output));
        AssertHidden("-7234567", output);
    }

    /// <summary>The tag is on a field of an item, which the update reaches through a position in the list.</summary>
    [Fact]
    public void AProtectedValueWrittenThroughAnIndex_StaysOutOfEverySurface()
    {
        File.WriteAllText(Path.Combine(_root, "Wallets.trulic"), """
            module Shop.Wallets

            tag Secret redacts

            type Pin: Integer
                check value > 0 rejects NotPositive

                verify "positive" {
                    (1) == 1
                    (0) rejects NotPositive
                }

            pure Less(n: Integer): Integer {
                return n - 7234568

                verify "less" { (7234569) == 1 }
            }

            shape Card { @Secret Pin: Pin }

            shape Wallet { Cards: List<Card> }

            pure Change(w: Wallet): Wallet {
                if (w.Cards.Length == 0) { return w }
                return w with { Cards[0].Pin: Less(1) }

                verify "no card" { (Wallet { Cards: [] }) is { Cards: [] } }
            }
            """);

        var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");

        Assert.Equal(1, exit);
        Assert.Equal(["(25,35): This value may not be a valid Pin: [redacted]"], Landings(output));
        AssertHidden("-7234567", output);
    }

    /// <summary>The gate's error stands in for the run's in the full build. A focused check runs no gate, so it still has to
    /// report the seed after that build, and not reuse its row as a current result.</summary>
    [Fact]
    public void ASeedTheGateRejects_FailsAFocusedCheckToo()
    {
        Write(Seed, "Positive", "Less(1)", tag: "@Secret ");
        Compile();

        var (exit, output) = CliCommandHarness.RunIn<CheckCommand>(_root, "check");

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                "  ERR TRULIC2173 Lines.trulic(43,16): the `init { … }` seed holds no valid Positive. "
                    + "The build read it, and it fails on every read, so a declared rejection does not make it valid.",
            ],
            output.Split('\n').Where(line => line.StartsWith("  ERR ", StringComparison.Ordinal)));
        Assert.Contains("Check failed.", output, StringComparison.Ordinal);
        AssertHidden("-7234567", output);
    }

    private void AssertHidden(string value, string output) =>
        Assert.All(
            Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
                .Where(file => !file.EndsWith(".trulic", StringComparison.Ordinal))
                .Select(file => (Name: Path.GetFileName(file), Text: File.ReadAllText(file)))
                .Append((Name: "output", Text: output)),
            surface => Assert.False(surface.Text.Contains(value, StringComparison.Ordinal), $"{surface.Name} shows it"));

    private (int ExitCode, string Output) Compile(params string[] args) =>
        CliCommandHarness.RunIn<CompileCommand>(_root, "compile", ["--no-explore", .. args]);

    private void Write(string subject, string type, string value, string tag = "") =>
        File.WriteAllText(
            Path.Combine(_root, "Lines.trulic"),
            Common + subject.Replace("TAG", tag, StringComparison.Ordinal).Replace("TYPE", type, StringComparison.Ordinal)
                .Replace("VALUE", value, StringComparison.Ordinal)
                .Replace("VALID", type == "Positive" ? "3" : "4", StringComparison.Ordinal) + "\n");
}
