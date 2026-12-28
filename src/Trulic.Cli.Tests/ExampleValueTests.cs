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
            check value > 0 rejects NotPositive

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
                "  ERR TRULIC2173 Lines.trulic(42,5): example `Sample` holds no valid Positive: Value '-7234567' is not a valid Positive (Parameter 'value'). "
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
    public void AProtectedValue_StaysOutOfEverySurface(bool seed, string value, string message, string verdict)
    {
        Write(seed ? Seed : Example, "Positive", value, tag: "@Secret ");

        var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");

        Assert.Equal(1, exit);
        var lines = CliCommandHarness.DiagnosticsAndVerdict(output);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("  ERR TRULIC2173 Lines.trulic(", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("): " + message, lines[0], StringComparison.Ordinal);
        Assert.Equal(verdict, lines[1]);
        Assert.All(
            Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
                .Where(file => !file.EndsWith(".trulic", StringComparison.Ordinal))
                .Select(file => (Name: Path.GetFileName(file), Text: File.ReadAllText(file)))
                .Append((Name: "output", Text: output)),
            surface => Assert.False(surface.Text.Contains("-7234567", StringComparison.Ordinal), $"{surface.Name} shows it"));
    }

    private (int ExitCode, string Output) Compile(params string[] args) =>
        CliCommandHarness.RunIn<CompileCommand>(_root, "compile", ["--no-explore", .. args]);

    private void Write(string subject, string type, string value, string tag = "") =>
        File.WriteAllText(
            Path.Combine(_root, "Lines.trulic"),
            Common + subject.Replace("TAG", tag, StringComparison.Ordinal).Replace("TYPE", type, StringComparison.Ordinal)
                .Replace("VALUE", value, StringComparison.Ordinal)
                .Replace("VALID", type == "Positive" ? "3" : "4", StringComparison.Ordinal) + "\n");
}
