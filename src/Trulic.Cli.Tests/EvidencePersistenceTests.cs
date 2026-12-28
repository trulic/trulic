using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class EvidencePersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-evidence-" + Guid.NewGuid().ToString("N"));

    public EvidencePersistenceTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
    }

    /// <summary>`>` to `>=` cannot change `Adjust`, but Z3 does not see the imported `Floor`, so only samples
    /// compare the two and the variant survives.</summary>
    private void WriteSampledSurvivor()
    {
        File.WriteAllText(Path.Combine(_root, "Floors.trulic"), """
            module Probe.Floors
            pure Floor(n: Decimal): Decimal
            {
              return n

              verify "floor" { (3.0) == 3.0 }
            }
            """);
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            module Probe.EvidencePersistence
            import Probe.Floors
            pure Adjust(n: Decimal): Rational
            {
              return Floor(n) > 0.0 ? Floor(n) / 3.0 : 0.0

              verify "quotient" {
                (0.0) == 0.0
                (3.0) == 1.0
              }
            }
            """);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (int ExitCode, string Output) Compile(params string[] arguments) => CliCommandHarness.RunIn<CompileCommand>(_root, "compile", ["--no-explore", .. arguments]);

    [Theory]
    [InlineData("direct")]
    [InlineData("local")]
    [InlineData("imported")]
    public void ShippingFeeRequiresTheTwentyCharacterBoundary(string layout)
    {
        const string helper = """
            pure Size(name: String): Integer
            {
              return name.Length

              verify "size" { ("abc") == 3 }
            }
            """;
        if (layout == "imported")
            File.WriteAllText(Path.Combine(_root, "Limits.trulic"), "module Shipping.Limits\n" + helper);
        var declaration = layout switch { "imported" => "import Shipping.Limits", "local" => helper, _ => "" };
        var length = layout == "direct" ? "name.Length" : "Size(name)";
        void Write(string op, string boundary = "") => File.WriteAllText(Path.Combine(_root, "Rule.trulic"), $$"""
            module Shipping.Rates
            {{declaration}}
            pure Fee(name: String): Integer
            {
              return {{length}} {{op}} 20 ? 12 : 5

              verify "rates" {
                ("1234567890123456789") == 5
                {{boundary}}
                ("123456789012345678901") == 12
              }
            }
            """);

        foreach (var op in new[] { ">", ">=" })
        {
            Write(op);
            foreach (var update in new[] { false, false, true, false })
            {
                var run = update ? Compile("--update-baseline") : Compile();
                Assert.True(run.ExitCode == 1, run.Output);
                Assert.Contains("ERR TRULIC3017", run.Output, StringComparison.Ordinal);
                Assert.Contains("1 survivor(s)", run.Output, StringComparison.Ordinal);
            }
            using var baseline = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")));
            var fee = baseline.RootElement.GetProperty("Declarations").GetProperty("Shipping.Rates.Fee");
            Assert.Equal(1, fee.GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        }
        const string boundary = """("12345678901234567890") == 5""";
        Write(">", boundary);
        var fixedRun = Compile("--update-baseline");
        Assert.True(fixedRun.ExitCode == 0, fixedRun.Output);
        Write(">=", boundary);
        Assert.Equal(1, Compile().ExitCode);
    }

    /// <summary>`>` to `>=` cannot change `Payout`: both return 0 at 0. Z3 proves that while `Floor` is in the same
    /// module. After the move it sees no body, so the warm build keeps no earlier proof and says why.</summary>
    [Fact]
    public void MovingAHelperToAnotherModuleNamesTheProofItCostsTheBuild()
    {
        const string floor = """
            pure Floor(n: Integer): Integer
            {
              return n

              verify "floor" { (3) == 3 }
            }
            """;
        void Write(string declaration) => File.WriteAllText(Path.Combine(_root, "Rule.trulic"), $$"""
            module Pay.Rules
            {{declaration}}
            pure Payout(n: Integer): Integer
            {
              return Floor(n) > 0 ? Floor(n) : 0

              verify "payout" {
                (5) == 5
                (-5) == 0
              }
            }
            """);
        JsonElement Variant(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, file))).RootElement
            .GetProperty("Declarations").GetProperty("Pay.Rules.Payout").GetProperty(file == "mutation-baseline.json" ? "Variants" : "Details")
            .EnumerateArray().Single();

        Write(floor);
        var local = Compile("--update-baseline");
        Assert.True(local.ExitCode == 0, local.Output);
        Assert.Equal("EquivalentProved", Variant("mutation-baseline.json").GetProperty("Verdict").GetString());

        File.WriteAllText(Path.Combine(_root, "Floors.trulic"), "module Pay.Floors\n" + floor);
        Write("import Pay.Floors");
        var moved = Compile();

        const string cause = "Z3 did not prove it: call to `Floor` reaches a function whose body is not visible in this module; "
            + "no difference found on 1000 of 1000 sampled inputs (seed 1285); equivalence remains unresolved";
        Assert.True(moved.ExitCode == 1, moved.Output);
        Assert.Contains("ERR TRULIC3017 Rule.trulic(5,10): The checks missed a change to 'Pay.Rules.Payout': `>` -> `>=` — "
            + $"Examples that reached the change and passed: 2. The equivalence check refused: TRULIC3006 — {cause}. "
            + "Add a verify row that pins the intended outcome.",
            string.Join(' ', moved.Output.Split('\n', StringSplitOptions.TrimEntries)), StringComparison.Ordinal);
        var measured = Variant(Path.Combine(".trulic", "mutation-results.json"));
        Assert.Equal("Indistinguishable", measured.GetProperty("Verdict").GetString());
        Assert.Equal(cause, measured.GetProperty("Cause").GetString());
        Assert.Contains($"| unresolved comparison | `Payout` | `RelationalSwap > -> >= #1` | {cause}; seed 1285;",
            File.ReadAllText(Path.Combine(_root, "docs", "generated", "Pay.Rules.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void NamedExampleEditRemovesBoundaryCredit()
    {
        const string source = """
            module Shop.Prices
            shape Parcel {
              Weight: Integer
              example Small { Weight: 20 }
            }
            pure ParcelFee(parcel: Parcel): Integer
            {
              return parcel.Weight > 20 ? 12 : 5

              verify "rates" {
                (Parcel.Small) == 5
                (Parcel { Weight: 30 }) == 12
              }
            }
            """;
        var path = Path.Combine(_root, "Rule.trulic");
        File.WriteAllText(path, source);
        var first = Compile("--update-baseline");
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Single(Boundary().GetProperty("caughtBy").EnumerateArray());
        File.WriteAllText(path, source.Replace("Weight: 20", "Weight: 19", StringComparison.Ordinal));
        var edited = Compile("--update-baseline");
        Assert.Equal(1, edited.ExitCode);
        Assert.Contains("TRULIC3017", edited.Output, StringComparison.Ordinal);
        Assert.Equal("Indistinguishable", Boundary().GetProperty("verdict").GetString());
        Assert.False(Boundary().TryGetProperty("caughtBy", out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailureStillCatchesAnEditWhenAnotherExampleThrows(bool first)
    {
        const string overflow = "(9223372036854775807) == 9223372036854775806";
        const string fails = "(2) == 1";
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), $$"""
            module Shop.Prices
            pure Discount(n: Integer): Integer
            {
              return n - 1

              verify "rates" {
                {{(first ? fails : overflow)}}
                {{(first ? overflow : fails)}}
              }
            }
            """);
        var run = Compile("--update-baseline");
        Assert.True(run.ExitCode == 0, run.Output);
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        var variant = Assert.Single(docs.RootElement.GetProperty("evidence").GetProperty("variants").EnumerateArray());
        Assert.Equal("- -> +", variant.GetProperty("edit").GetString());
        var caught = Assert.Single(variant.GetProperty("caughtBy").EnumerateArray());
        Assert.Equal(first ? "Discount_rates_Case1" : "Discount_rates_Case2", caught.GetProperty("entry").GetString());
    }

    [Fact]
    public void CallerEditRechecksTheBoundaryThatItsExamplesUsedToCatch()
    {
        const string source = """
            module Shop.Prices
            pure ParcelFee(weight: Integer): Integer
            {
              return weight > 20 ? 12 : 5

              verify "rates" {
                (10) == 5
                (30) == 12
              }
            }
            pure Quote(weight: Integer): Integer
            {
              return ParcelFee(weight)

              verify "rates" {
                (20) == 5
                (30) == 12
              }
            }
            """;
        var path = Path.Combine(_root, "Rule.trulic");
        File.WriteAllText(path, source);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        File.WriteAllText(path, source.Replace("ParcelFee(weight)", "ParcelFee(weight == 20 ? 19 : weight)", StringComparison.Ordinal));
        var warm = Compile("--update-baseline");
        Assert.Equal(1, warm.ExitCode);
        Assert.Contains("TRULIC3017", warm.Output, StringComparison.Ordinal);
        var variant = Boundary();
        Assert.Equal("Indistinguishable", variant.GetProperty("verdict").GetString());
        Assert.False(variant.TryGetProperty("caughtBy", out _));
        Assert.Equal("(20) == 5", variant.GetProperty("row").GetString());
        Directory.Delete(Path.Combine(_root, ".trulic"), recursive: true);
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        Assert.Equal(variant.GetRawText(), Boundary().GetRawText());
    }

    private JsonElement Boundary()
    {
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        return Assert.Single(docs.RootElement.GetProperty("evidence").GetProperty("variants").EnumerateArray(),
            v => v.GetProperty("subject").GetString() == "Shop.Prices.ParcelFee" && v.GetProperty("edit").GetString() == "> -> >=").Clone();
    }

    [Fact]
    public void OnlyTheExamplesThatFailAgainstTheVariantGetCredit()
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            module Shop.Prices
            pure ParcelFee(weight: Integer): Integer
            {
              return weight > 20 ? 12 : 5

              verify "rates" {
                (10) == 5
                (20) == 5
                (30) == 12
              }
            }
            pure Quote(weight: Integer): Integer
            {
              return ParcelFee(weight)

              verify "rates" {
                (20) == 5
                (30) == 12
              }
            }
            """);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var variant = Boundary();
        Assert.Equal("DistinguishedByRowFailure", variant.GetProperty("verdict").GetString());
        Assert.Equal(new[] { ("Shop.Prices.ParcelFee", "ParcelFee_rates_Case2", "row"), ("Shop.Prices.Quote", "Quote_rates_Case1", "row") },
            variant.GetProperty("caughtBy").EnumerateArray().Select(r => (r.GetProperty("target").GetString()!,
                r.GetProperty("entry").GetString()!, r.GetProperty("kind").GetString()!)));
        var html = File.ReadAllText(Path.Combine(_root, "docs/generated/index.html"));
        var examples = Assert.Single(html.Split("<ul class=\"caught-examples\">").Skip(1)).Split("</ul>")[0];
        Assert.Equal("""
            <li>Input <a href="#m-Shop.Prices/functions/ParcelFee/verify/1/row/2">20</a> · expected <strong>5</strong></li><li>Input <a href="#m-Shop.Prices/functions/Quote/verify/1/row/1">Shop.Prices.Quote · 20</a> · expected <strong>5</strong></li>
            """, examples);
        Assert.Equal(0, Compile().ExitCode);
        Assert.Equal(variant.GetRawText(), Boundary().GetRawText());
    }

    [Fact]
    public void AnUnusedInitialStateCannotGiveASameNamedFunctionASurvivor()
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            module Shop.Cmd
            shape Ledger {
              Paid: Boolean
              transitions {
                init { Paid: false }
                Settle: _ => with { Paid: true }
                verify "settle" { Settle(Ledger { Paid: false }) is { Paid: true } }
              }
            }
            pure Ledger(n: Integer): Integer
            {
              return n - 1

              verify "fee" { (2) == 1 }
            }
            """);
        var result = Compile("--update-baseline");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("TRULIC3017", result.Output);
        var path = Path.Combine(_root, "docs/generated/docs.json");
        var first = File.ReadAllText(path);
        using var docs = JsonDocument.Parse(first);
        var variants = docs.RootElement.GetProperty("evidence").GetProperty("variants").EnumerateArray();
        Assert.Equal(new[]
        {
            ("false -> true", "Indistinguishable", ""),
            ("Paid: true -> (removed)", "DistinguishedByRowFailure", "Shop.Cmd.Ledger.Settle"),
            ("true -> false", "DistinguishedByRowFailure", "Shop.Cmd.Ledger.Settle"),
            ("- -> +", "DistinguishedByRowFailure", "Shop.Cmd.Ledger"),
        }, variants.Select(v => (v.GetProperty("edit").GetString()!, v.GetProperty("verdict").GetString()!,
            string.Join(",", v.GetProperty("owners").EnumerateArray().Select(owner => owner.GetString())))));
        var page = File.ReadAllLines(Path.Combine(_root, "docs/generated/Shop.Cmd.md"));
        Assert.Equal(new[] { "**Mutation:** 1 change · 1 caught by examples", "**Mutation:** 4 changes · 3 caught by examples · 1 missed" },
            page.Where(line => line.StartsWith("**Mutation:**", StringComparison.Ordinal)));
        Assert.Equal(1, Compile().ExitCode);
        Assert.Equal(first, File.ReadAllText(path));
    }

    [Fact]
    public void ReplayCitesTheExampleThatCaughtAnEditToTheInitialState()
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            module Shop.Facts
            union Notice {
              Ping
              Purchase
            }
            shape Ledger {
              Paid: Boolean
              transitions {
                init { Paid: false }
                Notice {
                  Ping: _ => unchanged
                  Purchase: _ => with { Paid: true }
                }
                verify "receipts" {
                  [Notice.Ping] is { Paid: false }
                  [Notice.Purchase] is { Paid: true }
                }
              }
            }
            pure Ledger(n: Integer): Integer
            {
              return n - 1

              verify "fee" { (2) == 1 }
            }
            """);
        var result = Compile("--update-baseline");
        Assert.True(result.ExitCode == 0, result.Output);
        var page = File.ReadAllLines(Path.Combine(_root, "docs/generated/Shop.Facts.md"));
        var shape = Array.IndexOf(page, "### `Ledger`");
        Assert.True(shape > 0);
        Assert.Equal("""- `- -> +` (occurrence 1) caught by `Shop.Facts.Ledger` ["fee", row 1](Shop.Facts.md#/functions/Ledger/verify/1/row/1)""",
            Assert.Single(page.Take(shape), line => line.Contains("caught by `", StringComparison.Ordinal)));
        Assert.Equal(new[]
        {
            """- `false -> true` (occurrence 1) caught by `Shop.Facts.Ledger` ["receipts", row 1](Shop.Facts.md#/shapes/Ledger/verify/1/row/1)""",
            """- `Paid: true -> (removed)` (occurrence 1) caught by `Shop.Facts.Ledger` ["receipts", row 2](Shop.Facts.md#/shapes/Ledger/verify/1/row/2)""",
            """- `true -> false` (occurrence 1) caught by `Shop.Facts.Ledger` ["receipts", row 2](Shop.Facts.md#/shapes/Ledger/verify/1/row/2)""",
        }, page.Skip(shape).Where(line => line.Contains("caught by `", StringComparison.Ordinal)));
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        var owners = docs.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray();
        Assert.Equal(new[] { "Shop.Facts.Ledger", "Shop.Facts.Ledger.handles:Notice" },
            owners.Select(owner => owner.GetProperty("target").GetString()).Order(StringComparer.Ordinal));
        foreach (var owner in owners)
        {
            var target = owner.GetProperty("target").GetString();
            var edits = owner.GetProperty("evidence").GetProperty("variants").EnumerateArray();
            Assert.Equal(target == "Shop.Facts.Ledger" ? ["- -> +"] : new[] { "false -> true", "Paid: true -> (removed)", "true -> false" },
                edits.Select(edit => edit.GetProperty("edit").GetString()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckedExternOwners_RetainWholeEvidenceWithoutHostCoverage(bool clearCache)
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            extern module Probe.EvidencePersistence impl "Host.impl.cs"
            error Fault { Bad }
            public extern Pick(n: Integer): Result<Integer, Fault>
              because "the host returns its input"
              check n >= 1 rejects Fault.Bad
              verify "checked" { (0) rejects Fault.Bad
                (1) == 1 }
            public extern Other(n: Integer): Result<Integer, Fault>
              because "the host returns its input"
              check n >= 1 rejects Fault.Bad
              verify "other" { (0) rejects Fault.Bad
                (1) == 1 }
            public extern Opaque(n: Integer): Integer
              because "the host returns its input"
              verify "opaque" { (1) == 1 }
            """);
        File.WriteAllText(Path.Combine(_root, "Controls.trulic"), """
            module Probe.Controls
            error Fault { Bad }
            type Pick: Integer
              check value >= 1 rejects Fault.Bad
              verify "alias" { (0) rejects Fault.Bad
                (1) == 1 }
            pure Pick(n: Integer): Integer
            {
              return n >= 1 ? 1 : 0

              verify "function" { (0) == 0
                (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(_root, "Host.impl.cs"), """
            using Trulic.Runtime;
            namespace Probe.EvidencePersistence;
            public static partial class EvidencePersistenceFunctions
            {
                private static partial Result<long, Fault> Pick__Impl(long n) => Result.Ok<long, Fault>(n);
                private static partial Result<long, Fault> Other__Impl(long n) => Result.Ok<long, Fault>(n);
                private static partial long Opaque__Impl(long n) => n;
            }
            """);
        var cold = Compile("--update-baseline");
        Assert.True(cold.ExitCode == 0, cold.Output);
        var baselinePath = Path.Combine(_root, "mutation-baseline.json");
        var baselineText = File.ReadAllText(baselinePath);
        var stored = JsonNode.Parse(baselineText)!["Declarations"]!.AsObject()
            .SelectMany(d => d.Value!["Variants"]!.AsArray()).Select(v => v!).ToArray();
        Assert.Equal(7, stored.Length);
        Assert.All(stored, v => Assert.Equal(
            v["Owners"]![0]!.GetValue<string>().StartsWith("check:", StringComparison.Ordinal)
                && v["Op"]!.GetValue<string>() == "RelationalSwap"
                ? "DistinguishedByDefect"
                : "DistinguishedByRowFailure",
            v["Verdict"]!.GetValue<string>()));
        var docsPath = Path.Combine(_root, "docs/generated/docs.json");
        var docsText = File.ReadAllText(docsPath);
        var modules = JsonNode.Parse(docsText)!["modules"]!.AsArray().ToArray();
        var module = Assert.Single(modules, m => m!["name"]!.GetValue<string>() == "Probe.EvidencePersistence")!;
        var owners = modules.SelectMany(m => m!["outcomeOwners"]!.AsArray()).ToDictionary(o => o!["target"]!.GetValue<string>(), o => o!);
        Assert.Equal(new[] { "Probe.Controls.Pick", "Probe.EvidencePersistence.Other", "Probe.EvidencePersistence.Pick", "check:Probe.Controls.Pick" }, owners.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (target, owner) in owners)
        {
            var expected = stored.Where(v => v["Owners"]!.AsArray().Any(o => o!.GetValue<string>() == target)).ToArray();
            var actual = owner["evidence"]!["variants"]!.AsArray();
            Assert.Equal(expected.Length, actual.Count);
            foreach (var variant in expected)
            {
                var drop = variant["Op"]!.GetValue<string>() == "CheckOperandDrop";
                string[] entries = target switch
                {
                    "check:Probe.Controls.Pick" => drop ? ["type_Pick_alias_Case1"] : [],
                    "Probe.Controls.Pick" => ["Pick_function_Case2"],
                    "Probe.EvidencePersistence.Other" => [drop ? "Other_other_Case1" : "Other_other_Case2"],
                    "Probe.EvidencePersistence.Pick" => [drop ? "Pick_checked_Case1" : "Pick_checked_Case2"],
                    _ => throw new InvalidOperationException(target),
                };
                var docFields = DocFields(variant, entries);
                Assert.Contains(actual, item => JsonNode.DeepEquals(docFields, item));
            }
            Assert.Equal(expected.Length, owner["evidence"]!["mutation"]!["variants"]!.GetValue<int>());
            var isCheck = target.StartsWith("check:", StringComparison.Ordinal);
            var isExtern = target.StartsWith("Probe.EvidencePersistence.", StringComparison.Ordinal);
            Assert.Equal(isCheck ? "check" : "function", owner["kind"]!.GetValue<string>());
            Assert.Equal(isExtern ? 1 : 2, owner["cc"]!.GetValue<int>());
            if (isExtern) Assert.Null(owner["outcomes"]);
            else Assert.Equal(2, owner["outcomes"]!.GetValue<int>());
            Assert.Equal(isExtern ? 0 : 2, owner["evidence"]!["outcomes"]!.AsArray().Count);
            Assert.Equal(new[] { isExtern ? 0 : 2, 0, 0, 0, 0, 0 }, owner["evidence"]!["coverage"]!.AsObject().Select(p => p.Value!.GetValue<int>()));
        }
        Assert.Equal(2, module["evidence"]!["cc"]!.GetValue<int>());
        Assert.Equal(4, module["evidence"]!["mutation"]!["variants"]!.GetValue<int>());
        Assert.Equal(7, owners.Values.Sum(o => o["evidence"]!["variants"]!.AsArray().Count));
        var schema = Json.Schema.JsonSchema.FromFile(Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "docs/spec/doc-artifact.schema.json"));
        Assert.True(schema.Evaluate(JsonNode.Parse(docsText)).IsValid);
        var outputFiles = new[] { "Probe.EvidencePersistence.md", "Probe.Controls.md", "index.html" }.ToDictionary(name => name,
            name => File.ReadAllText(Path.Combine(_root, "docs/generated", name)));
        foreach (var update in new[] { false, true })
        {
            if (clearCache) Directory.Delete(Path.Combine(_root, ".trulic"), recursive: true);
            var warm = update ? Compile("--update-baseline") : Compile();
            Assert.True(warm.ExitCode == 0, warm.Output);
            Assert.Contains($"Mutation: {(clearCache ? 7 : 0)} variant(s) from {(clearCache ? 4 : 0)} changed declaration(s)", warm.Output, StringComparison.Ordinal);
            Assert.Equal(baselineText, File.ReadAllText(baselinePath));
            Assert.Equal(docsText, File.ReadAllText(docsPath));
            foreach (var (name, contents) in outputFiles)
                Assert.Equal(contents, File.ReadAllText(Path.Combine(_root, "docs/generated", name)));
        }
    }

    [Theory]
    [InlineData("counts", false)]
    [InlineData("counts", true)]
    [InlineData("variants", false)]
    [InlineData("variants", true)]
    public void PersistedCheckedAliasAndSameNamedFunction_RetainDistinctWholeEvidence(string observable, bool sameEdit)
    {
        var body = sameEdit ? "return n > 0 ? 1 : 0" : "return n + 1";
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), $$"""
            module Probe.EvidencePersistence
            error Fault { Bad }
            type Pick: Integer
              check value > 0 rejects Fault.Bad
              verify "boundary" { (0) rejects Fault.Bad
                (1) == 1 }
            pure Pick(n: Integer): Integer
            {
              {{body}}

              verify "function" { (n: 1) == {{(sameEdit ? 1 : 2)}}
                (n: 0) == {{(sameEdit ? 0 : 1)}} }
            }
            """);
        var cold = Compile("--update-baseline");
        Assert.True(cold.ExitCode == 0, cold.Output);
        var baselinePath = Path.Combine(_root, "mutation-baseline.json");
        var baseline = JsonNode.Parse(File.ReadAllText(baselinePath))!;
        var variants = baseline["Declarations"]!["Probe.EvidencePersistence.Pick"]!["Variants"]!.AsArray();
        Assert.Equal(3, variants.Count);
        var alias = Assert.Single(variants, v => v!["Op"]!.GetValue<string>() == "RelationalSwap" && v["Occurrence"]!.GetValue<int>() == 1)!;
        var aliasDrop = Assert.Single(variants, v => v!["Op"]!.GetValue<string>() == "CheckOperandDrop")!;
        var function = Assert.Single(variants, v => sameEdit ? v!["Occurrence"]!.GetValue<int>() == 2 : v!["Op"]!.GetValue<string>() == "ArithmeticSwap")!;
        var expectedAlias = alias.DeepClone();
        expectedAlias["Owners"] = new JsonArray("check:Probe.EvidencePersistence.Pick");
        var expectedAliasDrop = aliasDrop.DeepClone();
        var expectedFunction = function.DeepClone();
        expectedFunction["Owners"] = new JsonArray("Probe.EvidencePersistence.Pick");
        alias["Owners"] = new JsonArray("Probe.EvidencePersistence.Pick");
        File.WriteAllText(baselinePath, baseline.ToJsonString());
        Directory.Delete(Path.Combine(_root, ".trulic"), recursive: true);

        var warm = Compile("--update-baseline");
        Assert.True(warm.ExitCode == 0, warm.Output);
        Assert.Contains("Mutation: 3 variant(s) from 2 changed declaration(s)", warm.Output, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        var module = json.RootElement.GetProperty("modules")[0];
        var owners = module.GetProperty("outcomeOwners").EnumerateArray().ToDictionary(o => o.GetProperty("target").GetString()!);
        Assert.Equal(2, owners.Count);
        var aliasEvidence = owners["check:Probe.EvidencePersistence.Pick"].GetProperty("evidence");
        var functionEvidence = owners["Probe.EvidencePersistence.Pick"].GetProperty("evidence");
        if (observable == "counts")
        {
            Assert.Equal(new[] { 2, 1, 3 }, new[] { aliasEvidence, functionEvidence, module.GetProperty("evidence") }
                .Select(e => e.GetProperty("mutation").GetProperty("variants").GetInt32()));
        }
        else
        {
            var aliasVariants = aliasEvidence.GetProperty("variants").EnumerateArray().Select(item => JsonNode.Parse(item.GetRawText())).ToArray();
            Assert.Contains(aliasVariants, item => JsonNode.DeepEquals(DocFields(expectedAlias, "type_Pick_boundary_Case1"), item));
            Assert.Contains(aliasVariants, item => JsonNode.DeepEquals(DocFields(expectedAliasDrop, "type_Pick_boundary_Case1"), item));
            string[] entries = sameEdit ? ["Pick_function_Case2"] : ["Pick_function_Case1", "Pick_function_Case2"];
            Assert.True(JsonNode.DeepEquals(DocFields(expectedFunction, entries), JsonNode.Parse(Assert.Single(functionEvidence.GetProperty("variants").EnumerateArray()).GetRawText())));
        }
        var persisted = JsonNode.Parse(File.ReadAllText(baselinePath))!["Declarations"]!["Probe.EvidencePersistence.Pick"]!["Variants"]!.AsArray();
        Assert.True(JsonNode.DeepEquals(expectedAlias, Assert.Single(persisted, v => v!["Op"]!.GetValue<string>() == "RelationalSwap" && v["Occurrence"]!.GetValue<int>() == 1)));
        Assert.True(JsonNode.DeepEquals(expectedAliasDrop, Assert.Single(persisted, v => v!["Op"]!.GetValue<string>() == "CheckOperandDrop")));
        Assert.True(JsonNode.DeepEquals(expectedFunction, Assert.Single(persisted, v => sameEdit ? v!["Occurrence"]!.GetValue<int>() == 2 : v!["Op"]!.GetValue<string>() == "ArithmeticSwap")));
        var markdown = File.ReadAllText(Path.Combine(_root, "docs/generated/Probe.EvidencePersistence.md"));
        // The checked type's evidence closes the type's own section.
        var typeStart = markdown.IndexOf("### `Pick`\n", StringComparison.Ordinal);
        Assert.Equal("""
            ### `Pick`

            **Base type:** `Integer`

            **Constraints:**

            - `value > 0` rejects `Fault.Bad`

            **Verified construction:**

            - **boundary** _[verified]_ — listed examples checked
              - <a id="/types/Pick/verify/1/row/1"></a>`0` rejects Fault.Bad _[verified]_ — execution unknown
              - `1` == 1 _[verified]_ — execution unknown

            **Evidence:**

            - checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

            - `value > 0 -> true` (occurrence 1) caught by `check:Probe.EvidencePersistence.Pick` ["boundary", row 1](Probe.EvidencePersistence.md#/types/Pick/verify/1/row/1)
            - `> -> >=` (occurrence 1) caught by `check:Probe.EvidencePersistence.Pick` ["boundary", row 1](Probe.EvidencePersistence.md#/types/Pick/verify/1/row/1)

            """.Replace("\r\n", "\n", StringComparison.Ordinal), markdown[typeStart..markdown.IndexOf("\n## ", typeStart, StringComparison.Ordinal)]);
        var html = File.ReadAllText(Path.Combine(_root, "docs/generated/index.html"));
        const string one = "1 change · 1 caught by examples";
        const string two = "2 changes · 2 caught by examples";
        const string three = "3 changes · 3 caught by examples";
        var renderedMutations = System.Text.RegularExpressions.Regex.Matches(html, "<strong>Mutation:</strong>(.*?)</p>",
            System.Text.RegularExpressions.RegexOptions.Singleline).Select(match => System.Net.WebUtility.HtmlDecode(
                System.Text.RegularExpressions.Regex.Replace(match.Groups[1].Value, "<[^>]+>", "")).Trim());
        // The function's and the module's figures are paragraphs; the checked type's two variants close its list.
        Assert.Equal(new[] { one, three }, renderedMutations);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, "<li>checks: 2 outcomes · 2 by rows · CC 2; mutation: " + two + "</li>"));
        var before = File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json"));
        var repeat = Compile();
        Assert.True(repeat.ExitCode == 0, repeat.Output);
        Assert.Contains("Mutation: 0 variant(s) from 0 changed declaration(s)", repeat.Output, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
    }

    private static JsonObject DocFields(JsonNode value, params string[] entries)
    {
        Assert.Null(value["CaughtBy"]);
        var fields = new JsonObject(value.AsObject().Select(property =>
            new KeyValuePair<string, JsonNode?>(JsonNamingPolicy.CamelCase.ConvertName(property.Key), property.Value?.DeepClone())));
        if (entries.Length > 0)
            fields["caughtBy"] = new JsonArray(entries.Select(entry => new JsonObject
            {
                ["target"] = value["Owners"]![0]!.DeepClone(), ["entry"] = entry, ["kind"] = "row",
            }).ToArray());
        return fields;
    }

    [Fact]
    public void CountsAndSampleEvidence_SurviveAnUnchangedBuildWithoutLocalCache()
    {
        WriteSampledSurvivor();
        var cold = Compile("--update-baseline");
        Assert.True(cold.ExitCode == 1, cold.Output);
        var baseline = File.ReadAllText(Path.Combine(_root, "mutation-baseline.json"));
        using var document = JsonDocument.Parse(baseline);
        var entry = document.RootElement.GetProperty("Declarations").GetProperty("Probe.EvidencePersistence.Adjust");
        Assert.Equal(2, entry.GetProperty("Verdicts").GetProperty("Variants").GetInt32());
        Assert.Equal(1, entry.GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        Assert.False(entry.TryGetProperty("Accepted", out _));
        var sample = Assert.Single(entry.GetProperty("Variants").EnumerateArray(), variant => variant.GetProperty("Verdict").GetString() == "Indistinguishable").GetProperty("Sampling");
        Assert.Equal(new[] { 1000, 1000, 1000, 0, 0 }, new[] { "Requested", "Attempted", "Compared", "Excluded", "Lost" }.Select(name => sample.GetProperty(name).GetInt32()));
        Assert.Equal(1285UL, sample.GetProperty("Seed").GetUInt64());
        Assert.True(sample.GetProperty("BoundariesComplete").GetBoolean());
        Assert.Equal(sample.GetProperty("RequiredBoundaryCases").GetInt32(), sample.GetProperty("BoundaryInputs").GetArrayLength());
        Assert.Equal(new[] { "n: Decimal" }, sample.GetProperty("ParameterDomains").EnumerateArray().Select(value => value.GetString()));
        Assert.Matches("^[0-9a-f]{64}$", sample.GetProperty("InputDigest").GetString()!);
        var docs = File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json"));
        using (var rendered = JsonDocument.Parse(docs))
        {
            var module = Assert.Single(rendered.RootElement.GetProperty("modules").EnumerateArray(),
                item => item.GetProperty("name").GetString() == "Probe.EvidencePersistence");
            var measured = module.GetProperty("outcomeOwners")[0].GetProperty("evidence");
            Assert.Equal(2, measured.GetProperty("mutation").GetProperty("variants").GetInt32());
            Assert.Equal(1, measured.GetProperty("mutation").GetProperty("survivors").GetInt32());
            var trust = Assert.Single(module.GetProperty("trust").EnumerateArray());
            Assert.Equal("unresolvedComparison", trust.GetProperty("kind").GetString());
            Assert.Equal(sample.GetProperty("InputDigest").GetString(), trust.GetProperty("mutation").GetProperty("sampling").GetProperty("inputDigest").GetString());
        }
        var schema = Json.Schema.JsonSchema.FromFile(Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "docs/spec/doc-artifact.schema.json"));
        Assert.True(schema.Evaluate(JsonNode.Parse(docs)).IsValid);
        var markdown = File.ReadAllText(Path.Combine(_root, "docs/generated/Probe.EvidencePersistence.md"));
        Assert.DoesNotContain("**Obligations:**", markdown, StringComparison.Ordinal);
        Assert.Contains("**Mutation:** 2 changes · 1 caught by examples · 1 missed", markdown, StringComparison.Ordinal);
        Assert.Contains(sample.GetProperty("InputDigest").GetString()!, markdown, StringComparison.Ordinal);
        var html = File.ReadAllText(Path.Combine(_root, "docs/generated/index.html"));
        Assert.Contains(sample.GetProperty("InputDigest").GetString()!, html, StringComparison.Ordinal);

        Directory.Delete(Path.Combine(_root, ".trulic"), recursive: true);
        var warm = Compile();
        Assert.True(warm.ExitCode == 1, warm.Output);
        Assert.Contains("Mutation: 2 variant(s) from 1 changed declaration(s)", warm.Output, StringComparison.Ordinal);
        Assert.Equal(baseline, File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")));
        Assert.Equal(docs, File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        File.Delete(Path.Combine(_root, "mutation-baseline.json"));
        var repeated = Compile("--update-baseline");
        Assert.True(repeated.ExitCode == 1, repeated.Output);
        Assert.Equal(baseline, File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")));
        Assert.Equal(docs, File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
    }

    [Fact]
    public void PersistedSampling_ReplaysSurvivorWithoutRemeasuring()
    {
        WriteSampledSurvivor();
        var initial = Compile("--update-baseline");
        Assert.True(initial.ExitCode == 1, initial.Output);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "diagnostics": { "TRULIC3006": "none" } }""");
        var strict = Compile();
        Assert.Equal(1, strict.ExitCode);
        Assert.Contains("ERR TRULIC3017", strict.Output, StringComparison.Ordinal);
        Assert.Contains("Mutation: 0 variant(s) from 0 changed declaration(s)", strict.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mutation-baseline.json", "0.4")]
    [InlineData(".trulic/mutation-results.json", "3")]
    public void ABuildRemeasuresEvidenceFromBeforeSampledCreditRetired(string file, string version)
    {
        WriteSampledSurvivor();
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        var path = Path.Combine(_root, file);
        var stored = JsonNode.Parse(File.ReadAllText(path))!;
        stored["SchemaVersion"] = version;
        File.WriteAllText(path, stored.ToJsonString());

        var build = Compile();
        Assert.Equal(1, build.ExitCode);
        Assert.Contains("ERR TRULIC3017", build.Output, StringComparison.Ordinal);
        Assert.Contains("Mutation: 2 variant(s) from 1 changed declaration(s) with variants", build.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAcceptedKey_IsExplicitlyRejectedWithTheMigrationIssue()
    {
        WriteSampledSurvivor();
        var initial = Compile("--update-baseline");
        Assert.True(initial.ExitCode == 1, initial.Output);
        var path = Path.Combine(_root, "mutation-baseline.json");
        var baseline = JsonNode.Parse(File.ReadAllText(path))!;
        baseline["Declarations"]!["Probe.EvidencePersistence.Adjust"]!["Accepted"] = new JsonArray();
        File.WriteAllText(path, baseline.ToJsonString());
        var result = Compile();
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("#1285", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zeroBoundaries")]
    [InlineData("missingProverCode")]
    [InlineData("missingProverCause")]
    public void DamagedSampleEvidence_RefusesAnUnchangedBuild(string defect)
    {
        WriteSampledSurvivor();
        var initial = Compile("--update-baseline");
        Assert.True(initial.ExitCode == 1, initial.Output);
        var path = Path.Combine(_root, "mutation-baseline.json");
        var baseline = JsonNode.Parse(File.ReadAllText(path))!;
        var variants = baseline["Declarations"]!["Probe.EvidencePersistence.Adjust"]!["Variants"]!.AsArray();
        var sample = Assert.Single(variants, variant => variant!["Verdict"]!.GetValue<string>() == "Indistinguishable")!["Sampling"]!;
        switch (defect)
        {
            case "zeroBoundaries":
                sample["RequiredBoundaryCases"] = 0;
                sample["BoundaryInputs"]!.AsArray().Clear();
                break;
            case "missingProverCode": sample["ProverDiagnosticCode"] = null; break;
            case "missingProverCause": sample["ProverCause"] = " "; break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
        var damaged = baseline.ToJsonString();
        File.WriteAllText(path, damaged);
        var result = Compile();
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("is not a readable mutation baseline.", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Mutation:", result.Output, StringComparison.Ordinal);
        Assert.Equal(damaged, File.ReadAllText(path));
    }
    [Fact]
    public void TransitionCells_NameTheRowsThatActuallyTookEachArrow()
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            module Probe.EvidencePersistence
            union Door {
              Open
              Shut
              transitions {
                Close(n: Integer) { Open => Shut when n > 0
                  Open => unchanged }
                verify "closes" { Close(Open, 1) == Door.Shut
                  Close(Open, 0) == Door.Open }
              }
            }
            """);
        var result = Compile();
        Assert.True(result.ExitCode == 0, result.Output);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        var module = json.RootElement.GetProperty("modules")[0];
        var cell = module.GetProperty("unions")[0].GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray()
            .Single(cell => cell.GetProperty("state").GetString() == "Open");
        var references = cell.GetProperty("arrows").EnumerateArray().Select(arrow => arrow.GetProperty("references").EnumerateArray().ToArray()).ToArray();
        Assert.Equal(new[] { 1, 1 }, references.Select(items => items.Length));
        Assert.All(references.SelectMany(items => items), reference => Assert.Equal("row", reference.GetProperty("kind").GetString()));
        Assert.Equal(new[] { "Door_closes_Case1", "Door_closes_Case2" }, references.Select(items => items[0].GetProperty("entry").GetString()));
        Assert.All(references.SelectMany(items => items), reference => Assert.Equal("Probe.EvidencePersistence.Door", reference.GetProperty("target").GetString()));
        var markdown = File.ReadAllText(Path.Combine(_root, "docs/generated/Probe.EvidencePersistence.md"));
        // The page names each row by its block and position, never by its generated entry (#1383).
        Assert.Equal(
            "| `Open` | → `Shut` when `n > 0` \\[[\"closes\", row 1](Probe.EvidencePersistence.md#/unions/Door/verify/1/row/1)\\]; "
            + "keeps `Open` (plain arrow; no row owed) \\[[\"closes\", row 2](Probe.EvidencePersistence.md#/unions/Door/verify/1/row/2)\\] |",
            Assert.Single(markdown.Split('\n'), line => line.StartsWith("| `Open` |", StringComparison.Ordinal)));
        Assert.DoesNotContain("Door_closes_Case", markdown, StringComparison.Ordinal);
        Assert.Equal(4, module.GetProperty("outcomeOwners")[0].GetProperty("evidence").GetProperty("outcomes").GetArrayLength());
    }

    [Fact]
    public void ProofOnlyOutcome_RetainsItsClaimReferenceAndDistinctEvidenceKind()
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), """
            module Probe.EvidencePersistence
            pure Positive(n: Integer): Boolean
            {
              return n > 0 ? true : false

              verify "positive" { (1) == true }
              verify "nonpositive" forall (n) where n <= 0 { (n) == false }
            }
            """);
        var result = Compile();
        Assert.True(result.ExitCode == 0, result.Output);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        var evidence = json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners")[0].GetProperty("evidence");
        var mutation = evidence.GetProperty("mutation");
        Assert.Equal(3, mutation.GetProperty("variants").GetInt32());
        Assert.Equal(2, mutation.GetProperty("byProof").GetInt32());
        Assert.Equal(2, evidence.GetProperty("outcomes").GetArrayLength());
        Assert.Equal(new[] { 1, 1, 0, 0, 0, 0 }, evidence.GetProperty("coverage").EnumerateObject().Select(property => property.Value.GetInt32()));
        var outcome = Assert.Single(evidence.GetProperty("outcomes").EnumerateArray(), outcome => outcome.GetProperty("evidence").GetString() == "ByProofOnly");
        var reference = Assert.Single(outcome.GetProperty("references").EnumerateArray());
        Assert.Equal("proof", reference.GetProperty("kind").GetString());
        Assert.Equal("Probe.EvidencePersistence.Positive", reference.GetProperty("target").GetString());
        Assert.Equal("forall_Positive_nonpositive", reference.GetProperty("entry").GetString());
    }

}
