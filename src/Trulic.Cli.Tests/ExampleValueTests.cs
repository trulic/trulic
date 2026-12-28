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
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-example-value-" + Guid.NewGuid().ToString("N"));

    private const string Common = """
        module Shop.Lines

        tag Secret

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
    [InlineData(true, "Less(1)", "`Less(1)` may not be a valid Positive: [redacted]", "Build failed.")]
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

            tag Secret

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
            ],
            CliCommandHarness.DiagnosticsAndVerdict(output)
                .Where(line => line.Contains("TRULIC2173", StringComparison.Ordinal))
                .Select(line => line[line.IndexOf('(', StringComparison.Ordinal)..].Replace(" on every path, so a declared rejection does not make it valid.", "", StringComparison.Ordinal))
                .OrderBy(line => int.Parse(line[1..line.IndexOf(',', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.DoesNotMatch("-7[01][0-9]", output);
    }

    /// <summary>The tag is on what the function returns, so the untagged field and the row name of the example show no
    /// sign of it.</summary>
    [Fact]
    public void AComputedProtectedValue_StaysOutOfEverySurface()
    {
        File.WriteAllText(Path.Combine(_root, "Tokens.trulic"), """
            module Shop.Tokens

            tag Secret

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
                // The proof cache is local to the machine and in no report.
                .Where(file => !file.EndsWith(".trulic", StringComparison.Ordinal) && !file.Contains("proof-cache", StringComparison.Ordinal))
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
