using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The mutation evidence a build writes into its docs holds text the run
/// made: a variant's edit, Z3's witness, the row it names, and the cause.
/// A value bound to a field or a parameter that carries <c>@Secret</c> or
/// another <c>blocks</c> tag never reaches a doc page (ADR-0017), so the
/// docs show such text as the placeholder, while the mutation baseline
/// keeps each variant's identity as the run measured it (#1392). A
/// <c>@PII</c> value, which no <c>blocks</c> clause guards, stays shown.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsMutationRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-mutation-redaction-" + Guid.NewGuid().ToString("N"));

    // Each tagged value is a number no other text of the page holds.
    private const string Source = """
        module Probe.MutationText

        tag Secret propagates blocks [Logging]
        tag Vault propagates blocks [Docs]
        tag PII propagates

        union Grant {
          Open(@Secret S: Integer, @Vault V: Integer, @PII P: Integer)
          Shut(@Secret S: Integer, @Vault V: Integer, @PII P: Integer)
        }

        pure Issue(n: Integer): Grant
          verify "issues" { (1) == Grant.Open { S: 987654, V: 555111, P: 777333 } }
        {
          return Grant.Open { S: 987654, V: 555111, P: 777333 };
        }

        pure Gate(pin: @Secret Integer): Boolean
          verify "gate" {
            (5) == false
            (2000001) == true
          }
        {
          return pin > 1000001;
        }

        pure Locked(code: @Vault Integer): Boolean
          verify "locked" {
            (5) == false
            (4000002) == true
          }
        {
          return code > 2000002;
        }

        pure Mailed(mail: @PII Integer): Boolean
          verify "mailed" {
            (5) == false
            (6000003) == true
          }
        {
          return mail > 3000003;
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

        // The run made each text: the variant of the returned value, and a
        // witness Z3 found for each surviving `>=` at the boundary.
        var baseline = File.ReadAllText(Path.Combine(_root, "mutation-baseline.json"));
        foreach (var measured in new[] { "987654", "555111", "777333", "1000001", "2000002", "3000003" })
            Assert.Contains(measured, baseline, StringComparison.Ordinal);

        var pages = Directory.GetFiles(generated).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);
        foreach (var (name, text) in pages)
            foreach (var secret in new[] { "987654", "555111", "1000001", "2000002" })
                Assert.False(text.Contains(secret, StringComparison.Ordinal), $"{name} shows {secret}");

        var variants = JsonNode.Parse(pages["docs.json"])!["modules"]![0]!["evidence"]!["variants"]!.AsArray()
            .Select(v => v!).ToList();
        string Text(JsonNode variant) => variant.ToJsonString();
        // The control: a PII witness is shown.
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Mailed"
            && Text(v).Contains("mail = 3000003", StringComparison.Ordinal));
        // The redacted texts are the placeholder, not dropped.
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Gate"
            && v["witness"]?.GetValue<string>() == "[redacted]");
        Assert.Contains(variants, v => v["subject"]!.GetValue<string>() == "Probe.MutationText.Issue"
            && v["edit"]!.GetValue<string>() == "[redacted]");
    }
}
