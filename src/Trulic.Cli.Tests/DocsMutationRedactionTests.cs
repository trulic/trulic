using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The mutation evidence a build writes into its docs holds text the run
/// made: a variant's edit, Z3's witness, the row it names, and the cause.
/// A value bound to a field or a parameter that carries <c>@Secret</c> or
/// another tag with <c>redacts</c> never reaches a doc page (ADR-0017), so the
/// docs show such text as the placeholder, while the mutation baseline
/// keeps each variant's identity as the run measured it (#1392). A
/// <c>@PII</c> value without <c>redacts</c> stays visible.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsMutationRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-mutation-redaction-" + Guid.NewGuid().ToString("N"));

    // Each tagged value is a number no other text of the page holds.
    private const string Source = """
        module Probe.MutationText

        tag Secret propagates redacts
        tag Vault propagates redacts
        tag PII propagates

        union Grant {
          Open(@Secret S: Integer, @Vault V: Integer, @PII P: Integer)
          Shut(@Secret S: Integer, @Vault V: Integer, @PII P: Integer)
        }

        pure Issue(n: Integer): Grant
        {
          return Grant.Open { S: 987654, V: 555111, P: 777333 }

          verify "issues" { (1) == Grant.Open { S: 987654, V: 555111, P: 777333 } }
        }

        pure Gate(pin: @Secret Integer): Boolean
        {
          return pin > 1000001

          verify "gate" {
            (5) == false
            (2000001) == true
          }
        }

        pure Locked(code: @Vault Integer): Boolean
        {
          return code > 2000002

          verify "locked" {
            (5) == false
            (4000002) == true
          }
        }

        pure Mailed(mail: @PII Integer): Boolean
        {
          return mail > 3000003

          verify "mailed" {
            (5) == false
            (6000003) == true
          }
        }

        shape Card {
          @Secret Pin: Integer
          Uses: Integer
        }

        pure Reset(card: Card): Card
        {
          return card with { Pin: 121212, Uses: 343434 }

          verify "resets" { (Card { Pin: 1, Uses: 2 }) == Card { Pin: 121212, Uses: 343434 } }
        }

        union Status {
          Active
          Ended
        }

        entity Key {
          Id: Uuid
          Status: Status
          @Secret Code: Integer
          Uses: Integer

          transitions on Status {
            init Active
            Rotate: Active => unchanged
              with { Code: 565656, Uses: 787878 }
            End: Active => Ended

            verify "rotates" {
              Rotate(Key.A) is { Code: 565656, Uses: 787878 }
              End(Key.A) is { Status: Status.Ended }
              Rotate(Key.B) rejects NotAllowed
            }
          }

          example A {
            Id: "11111111-1111-1111-1111-111111111111"
            Status: Status.Active
            Code: 1
            Uses: 1
          }

          example B {
            Id: "11111111-1111-1111-1111-111111111112"
            Status: Status.Ended
            Code: 1
            Uses: 1
          }
        }
        """;

    public DocsMutationRedactionTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), Source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void MutationText_ShowsNoValueAtARedactingFieldOrParameter()
    {
        var (_, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--update-baseline");
        var generated = Path.Combine(_root, "docs", "generated");
        Assert.True(File.Exists(Path.Combine(generated, "docs.json")), output);

        // The run made each text: the variants of the returned value and of a field update, and a witness Z3 found for
        // each surviving `>=` at the boundary.
        var baseline = File.ReadAllText(Path.Combine(_root, "mutation-baseline.json"));
        foreach (var measured in new[] { "987654", "555111", "777333", "1000001", "2000002", "3000003", "121212", "121213", "565656", "565657" })
            Assert.Contains(measured, baseline, StringComparison.Ordinal);

        var pages = Directory.GetFiles(generated).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);
        foreach (var (name, text) in pages)
            foreach (var secret in new[] { "987654", "555111", "1000001", "2000002", "121212", "121213", "565656", "565657" })
                Assert.False(text.Contains(secret, StringComparison.Ordinal), $"{name} shows {secret}");

        var variants = JsonNode.Parse(pages["docs.json"])!["modules"]![0]!["evidence"]!["variants"]!.AsArray()
            .Select(v => v!).ToList();
        string Text(JsonNode variant) => variant.ToJsonString();
        // The control: a PII witness is shown.
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Mailed"
            && Text(v).Contains("mail = 3000003", StringComparison.Ordinal));
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Reset"
            && v["edit"]!.GetValue<string>() == "Uses: 343434 -> (removed)");
        // The redacted texts are the placeholder, not dropped.
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Gate"
            && v["witness"]?.GetValue<string>() == "[redacted]");
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Issue"
            && v["edit"]!.GetValue<string>() == "[redacted]");
    }

    private const string OperandDropSource = """
        module Probe.OperandDropEvidence

        tag Secret propagates redacts

        error CapError {
          TooBig(Limit: Integer)
        }

        private pure Mask(n: Integer): Boolean
        {
          return match n {
            50 => false
            101 => false
            _ => true
          }

          verify "mask" {
            (0) == true
            (50) == false
            (101) == false
          }
        }

        private pure Inner(n: Integer): Integer
          rejects CapError
          check n <= 100 rejects CapError.TooBig(200)
        {
          return n

          verify "inner" {
            (100) == 100
            (101) rejects CapError.TooBig(200)
          }
        }

        pure Outer(n: @Secret Integer): Integer
          rejects CapError
          check n >= 0 && n <= 100 rejects CapError.TooBig(100)
          check Mask(n) rejects CapError.TooBig(100)
        {
          return Inner(n)

          verify "outer" {
            (-1) rejects CapError.TooBig(100)
            (0) == 0
            (50) rejects CapError.TooBig(100)
            (100) == 100
            (101) rejects CapError.TooBig(100)
          }
        }
        """;

    [Fact]
    public void OperandDropEvidence_ShowsNoProtectedComparedValue_FreshOrReused()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-operand-drop-redaction-" + Guid.NewGuid().ToString("N"));
        try
        {
            CliCommandHarness.MakeRoot(root);
            File.WriteAllText(Path.Combine(root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
            File.WriteAllText(Path.Combine(root, "Probe.trulic"), OperandDropSource);
            var generated = Path.Combine(root, "docs", "generated");
            Dictionary<string, string> Pages() =>
                Directory.GetFiles(generated).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);

            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore", "--update-baseline");
            Assert.Equal(1, exit);
            Assert.Contains("TRULIC3017", output, StringComparison.Ordinal);
            var baseline = File.ReadAllText(Path.Combine(root, "mutation-baseline.json"));
            var witnessMatch = System.Text.RegularExpressions.Regex.Match(baseline, @"""Witness"": ""n = (-?\d+)""");
            Assert.True(witnessMatch.Success, $"Expected an integer witness in the baseline:\n{baseline}");
            var witnessValue = witnessMatch.Groups[1].Value;
            Assert.True(long.Parse(witnessValue, System.Globalization.CultureInfo.InvariantCulture) > 100);
            // The build hint hides what the page hides (#1934).
            Assert.DoesNotContain(witnessValue, output, StringComparison.Ordinal);
            Assert.DoesNotContain("CapError.TooBig(200)", output, StringComparison.Ordinal);
            var fresh = Pages();
            var variants = JsonNode.Parse(fresh["docs.json"])!["evidence"]!["variants"]!.AsArray();
            var caught = variants.Where(v => v!["verdict"]!.GetValue<string>() == "DistinguishedByRowFailure").ToList();
            Assert.NotEmpty(caught.Where(v => v!["subject"]!.GetValue<string>() == "Probe.OperandDropEvidence.Outer"));
            Assert.All(caught.Where(v => v!["subject"]!.GetValue<string>() == "Probe.OperandDropEvidence.Outer"),
                v => Assert.Null(v!["caughtBy"]));
            Assert.DoesNotContain(caught.SelectMany(v => v!["caughtBy"]?.AsArray() ?? []),
                row => row!["target"]!.GetValue<string>() == "Probe.OperandDropEvidence.Outer");
            var variant = Assert.Single(variants, value =>
                value!["subject"]!.GetValue<string>() == "Probe.OperandDropEvidence.Outer"
                && value["op"]!.GetValue<string>() == "CheckOperandDrop"
                && value["variantRejectionDisplay"] is not null);
            Assert.Equal("[redacted]", variant!["edit"]!.GetValue<string>());
            Assert.Equal("[redacted]", variant!["witness"]!.GetValue<string>());
            Assert.Equal("[redacted]", variant["row"]!.GetValue<string>());
            Assert.All(variant["comparedInput"]!.AsArray(), value =>
                Assert.Equal("[redacted]", value!["display"]!.GetValue<string>()));
            Assert.Equal("[redacted]", variant["variantRejectionDisplay"]!.GetValue<string>());

            Assert.Contains("CapError.TooBig(200)", baseline, StringComparison.Ordinal);
            Assert.DoesNotContain("[redacted]", baseline, StringComparison.Ordinal);

            (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore", "--update-baseline");
            Assert.Equal(1, exit);
            Assert.Contains("TRULIC3017", output, StringComparison.Ordinal);
            Assert.DoesNotContain(witnessValue, output, StringComparison.Ordinal);
            Assert.Contains("Mutation: 0 variant(s) from 0 changed declaration(s)", output, StringComparison.Ordinal);
            Assert.Equal(fresh, Pages());
            Assert.Equal(baseline, File.ReadAllText(Path.Combine(root, "mutation-baseline.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A tagged return's value appears only in the functions' own source.
    private const string EditSource = """
        module Probe.Edits

        tag Secret propagates redacts
        tag Vault propagates redacts
        tag PII propagates

        union Grant {
          Open(Code: Integer)
          Shut(Code: Integer)
        }

        error GateError {
          TooBig(Code: Integer)
          TooSmall(Code: Integer)
        }

        pure Issue(n: Integer): @Secret Grant
        {
          return Grant.Open(987654)

          verify "issues" {
            (1) == Grant.Open(987654)
          }
        }

        pure Stash(n: Integer): @Vault Grant
        {
          return Grant.Open(555111)

          verify "stashes" {
            (1) == Grant.Open(555111)
          }
        }

        pure Mail(n: Integer): @PII Grant
        {
          return Grant.Open(777333)

          verify "mails" {
            (1) == Grant.Open(777333)
          }
        }

        pure Plain(n: Integer): Grant
        {
          return Grant.Open(333222)

          verify "plain" {
            (1) == Grant.Open(333222)
          }
        }

        pure Above(n: Integer): @Secret Boolean
          rejects GateError
        {
          if (n > 9000) {
            reject GateError.TooBig(4242)
          }
          if (n < -9000) {
            reject GateError.TooSmall(4243)
          }
          return n > 40

          verify "above" {
            (5) == false
            (40) == false
            (41) == true
            (9000) == true
            (-9000) == false
            (9001) rejects GateError.TooBig(4242)
            (-9001) rejects GateError.TooSmall(4243)
          }
        }

        pure Diff(a: Integer, b: Integer): @Secret Integer
        {
          return a - b

          verify "diff" {
            (a: 5, b: 1) == 4
          }
        }

        pure Third(n: Decimal): @Secret Rational
        {
          return n / 3.0 rounded HalfUp to 2

          verify "third" {
            (0.075) == 0.03
            (0.3) == 0.10
          }
        }

        pure Nickel(n: Decimal): @Secret Rational
        {
          return n rounded HalfUp by 0.05

          verify "nickel" {
            (1.02) == 1.00
            (1.27) == 1.25
            (1.025) == 1.05
          }
        }

        pure Spread(a: Integer, b: Integer): Integer
        {
          if (a > b) {
            return a - b
          }
          return b - a

          verify "spread" {
            (a: 3, b: 1) == 2
            (a: 1, b: 3) == 2
          }
        }

        pure Blend(op: String): @Secret Integer
        {
          return match op {
            "+" => Spread(987654, 555111)
            _ => op.Length
          }

          verify "blend" {
            ("+") == 432543
            ("//") == 2
          }
        }
        """;

    /// <summary>Every variant of <see cref="EditSource"/> in run order and
    /// the edit the docs show. Hidden: an expression in a value position of
    /// a function whose return redacts (a variant value, a `by` increment,
    /// a call's arguments). Shown: an operator, a mode, a `to` precision,
    /// parameter names, a guard, a rejection, and any edit of a function
    /// whose return does not redact.</summary>
    private static readonly (string Subject, string Op, int Occurrence, string Edit)[] ShownEdits =
    [
        ("Above", "GuardDeletion", 1, "if (n > 9000) { … } -> (removed)"),
        ("Above", "RelationalSwap", 1, "> -> >="),
        ("Above", "RejectionKindSwap", 1, "GateError.TooBig(4242) -> GateError.TooSmall(4242)"),
        ("Above", "GuardDeletion", 1, "if (n < -9000) { … } -> (removed)"),
        ("Above", "RelationalSwap", 1, "< -> <="),
        ("Above", "RejectionKindSwap", 1, "GateError.TooSmall(4243) -> GateError.TooBig(4243)"),
        ("Above", "RelationalSwap", 2, "> -> >="),
        ("Blend", "ArgumentTransposition", 1, "[redacted]"),
        ("Diff", "ParameterTransposition", 1, "(a: Integer, b: Integer) -> (b: Integer, a: Integer)"),
        ("Diff", "ArithmeticSwap", 1, "- -> +"),
        ("Issue", "VariantValueStep", 1, "[redacted]"),
        ("Mail", "VariantValueStep", 1, "Grant.Open(777333) -> Grant.Shut(777333)"),
        ("Nickel", "RoundingModeFlip", 1, "HalfUp -> HalfDown"),
        ("Nickel", "RoundingDigitStep", 1, "[redacted]"),
        ("Nickel", "RoundingDigitStep", 1, "[redacted]"),
        ("Plain", "VariantValueStep", 1, "Grant.Open(333222) -> Grant.Shut(333222)"),
        ("Spread", "ParameterTransposition", 1, "(a: Integer, b: Integer) -> (b: Integer, a: Integer)"),
        ("Spread", "GuardDeletion", 1, "if (a > b) { … } -> (removed)"),
        ("Spread", "RelationalSwap", 1, "> -> >="),
        ("Spread", "ArithmeticSwap", 1, "- -> +"),
        ("Spread", "ArithmeticSwap", 2, "- -> +"),
        ("Stash", "VariantValueStep", 1, "[redacted]"),
        ("Third", "RoundingModeFlip", 1, "HalfUp -> HalfDown"),
        ("Third", "RoundingDigitStep", 1, "to 2 -> to 1"),
        ("Third", "RoundingDigitStep", 1, "to 2 -> to 3"),
        ("Third", "ArithmeticSwap", 1, "/ -> *"),
    ];

    [Fact]
    public void AnEdit_ShowsNoValueATaggedReturnStates_FreshOrReused()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-edit-redaction-" + Guid.NewGuid().ToString("N"));
        try
        {
            CliCommandHarness.MakeRoot(root);
            File.WriteAllText(Path.Combine(root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
            File.WriteAllText(Path.Combine(root, "Probe.trulic"), EditSource);
            var generated = Path.Combine(root, "docs", "generated");
            Dictionary<string, string> Pages() =>
                Directory.GetFiles(generated).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);

            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore", "--update-baseline");
            Assert.True(exit == 1, output);
            Assert.Contains("Mutation: 26 variant(s) from 10 changed declaration(s)", output, StringComparison.Ordinal);
            var fresh = Pages();

            // The docs.json lists the variants three times: the system's, the
            // module's and each owner's evidence.
            var json = JsonNode.Parse(fresh["docs.json"])!;
            var module = json["modules"]![0]!;
            static IEnumerable<string> Edits(IEnumerable<JsonNode?> variants) => variants
                .Select(v => $"{v!["subject"]!.GetValue<string>()} {v["op"]!.GetValue<string>()} #{v["occurrence"]!.GetValue<int>()}: {v["edit"]!.GetValue<string>()}")
                .Order(StringComparer.Ordinal);
            var expected = ShownEdits.Select(e => $"Probe.Edits.{e.Subject} {e.Op} #{e.Occurrence}: {e.Edit}").Order(StringComparer.Ordinal).ToList();
            Assert.Equal(expected, Edits(json["evidence"]!["variants"]!.AsArray()));
            Assert.Equal(expected, Edits(module["evidence"]!["variants"]!.AsArray()));
            // A function owns the variants of its own body, each once; two hidden edits can read alike.
            var owners = module["outcomeOwners"]!.AsArray().ToDictionary(owner => owner!["target"]!.GetValue<string>(),
                owner => Edits(owner!["evidence"]?["variants"]?.AsArray() ?? []).ToList());
            Assert.Equal(ShownEdits.Select(e => $"Probe.Edits.{e.Subject}").Distinct().Order(StringComparer.Ordinal), owners.Keys.Order(StringComparer.Ordinal));
            foreach (var (target, shown) in owners)
                Assert.Equal(expected.Where(edit => edit.StartsWith(target + " ", StringComparison.Ordinal)), shown);
            Assert.Equal(5, ShownEdits.Count(e => e.Edit == "[redacted]"));

            // The unresolved comparison's Trust row, on the page and in the HTML.
            const string trust = "| unresolved comparison | `Blend` | `ArgumentTransposition [redacted] #1` | [redacted]; seed 1285;";
            Assert.Equal(1, fresh["Probe.Edits.md"].Split('\n').Count(line => line.StartsWith(trust, StringComparison.Ordinal)));
            Assert.Contains("<code>ArgumentTransposition [redacted] #1</code>", fresh["index.html"], StringComparison.Ordinal);
            foreach (var (name, text) in fresh)
                foreach (var secret in new[] { "987654", "555111", "432543", "by 0.05" })
                    Assert.False(text.Contains(secret, StringComparison.Ordinal), $"{name} shows {secret}");

            // The baseline keeps every edit as the run measured it.
            var baseline = File.ReadAllText(Path.Combine(root, "mutation-baseline.json"));
            foreach (var raw in new[] { "Grant.Open(987654) -> Grant.Shut(987654)", "Grant.Open(555111) -> Grant.Shut(555111)",
                         "by 0.05 -> by 0.005", "by 0.05 -> by 0.5", "Spread(987654, 555111) -> Spread(555111, 987654)" })
                Assert.Contains(raw, baseline, StringComparison.Ordinal);
            Assert.DoesNotContain("[redacted]", baseline, StringComparison.Ordinal);

            // A second build reuses every variant from the baseline and writes the same docs.
            (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore", "--update-baseline");
            Assert.True(exit == 1, output);
            Assert.Contains("Mutation: 0 variant(s) from 0 changed declaration(s)", output, StringComparison.Ordinal);
            Assert.Equal(fresh, Pages());
            Assert.Equal(baseline, File.ReadAllText(Path.Combine(root, "mutation-baseline.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
