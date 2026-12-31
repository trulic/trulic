using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Trulic.Testing;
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
        var docs = Path.Combine(_root, "docs", "generated");
        var page = File.ReadAllText(Path.Combine(docs, "Shop.Delivery.md"));
        Assert.Contains("> The shop pays for delivery on orders of 50.00 or more.", page, StringComparison.Ordinal);
        Assert.Contains("Use the total after discounts.", page, StringComparison.Ordinal);
        Assert.Equal(
            [
                "## delivery-minimum",
                "- **Shop.Checkout** — verification `Fee` / verify `delivery at checkout` — verified",
                "- **Shop.Delivery** — verification `ShipsFree` / verify `the threshold counts` — verified",
            ],
            File.ReadLines(Path.Combine(docs, "REQUIREMENTS.md")).Where(line => line.StartsWith("## ", StringComparison.Ordinal)
                || line.StartsWith("- ", StringComparison.Ordinal)));
    }

    [Fact]
    public void CheckoutCannotReadThePrivateThreshold()
    {
        var checkout = """
            module Shop.Checkout

            import Shop.Delivery

            pure Read(): Decimal {
                return Minimum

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
    public void OnlyTheLiveReceiptRowChecksTheOutgoingAmount()
    {
        var source = Printed("events", "Shop.Receipts").Replace(
            "emits ReceiptEvent.Added(amount)", "emits ReceiptEvent.Added(0.00)", StringComparison.Ordinal);
        var (exit, output) = Compile([source]);
        Assert.Equal(1, exit);
        Assert.Equal(["2"], Regex.Matches(output, @"(?m)^  FAIL .*? Receipt .*? row (\d+)").Select(m => m.Groups[1].Value));
    }

    [Theory]
    [InlineData("Captured(OrderId)", "Captured(Id)", "Wrong state for Shop.Settlement.Order(1)", 2)]
    [InlineData("Order { Id: 1, Status: OrderState.Open },", "", "Missing recipient", 1)]
    public void CaptureChecksTheActualOrderAfterDelivery(string original, string change, string failure, int id)
    {
        var source = Printed("transactions", "Shop.Settlement").Replace(original, change, StringComparison.Ordinal);
        var (exit, output) = Compile([source]);
        Assert.Equal(1, exit);
        Assert.Contains($"actual   {failure}\n       Shop.Settlement.CaptureEvent.Captured → Shop.Settlement.Order({id})\n",
            output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tag Contact propagates", "\"Ada\"")]
    [InlineData("tag Contact propagates redacts", "[redacted]")]
    public void TheBadgeExamplesHideNamesOnlyWithRedaction(string tag, string shown)
    {
        var source = Printed("governance", "Shop.Badges").Replace("tag Contact propagates", tag, StringComparison.Ordinal);
        var (exit, output) = Compile([source]);
        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(_root, "docs", "generated", "Shop.Badges.md"));
        Assert.Equal([shown, shown], Regex.Matches(page, @"(?m)^  - `([^`]+)` (?:==|is) ").Select(m => m.Groups[1].Value));
        if (shown == "[redacted]")
            Assert.DoesNotContain("Ada", page, StringComparison.Ordinal);
    }

    [Fact]
    public void BadgeBlocksBothTheFieldAndTheReturn()
    {
        var source = Printed("governance", "Shop.Badges");
        var (exit, output) = Compile([source.Replace("DisplayName(name)", "name.Trim", StringComparison.Ordinal)]);
        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC2235", output, StringComparison.Ordinal);
        Assert.Contains("Tag '@Contact' blocks flow to '@Public' on 'Badge.Label'.", output, StringComparison.Ordinal);

        var leaking = source.Replace("return \"Member\"", "return _name.Trim", StringComparison.Ordinal);
        (exit, output) = Compile([leaking]);
        Assert.Equal(1, exit);
        Assert.Contains("Tag '@Contact' blocks flow to '@Public' on 'DisplayName.return'.", output, StringComparison.Ordinal);

        (exit, output) = Compile([leaking.Replace(" blocks [Public]", "", StringComparison.Ordinal)]);
        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC2046", output, StringComparison.Ordinal);
        Assert.Contains("violates the declassification contract of function 'DisplayName'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void LabelPrinterUsesTheEncodingLibraryAndMustAccountForItsFaults()
    {
        var blocks = GuideCommandTests.Blocks(GuideCommandTests.Guide("stdlib").Output);
        foreach (var file in new[] { "Encoding.trulic", "Encoding.impl.cs" })
            File.Copy(Path.Combine(GoldenFile.RepoRoot(), "stdlib", file), Path.Combine(_root, file));
        var labels = blocks[0].Replace("module Shop.Labels", "module Shop.Labels\n\nimport Standard.Encoding { ToHex }", StringComparison.Ordinal)
            + "\n" + blocks[1];
        var (exit, output) = Compile([labels]);
        Assert.True(exit == 0, output);

        (exit, output) = Compile([labels.Replace("    rejects ExternFault\n", "", StringComparison.Ordinal)]);
        Assert.Equal(1, exit);
        Assert.Matches(@"ERR TRULIC2027 Shop.Labels.trulic\(\d+,1\): Function 'PrintLabel' calls 'ToHex' which rejects 'ExternFault'", output);
    }

    [Fact]
    public void TheGateHistoryDistinguishesARefusalFromACompletedTransition()
    {
        var (exit, output) = Compile([Printed("evidence", "Shop.Admission")]);
        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(_root, "docs", "generated", "Shop.Admission.md"));
        Assert.Equal(["Before Closed · After Closed · WrongTicket", "Before Closed · After Open"],
            Regex.Matches(page, @"`(Before [^`]+)`").Select(m => m.Groups[1].Value));
        Assert.Contains("3 of 3 with passing evidence (3 by examples:", page, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGuideEditsChangeTheRoundingEventOrderAndLastValidDay()
    {
        var (exit, output) = Compile([
            Printed("arithmetic", "Shop.Shares").Replace("HalfUp", "HalfEven", StringComparison.Ordinal),
            Printed("events", "Shop.Receipts").Replace(
                "emit PaymentEvent.Requested\n    emit PaymentEvent.Captured(amount)",
                "emit PaymentEvent.Captured(amount)\n    emit PaymentEvent.Requested", StringComparison.Ordinal),
            Printed("verification", "Shop.Discounts")
                .Replace("(0) == true", "(1) == true", StringComparison.Ordinal)
                .Replace("check daysLeft >= 0", "check daysLeft > 0", StringComparison.Ordinal),
        ]);
        Assert.Equal(1, exit);
        Assert.Equal(["FirstShare", "PayPair", "RecordPayment", "forall_CanRedeem_valid_through_today"],
            Regex.Matches(output, @"(?m)^  FAIL \S+ (\w+)").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.Contains("expected 13/100\n       actual   3/25", output, StringComparison.Ordinal);
        Assert.Contains("expected Requested\n       actual   Captured", output, StringComparison.Ordinal);
        Assert.Contains("counter-example: daysLeft = 0", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tag Restricted redacts", "@Restricted")]
    [InlineData("tag Secret redacts", "@Secret")]
    public void ReviewThresholdStaysPrivateWithEmbeddedSource(string declaration, string tag)
    {
        var source = Printed("tags", "Shop.Review")
            .Replace("tag Restricted redacts", declaration, StringComparison.Ordinal)
            .Replace("@Restricted", tag, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "Review.trulic"), source);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--docs-source", "embedded");

        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(_root, "docs", "generated", "Shop.Review.md"));
        Assert.Contains("Decides whether a payment needs manual review.", page, StringComparison.Ordinal);
        Assert.Contains("**Implementation protected.**", page, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", page, StringComparison.Ordinal);
        Assert.DoesNotContain("5001", page, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBalanceTraceShowsTheIntermediateValueAndTheCashRuleBreaksBothTies()
    {
        var (exit, output) = Compile([
            Printed("failures", "Shop.Balance").Replace("== 10.00", "== 20.00", StringComparison.Ordinal),
            Printed("rounding", "Shop.Cash").Replace("HalfEven", "HalfUp", StringComparison.Ordinal),
        ]);
        Assert.Equal(1, exit);
        Assert.Equal(
            [
                "Due 1 20 10",
                "Tender 2 1 21/20",
                "Tender 5 -1 -21/20",
            ],
            Regex.Matches(output, @"(?m)^  FAIL \S+ (\w+) .* row (\d+) .*\n +expected (\S+)\n +actual +(\S+)")
                .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value} {m.Groups[4].Value}")
                .Order(StringComparer.Ordinal));
        Assert.Contains("actual   10\n       values:\n         shortfall = 10", output, StringComparison.Ordinal);
    }

    [Fact]
    public void APositiveSeatCountMayStillExceedOneTable()
    {
        var source = Printed("aliases", "Shop.Seats")
            .Replace("    rejects TableSize.TooMany\n", "", StringComparison.Ordinal);
        const string row = "        (7) rejects TableSize.TooMany\n";
        source = source.Remove(source.LastIndexOf(row, StringComparison.Ordinal), row.Length);
        var (exit, output) = Compile([source]);
        Assert.Equal(1, exit);
        var error = Assert.Single(output.Split('\n'), line => line.StartsWith("  ERR ", StringComparison.Ordinal));
        Assert.Contains("TRULIC3020 Shop.Seats.trulic(22,12): `count` may not be a valid TableSize", error, StringComparison.Ordinal);
        Assert.Contains("can be 7", error, StringComparison.Ordinal);
    }

    [Fact]
    public void RepriceChangesTheAmountOnlyInDraft()
    {
        var command = GuideCommandTests.Blocks(GuideCommandTests.Guide("updates").Output)[1];
        var order = Printed("transitions", "Shop.Orders")
            .Replace("        Ship:", "        " + command.Replace("\n", "\n        ", StringComparison.Ordinal).TrimEnd()
                + "\n        Ship:", StringComparison.Ordinal)
            .Replace("        verify \"refusals\"", Quoting("updates", """
                        verify "change the price before payment" {
                            «Reprice(Order.Draft, 15.00) is { Total: 15.00, Status: OrderStatus.Draft }»
                            Pay(Order.Draft, 20.00) is { Status: OrderStatus.Paid }
                            then Reprice(15.00) rejects NotAllowed
                        }
                        verify "refusals"
                """).TrimEnd(), StringComparison.Ordinal);
        var (exit, output) = Compile([order]);
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void PartialReservationMustAccountForAnEmptyRequest()
    {
        var source = Printed("rejections", "Shop.Reservations")
            .Replace("        Empty => reject StockError.Empty\n", "", StringComparison.Ordinal);
        var (exit, output) = Compile([source]);
        Assert.Equal(1, exit);
        Assert.Equal(["TRULIC3003", "TRULIC2077"],
            Regex.Matches(output, @"(?m)^  ERR (TRULIC\d+) Shop\.Reservations\.trulic\(\d+,\d+\)").Select(m => m.Groups[1].Value));
        Assert.Contains("Match on 'StockError' does not cover variant 'Empty'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MatchOnAReservationWithTwoErrorTypesOnlySeesTheCount()
    {
        var source = Printed("rejections", "Shop.Reservations") + """

            pure Checkout(requested: Integer, available: Stock, suspended: Boolean): Integer
                rejects StockError.Empty
            {
                return match ReserveUpTo(requested, available, suspended) {
                    Suspended => 0
                    count => count
                }

                verify "the checkout" {
                    (requested: 1, available: 2, suspended: false) == 1
                    (requested: 0, available: 2, suspended: false) rejects StockError.Empty
                }
            }
            """;
        var (exit, output) = Compile([source]);
        Assert.Equal(1, exit);
        Assert.Equal(["TRULIC2028", "TRULIC2098"],
            Regex.Matches(output, @"(?m)^  ERR (TRULIC\d+) Shop\.Reservations\.trulic\(\d+,\d+\)").Select(m => m.Groups[1].Value));
        Assert.Contains("'Checkout' does not declare AccountError.Suspended", output, StringComparison.Ordinal);
        Assert.Contains("match subject 'ReserveUpTo(requested, available, suspended)' has type 'Integer'", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExploreAndReplayAStampCountOutsideTheCardLimit()
    {
        var source = Printed("exploration", "Shop.Rewards");
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        var path = Path.Combine(_root, "Rewards.trulic");
        string[] args = ["--explore-rule", "Shop.Rewards.Double"];
        File.WriteAllText(path, source.Replace("stamps: Stamps", "stamps: Integer", StringComparison.Ordinal));
        var build = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
        Assert.Equal(1, build.ExitCode);
        var replay = Assert.Single(Directory.GetFiles(Path.Combine(_root, ".trulic", "replays"), "*.json"));
        var result = CliCommandHarness.RunIn<CompileReplayCommand>(_root, "replay", replay);
        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("Replay confirmed Shop.Rewards.Double, ArithmeticOverflow,", result.Output, StringComparison.Ordinal);
        File.WriteAllText(path, source);
        build = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
        Assert.True(build.ExitCode == 0, build.Output);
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
            Quoting("decisions", """
                module Policy

                pure Approved(n: Integer): Boolean {
                    return n < 20

                    verify "cutoff" {
                        (19) == true
                        (20) == false «[#"May a customer pay in instalments?"]»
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
        Assert.Contains("May a customer pay in instalments?", log, StringComparison.Ordinal);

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
            Quoting("arithmetic", """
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
