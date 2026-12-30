using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// What the topics of <c>trulic guide</c> state in a sentence or a table, as Trulic source. When a
/// test turns red, the language changed: correct the topic that the test names. A form between
/// <c>«</c> and <c>»</c> is one that the topic prints.
/// </summary>
public sealed partial class GuideStatementTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-guide-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>A module without the marks. The topic must print each marked form as code.</summary>
    private static string Quoting(string topic, string source) => Regex.Replace(source, "«(.*?)»", form =>
    {
        Assert.Contains($"`{form.Groups[1].Value}`", GuideCommandTests.Guide(topic).Output, StringComparison.Ordinal);
        return form.Groups[1].Value;
    });

    private static string Printed(string topic, string module) =>
        Assert.Single(GuideCommandTests.Blocks(GuideCommandTests.Guide(topic).Output),
            block => block.StartsWith($"module {module}\n", StringComparison.Ordinal));

    /// <summary>Builds the modules, each in a file with the name of the module.</summary>
    private (int Exit, string Output) Compile(IEnumerable<string> modules)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        foreach (var module in modules)
            File.WriteAllText(Path.Combine(_root, Regex.Match(module, @"^module (\S+)").Groups[1].Value + ".trulic"), module);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        return (exit, output.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("import Shop.Delivery { ShipsFree }", "ShipsFree(total)")]
    [InlineData("import Shop.Delivery", "ShipsFree(total)")]
    [InlineData("import Shop.Delivery as Rates", "Rates.ShipsFree(total)")]
    public void CheckoutUsesTheDeliveryRule(string import, string call)
    {
        var fee = GuideCommandTests.Blocks(GuideCommandTests.Guide("modules").Output)[1];
        var checkout = $"module Shop.Checkout\n\n{import}\n\n" + fee.Replace("ShipsFree(total)", call, StringComparison.Ordinal);
        var (exit, output) = Compile([Printed("modules", "Shop.Delivery"), checkout]);

        Assert.True(exit == 0, output);
    }

    [Fact]
    public void CheckoutCannotReadThePrivateThreshold()
    {
        var checkout = """
            module Shop.Checkout

            import Shop.Delivery

            pure Read(): Decimal {
                return Minimum()

                verify "threshold" { () == 50.00 }
            }
            """;
        var (exit, output) = Compile([Printed("modules", "Shop.Delivery"), checkout]);

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC2176 Shop.Checkout.trulic(6,12): 'Minimum' is private to module 'Shop.Delivery'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ReceiptMustHandleRequests()
    {
        var source = Printed("events", "Shop.Receipts").Replace("            Requested: _ => unchanged\n", "", StringComparison.Ordinal);
        var (exit, output) = Compile([source]);

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC2029 Shop.Receipts.trulic(14,9): Shape 'Receipt' does not handle fact 'Requested'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewThresholdStaysPrivateWithEmbeddedSource()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "Review.trulic"), Printed("tags", "Shop.Review"));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--docs-source", "embedded");

        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(_root, "docs", "generated", "Shop.Review.md"));
        Assert.Contains("Decides whether a payment needs manual review.", page, StringComparison.Ordinal);
        Assert.Contains("**Implementation protected.**", page, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", page, StringComparison.Ordinal);
        Assert.DoesNotContain("5001", page, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatATopicAllows_Builds()
    {
        var modules = Allowed.Select(statement => Quoting(statement.Topic, statement.Module)).Concat(
        [
            Printed("types", "Shop.Catalog"), Printed("functions", "Shop.Invoices"), Printed("capabilities", "Shop.Offers"), Printed("verification", "Shop.Discounts"),
        ]);

        var (exit, output) = Compile(modules);

        Assert.True(exit == 0, output);
        Assert.Matches(@"(?m)^  WRN TRULIC2049 Decisions\.trulic", output);
    }

    [Theory]
    [InlineData("syntax")]
    [InlineData("analysis")]
    [InlineData("proof")]
    public void WhatATopicRefuses_GivesTheDiagnostic(string step)
    {
        // An error in one step hides the errors of the next, so each step has a project of its own.
        var cases = Refused.Where(refused => refused.Step == step).ToArray();
        var (exit, output) = Compile(cases
            .Select((refused, i) => $"module Case{i}\n\nimport Shared\n\n{Quoting(refused.Topic, refused.Source)}\n").Append(Shared));

        Assert.Equal(1, exit);
        var changed = cases
            .Select((refused, i) => (refused.Topic, refused.Report, refused.Source, Found: Regex
                .Matches(output, $@"^  (?:((?:ERR|WRN) TRULIC\d{{4}}) Case{i}\.trulic\S+|(FAIL) Case{i}\.trulic\S+) (.*)$", RegexOptions.Multiline)
                .Select(line => line.Groups[1].Success ? $"{line.Groups[1].Value}: {line.Groups[3].Value}" : $"FAIL {line.Groups[3].Value}").ToArray()))
            .Where(refused => !refused.Found.Any(report => report.StartsWith(refused.Report, StringComparison.Ordinal)))
            .Select(refused => $"trulic guide {refused.Topic}: expected {refused.Report}, found\n{string.Join('\n', refused.Found)}\nfor\n{refused.Source}\n")
            .ToArray();
        Assert.True(changed.Length == 0, string.Join('\n', changed));
    }

    /// <summary>The table of <c>trulic guide mutation</c>: each gap, and the row that closes it.</summary>
    [Fact]
    public void EachRowThatTheMutationTopicAdvises_ClosesItsGap()
    {
        (string Module, string Rule, string Gap, string Rows)[] table =
        [
            ("Limit", "pure Fee(kg: Integer): Integer {\n return «kg > 20» ? 12 : 5",
                "(10) == 5\n (30) == 12",
                "(10) == 5\n (20) == 5\n (30) == 12"),
            ("Both", "pure May(a: Boolean, b: Boolean): Boolean {\n return «a && b»",
                "(a: true, b: true) == true\n (a: false, b: false) == false",
                "(a: true, b: true) == true\n (a: false, b: true) == false\n (a: true, b: false) == false"),
            ("Checks", """
                error E { Empty, Closed }
                pure Take(n: Integer, open: Boolean): Integer
                    rejects E
                    check n > 0 rejects E.Empty
                    check open rejects E.Closed
                {
                    return n
                """,
                "(1, true) == 1\n (0, true) rejects E.Empty\n (1, false) rejects E.Closed",
                "(1, true) == 1\n (0, true) rejects E.Empty\n (1, false) rejects E.Closed\n (0, false) rejects E.Empty"),
            ("Rounding", "pure Cents(value: Decimal): Decimal {\n return (value rounded HalfUp to 2).toDecimalExact()",
                "(0.121) == 0.12\n (0.127) == 0.13",
                "(0.125) == 0.13\n (0.124) == 0.12"),
            ("Exchange", "pure Profit(revenue: Decimal, cost: Decimal): Rational {\n return revenue - cost",
                "(revenue: 5.0, cost: 5.0) == 0.0",
                "(revenue: 7.0, cost: 5.0) == 2.0"),
            ("Update", "shape Bill { Paid: Boolean, Total: Decimal }\npure Pay(bill: Bill): Bill {\n return bill «with» { Paid: true }",
                "(Bill { Paid: false, Total: 1.00 }) is { Total: 1.00 }",
                "(Bill { Paid: false, Total: 1.00 }) is { Paid: true }"),
        ];
        string Module(string name, string rule, string rows) =>
            Quoting("mutation", $"module {name}\n\n{rule}\n\n verify \"x\" {{\n {rows}\n }}\n}}\n");

        var (exit, output) = Compile(table.Select(row => Module(row.Module, row.Rule, row.Gap)));

        Assert.Equal(1, exit);
        Assert.Equal(table.Select(row => row.Module).Order(StringComparer.Ordinal),
            Regex.Matches(output, @"^  ERR TRULIC3017 (\w+)\.trulic", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
                .Distinct().Order(StringComparer.Ordinal));

        (exit, output) = Compile(table.Select(row => Module(row.Module, row.Rule, row.Rows)));

        Assert.True(exit == 0, output);
    }

    [Fact]
    public void EachKindOfEvidence_HasTheNameThatTheVerificationTopicGives()
    {
        string[] modules =
        [
            Quoting("verification", """
                module Policy

                pure Approved(n: Integer): Boolean {
                    return n < 20

                    verify "cutoff" {
                        (19) == true
                        (20) == false «[#"Does the last day count?"]»
                    }
                }
                """),
            """
            module Passes

            import Policy

            pure Quote(n: Integer): Boolean {
                return Approved(n)

                verify "example" { (20) == false }
                verify "sample" forall (n) { (n) == (n < 20) }
                verify "one input" forall (n) where n == 133789 { (n) == false }
            }
            pure Same(n: Integer): Integer {
                return n

                verify "one" { (1) == 1 }
                verify "proof" forall (n) { (n) == n }
            }
            pure Sentence(text: String): String {
                return text + "."

                verify "a" { ("a") == "a." }
                verify "no answer" forall (text) { (text) != text }
            }
            """,
        ];
        (string, string)[] Names(string module) => [.. Regex
            .Matches(File.ReadAllText(Path.Combine(_root, "docs", "generated", module + ".md")), @"\*\*([^*]+)\*\* _\[([^\]]+)\]_")
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value))];

        var (exit, output) = Compile(modules);

        Assert.True(exit == 0, output);
        Assert.Equal(
            [
                ("example", "verified"), ("sample", "sampled(200)"), ("one input", "sampled(1)"),
                ("one", "verified"), ("proof", "proven"),
                ("a", "verified"), ("no answer", "refused"),
            ], Names("Passes"));
        var log = File.ReadAllText(Path.Combine(_root, "docs", "generated", "DECISIONS.md"));
        Assert.Contains("Open questions", log, StringComparison.Ordinal);
        Assert.Contains("Does the last day count?", log, StringComparison.Ordinal);

        (exit, output) = Compile([.. modules, """
            module Fails

            import Policy

            pure Quote(n: Integer): Boolean {
                return Approved(n)

                verify "example" { (20) == false }
                verify "no input" forall (n) where n > 0 && n < 1 { (n) == true }
            }
            pure Same(n: Integer): Integer {
                return n

                verify "one" { (1) == 1 }
                verify "limit" forall (n) { (n) <= 10 }
            }
            """]);

        Assert.Equal(1, exit);
        Assert.Equal([("example", "verified"), ("no input", "unverified"), ("one", "verified"), ("limit", "failed")], Names("Fails"));
        Assert.Matches(@"(?m)^  ERR TRULIC3007 Fails\.trulic\S+ Forall claim 'no input'", output);
        Assert.Contains("counter-example: n = 11", output, StringComparison.Ordinal);
        var topic = GuideCommandTests.Guide("verification").Output;
        Assert.All(["verified", "proven", "sampled(N)", "failed", "unverified", "refused"],
            name => Assert.Contains($"`{name}`", topic, StringComparison.Ordinal));
    }

    [Fact]
    public void ANumberWithoutALimit_FailsAlthoughItsRowsPass()
    {
        var (exit, output) = Compile(
        [
            Quoting("traps", """
                module Doubles

                pure Twice(n: Integer): Integer {
                    return «n * 2»

                    verify "twice" {
                        (1) == 2
                        (3) == 6
                    }
                }
                """),
            Quoting("functions", """
                module Rounds

                pure Cents(value: Rational): Decimal {
                    return (value «rounded HalfUp to 2»)«.toDecimalExact()»

                    verify "cents" {
                        (0.125) == 0.13
                        (0.124) == 0.12
                    }
                }
                """),
        ]);

        Assert.Equal(1, exit);
        Assert.Equal([("Doubles.Twice", "ArithmeticOverflow"), ("Rounds.Cents", "NonRepresentableConversion")],
            Regex.Matches(output, @"^Explore (\S+): .*Defect, (\w+)", RegexOptions.Multiline)
                .Select(match => (match.Groups[1].Value, match.Groups[2].Value)));
        Assert.DoesNotContain("ERR", output, StringComparison.Ordinal);
    }
}
