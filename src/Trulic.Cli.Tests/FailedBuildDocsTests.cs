using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Trulic.Compiler.Docs;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for #939: a failed <c>trulic compile</c> refreshes every
/// requested documentation format as a unit, keeps the nonzero exit code, shows
/// the build failure prominently separately from per-claim verdicts, renders
/// valid independent modules with redaction intact and claims marked not run,
/// identifies invalid and dependency-blocked modules, and reports stale output
/// when the folder cannot be replaced.
/// </summary>
public sealed class FailedBuildDocsTests : IDisposable
{
    private readonly List<string> _roots = [];
    private static readonly JsonSchema Schema = LoadSchema();

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static JsonSchema LoadSchema()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "docs", "spec", "doc-artifact.schema.json");
            if (File.Exists(candidate))
                return JsonSchema.FromText(File.ReadAllText(candidate));
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException("Could not locate docs/spec/doc-artifact.schema.json.");
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine([dir, .. parts]);
            if (File.Exists(candidate))
                return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException($"Could not locate {Path.Combine(parts)}.");
    }

    private static void AssertConformsToSchema(string docsJsonText)
    {
        var result = Schema.Evaluate(JsonNode.Parse(docsJsonText), new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, "docs.json failed schema validation:\n" + string.Join("\n",
            (result.Details ?? []).Where(d => !d.IsValid && d.Errors is not null)
                .SelectMany(d => d.Errors!.Select(e => $"  {d.InstanceLocation} ({e.Key}): {e.Value}"))));
    }

    private string NewRoot(string config = """{ "docs": { "formats": ["markdown", "json", "html"] } }""")
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-failed-docs-" + Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "trulic.json"), config);
        return root;
    }

    private static string[] GeneratedEntries(string root) =>
        Directory.GetFileSystemEntries(Path.Combine(root, "docs", "generated"))
            .Select(p => Path.GetFileName(p)!)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string ReadGenerated(string root, string name) =>
        File.ReadAllText(Path.Combine(root, "docs", "generated", name));

    [Fact]
    public void FailedShipmentShowsTheFirstMismatchAndTheStateAfterEachStep()
    {
        var root = NewRoot();
        var orders = File.ReadAllText(RepoFile("examples", "Orders.trulic"));
        File.WriteAllText(Path.Combine(root, "Orders.trulic"), orders.Replace(
            "then Ship() is { Status: OrderStatus.Shipped }", "then Ship() is { Status: OrderStatus.Paid }", StringComparison.Ordinal));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile",
            "--explore-rule", "Commerce.Orders.Order", "--explore-budget", "50");
        Assert.True(exit == 1 && output.Contains("Step 5 · Ship · failed", StringComparison.Ordinal), output);
        var json = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(json);
        using var docs = JsonDocument.Parse(json);
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty("entities")[0].GetProperty("transitionGraph");
        var steps = graph.GetProperty("verifications")[0].GetProperty("assertions").EnumerateArray()
            .Where(a => a.TryGetProperty("history", out _)).Select(a => a.GetProperty("history").GetProperty("observation")).ToArray();
        Assert.Equal(["Draft", "Paid", "Paid", "Paid", "Shipped"], steps.Select(s => s.GetProperty("after").GetString()));
        Assert.Equal(["Draft", "Draft", "Paid", "Paid", "Paid"], steps.Select(s => s.GetProperty("before").GetString()));
        Assert.Equal(["Status"], steps.Where(s => s.TryGetProperty("mismatch", out _)).Select(s => s.GetProperty("mismatch").GetString()));
        Assert.Equal(["Status", "Status"], steps.SelectMany(s => s.TryGetProperty("changes", out var changes)
            ? changes.EnumerateArray().Select(c => c.GetProperty("path").GetString()) : []));
        var routes = graph.GetProperty("transitions").EnumerateArray().ToArray();
        Assert.Equal(["Draft", "Paid", "Draft", "Paid"], routes.Select(r => r.GetProperty("from").GetString()));
        Assert.Equal(["Pay", "Ship", "Cancel", "Cancel"], routes.Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(["verified,verifiedRejection,verified", "failed", "verified", ""], routes.Select(r =>
            r.TryGetProperty("examples", out var examples) ? string.Join(",", examples.EnumerateArray()
                .Select(e => e.GetProperty("kind").GetString())) : ""));
        Assert.True(routes[0].GetProperty("explored").GetBoolean());
        Assert.True(routes[0].GetProperty("exploredRejection").GetBoolean());
        foreach (var page in new[] { "Commerce.Orders.md", "index.html" })
            Assert.Contains("First mismatch · Status · expected OrderStatus.Paid · observed Shipped", ReadGenerated(root, page));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedModuleStillProtectsItsSharedDecision(bool syntaxError)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Rates.trulic"), """
            module Rates [#InternalTerms]
            [#InternalTerms]: "Confidential policy" { reference "https://example.com/hidden" }
            """);
        File.WriteAllText(Path.Combine(root, "Billing.trulic"), $$"""
            module Billing
            tag Secret redacts
            pure Fee(pin: @Secret Integer): Integer {
                return pin [#Rates.InternalTerms]
                verify "identity" { (2) == 2 }
            }
            const Wrong: Integer = {{(syntaxError ? "" : "\"bad\"")}}
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", []);
        Assert.True(exit == 1, output);
        var json = ReadGenerated(root, "docs.json");
        var decisions = JsonNode.Parse(json)!["decisions"]?.AsArray();
        if (syntaxError)
            Assert.Null(decisions);
        else
            Assert.True(Assert.Single(decisions!)!["restricted"]!.GetValue<bool>());
        foreach (var text in GeneratedEntries(root).Select(name => ReadGenerated(root, name)).Append(output))
            Assert.DoesNotMatch("InternalTerms|Confidential policy|example.com/hidden", text);
    }

    private string ExampleLibrary()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Lib.trulic"), """
            module Audit.Lib
            tag Secret redacts
            tag Vault redacts
            shape Leaf {
                @Secret V: Integer
                Open: Integer
            }
            shape Item {
                Part: Leaf
                @Vault Hidden: Leaf
                example One {
                    Part: Leaf { V: 93847162, Open: 24 }
                    Hidden: Leaf { V: 93847163, Open: 93847164 }
                }
            }
            """);
        return root;
    }

    private static JsonNode CompileExamples(string root, bool passes, params string[] options)
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile",
            [.. options, "--report", "junit=cases.xml", "--report", "trx=cases.trx"]);
        Assert.True(exit == (passes ? 0 : 1), output);
        var json = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(json);
        Assert.DoesNotMatch("9384716[2-6]", output);
        foreach (var name in GeneratedEntries(root))
            Assert.DoesNotMatch("9384716[2-6]", ReadGenerated(root, name));
        foreach (var file in new[] { "cases.xml", "cases.trx" })
            Assert.DoesNotMatch("9384716[2-6]", File.ReadAllText(Path.Combine(root, file)));
        return JsonNode.Parse(json)!["modules"]![1]!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExampleFields_ProtectOnlyTheResultsThatDependOnThem(bool passes)
    {
        var root = ExampleLibrary();
        File.WriteAllText(Path.Combine(root, "Use.trulic"), $$"""
            module Audit.Use
            import Audit.Lib as L
            private pure Copy(n: Integer): Integer { return n }
            pure Read(n: Integer): Integer
            {
                return Copy(n)

                verify "read" {
                    (Item.One.Part.V) == {{(passes ? 93847162 : 93847165)}}
                    (L.Item.One.Hidden.Open) == {{(passes ? 93847164 : 93847166)}}
                    (L.Item.One.Part.V.Copy()) == 93847162
                    (L.Item.One.Part.Open.Copy()) == 24
                    (Item.One.Part.Open) == 24
                    (24) == Item.One.Part.{{(passes ? "Open" : "V")}}
                }
            }
            pure Fixed(n: Integer): Integer
            {
                return 42

                verify "fixed" { (L.Item.One.Part.V) == 42 }
            }
            """);
        var path = Path.Combine(root, "Use.trulic");
        var expected = File.ReadAllText(path)
            .Replace("L.Item.One.Part.V.Copy()", "Copy(L.Item.One.Part.V)", StringComparison.Ordinal)
            .Replace("L.Item.One.Part.Open.Copy()", "Copy(L.Item.One.Part.Open)", StringComparison.Ordinal);
        Assert.Equal(0, CliCommandHarness.RunIn<CompileFixCommand>(root, "fix").ExitCode);
        Assert.Equal(Compiler.Formatting.Formatter.Format(expected).Output, File.ReadAllText(path));
        Assert.Equal((0, "Nothing to fix across 2 file(s).\n"), CliCommandHarness.RunIn<CompileFixCommand>(root, "fix"));
        var functions = CompileExamples(root, passes)["functions"]!.AsArray();
        var rows = functions.SelectMany(f => f!["verifications"]?.AsArray() ?? [])
            .SelectMany(block => block!["assertions"]!.AsArray()).ToArray();
        Assert.Equal(["redacted", "redacted", "redacted", "24", "24", passes ? "Item.One.Part.Open" : "Item.One.Part.V", "42"], rows.Select(row =>
        {
            var value = row!["expected"]!["value"]!;
            return (value["text"] ?? value["kind"])!.GetValue<string>();
        }));
        var result = passes ? "verified" : "failed";
        Assert.Equal([result, result, "verified", "verified", "verified", result, "verified"],
            rows.Select(row => row!["example"]!["result"]!["kind"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExampleFields_ProtectOnlyTheFactsThatDependOnThem(bool passes)
    {
        var root = ExampleLibrary();
        File.WriteAllText(Path.Combine(root, "Use.trulic"), $$"""
            module Audit.Use
            import Audit.Lib as L
            union Ev {
                Add(Amount: Integer)
                Set(Amount: Integer, Step: Integer)
                Copy
            }
            shape View {
                N: Integer
                Last: Integer
                Count: Integer
                transitions {
                    init { N: 4, Last: 0, Count: 0 }
                    Ev {
                        Add evt: _ => with { N: N + evt.Amount, Count: Count + 1 }
                        Set evt: _ => with { N: evt.Amount, Count: evt.Step }
                        Copy: _ => with { Last: N }
                    }
                    verify "rows" {
                        [Ev.Add(Item.One.Part.V), Ev.Copy] is { N: 93847166, Last: {{(passes ? 93847166 : 93847165)}}, Count: 1 }
                        [Ev.Set { Step: 1, Amount: L.Item.One.Hidden.Open }, Ev.Copy] is { N: 93847164, Last: 93847164, Count: 1 }
                        [Ev.Add(20), Ev.Copy] is { N: 24, Last: 24, Count: 1 }
                    }
                }
            }
            """);
        AssertTransitionResults(CompileExamples(root, passes, "--no-explore"), passes ? 0 : 1,
            "N=redacted, Last=redacted, Count=1",
            "N=redacted, Last=redacted, Count=1",
            "N=24, Last=24, Count=1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExampleFields_ProtectFactTargetsAndTheStateASequenceStartsFrom(bool passes)
    {
        var root = ExampleLibrary();
        var expected = passes ? 93847162 : 93847165;
        File.WriteAllText(Path.Combine(root, "Use.trulic"), $$"""
            module Audit.Use
            import Audit.Lib as L
            union Ev { Pay(Amount: Integer), Post(Amount: Integer) }
            union Payment {
                Open
                Paid(Amount: Integer)
                Posted(Amount: Integer, Code: Integer)
                transitions {
                    init Open
                    Ev {
                        Pay(a): _ => Paid(a)
                        Post(a): _ => Posted { Amount: a, Code: 12 }
                    }
                    verify "pay" {
                        [Ev.Pay(Item.One.Part.V)] == Paid({{expected}})
                        [Ev.Pay(5)] == Paid(5)
                        [Ev.Post(Item.One.Part.V)] == Posted { Code: 12, Amount: 93847162 }
                    }
                }
            }
            union State { Open, Paid(Amount: Integer) }
            shape Account {
                Status: State
                Note: Integer
                transitions on Status {
                    init { Status: Open, Note: 0 }
                    Ev {
                        Post: _ => unchanged
                        Pay(a): Open => Paid(a)
                        Pay: Paid(x) => unchanged with { Note: x }
                    }
                    verify "pay" {
                        [Ev.Pay(Item.One.Part.V)] is { Status: Paid({{expected}}), Note: 0 }
                        [Ev.Pay(1)] from Paid(L.Item.One.Part.V) is { Status: Paid({{expected}}), Note: {{expected}} }
                        [Ev.Post(5)] is { Status: Open, Note: 0 }
                        [Ev.Pay(5)] is { Status: Paid(5), Note: 0 }
                        [Ev.Pay(1)] from Paid(5) is { Status: Paid(5), Note: 5 }
                    }
                }
            }
            """);
        var module = CompileExamples(root, passes);
        var union = module["unions"]![1]!["transitionGraph"]!;
        var rows = union["verifications"]![0]!["assertions"]!.AsArray();
        Assert.Equal(["==", "==", "=="], rows.Select(row => row!["expected"]!["op"]!.GetValue<string>()));
        Assert.Equal(["Paid([redacted])", "Paid(5)", "Posted { Code: 12, Amount: [redacted] }"],
            rows.Select(row => row!["expected"]!["value"]!["text"]!.GetValue<string>()));
        Assert.Equal([passes ? "verified" : "failed", "verified", "verified"],
            rows.Select(row => row!["example"]!["result"]!["kind"]!.GetValue<string>()));
        AssertTransitionResults(module, passes ? 0 : 2,
            "Status=redacted, Note=0", "Status=redacted, Note=redacted",
            "Status=Open, Note=0", "Status=Paid(5), Note=0", "Status=Paid(5), Note=5");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExampleFields_ProtectTypeCaseFactsThroughProjectionsAndCalls(bool passes)
    {
        var root = ExampleLibrary();
        var expected = passes ? 93847162 : 93847165;
        File.WriteAllText(Path.Combine(root, "Use.trulic"), $$"""
            module Audit.Use
            import Audit.Lib as L
            union Input(Leaf)
            private pure AsLeaf(l: Leaf): Leaf { return l }
            private pure AsInput(l: Leaf): Input { return l }
            union State {
                Idle
                Got(N: Integer, Code: Integer)
                transitions {
                    init Idle
                    Input { Leaf l: _ => Got { N: l.V, Code: l.Open } }
                    verify "read" {
                        [Item.One.Part] == Got { N: {{expected}}, Code: 24 }
                        [L.Item.One.Part] == Got { N: 93847162, Code: 24 }
                        [AsLeaf(Item.One.Part)] == Got { N: 93847162, Code: 24 }
                        [AsInput(Item.One.Part)] == Got { N: 93847162, Code: 24 }
                    }
                }
            }
            """);
        var module = CompileExamples(root, passes);
        var rows = module["unions"]![1]!["transitionGraph"]!["verifications"]![0]!["assertions"]!.AsArray();
        Assert.Equal([passes ? "verified" : "failed", "verified", "verified", "verified"],
            rows.Select(row => row!["example"]!["result"]!["kind"]!.GetValue<string>()));
        Assert.All(rows, row => Assert.Equal("Got { N: [redacted], Code: 24 }", row!["expected"]!["value"]!["text"]!.GetValue<string>()));
    }

    [Fact]
    public void ExampleFields_ProtectThePayloadWhenACallChoosesTheFact()
    {
        var root = ExampleLibrary();
        File.WriteAllText(Path.Combine(root, "Use.trulic"), """
            module Audit.Use
            import Audit.Lib as L
            union Ev { Add(N: Integer) }
            private pure Event(n: Integer): Ev { return Ev.Add(n) }
            union State {
                Idle
                Got(N: Integer)
                transitions {
                    init Idle
                    Ev { Add(n): _ => Got(n) }
                    verify "read" {
                        [Event(L.Item.One.Part.V)] == Got(93847162)
                        [Event(Item.One.Part.Open)] == Got(24)
                    }
                }
            }
            """);
        var module = CompileExamples(root, true);
        var rows = module["unions"]![1]!["transitionGraph"]!["verifications"]![0]!["assertions"]!.AsArray();
        Assert.Equal(["Got([redacted])", "Got(24)"],
            rows.Select(row => row!["expected"]!["value"]!["text"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExampleFields_ProtectOnlyTheCommandWritesThatDependOnThem(bool passes)
    {
        var root = ExampleLibrary();
        File.WriteAllText(Path.Combine(root, "Use.trulic"), $$"""
            module Audit.Use
            import Audit.Lib as L
            private pure Copy(n: Integer): Integer { return n }
            shape Counter {
                Count: Integer
                Label: Integer
                transitions {
                    init { Count: 0, Label: 0 }
                    Set(n: Integer): _ => with { Count: Copy(n), Label: 12 }
                    verify "set" {
                        Set(Counter { Count: 0, Label: 0 }, L.Item.One.Part.V) is { Count: {{(passes ? 93847162 : 93847165)}}, Label: 12 }
                        Set(Counter { Count: 0, Label: 0 }, 24) is { Count: 24, Label: 12 }
                    }
                }
            }
            """);
        AssertTransitionResults(CompileExamples(root, passes), passes ? 0 : 1, "Count=redacted, Label=12", "Count=24, Label=12");
    }

    private static void AssertTransitionResults(JsonNode module, int failures, params string[] expected)
    {
        var graph = module["shapes"]![0]!["transitionGraph"]!;
        var rows = graph["verifications"]![0]!["assertions"]!.AsArray();
        Assert.Equal(expected.Length, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i]!;
            Assert.Equal(i < failures ? "failed" : "verified", row["example"]!["result"]!["kind"]!.GetValue<string>());
            Assert.Equal("matches", row["expected"]!["kind"]!.GetValue<string>());
            var items = row["expected"]!["items"]!.AsArray();
            Assert.Equal(expected[i], string.Join(", ", items.Select(item =>
            {
                var value = item!["value"]!;
                return $"{item["path"]}={value["text"] ?? value["kind"]}";
            })));
        }
    }

    [Fact]
    public void ReturnTag_HidesTheArgumentOfAnImportedProtectedParameter()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Policy.trulic"), """
            module Shop.Policy
            tag Secret propagates redacts
            tag Level { N: String }
            pure Show(x: String): String
            {
              return x

              verify "show" { ("visible") == "visible" }
            }
            pure Label(_x: @Secret String): String
            {
              return "public"

              verify "label" { ("HIDDEN_INPUT_51") == "public" }
            }
            """);
        File.WriteAllText(Path.Combine(root, "Use.trulic"), """
            module Shop.Use
            import Shop.Policy
            union Status {
              Found(@Level(N: Policy.Show("PUBLIC_TAG_53")) X: Integer)
            }
            pure Mid(n: Integer): @Level(N: Policy.Label("HIDDEN_TAG_52")) Integer
            {
              return n

              verify "one" { (1) == 1 }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(exit == 0, output);
        var json = ReadGenerated(root, "docs.json");
        using var docs = JsonDocument.Parse(json);
        var consumer = docs.RootElement.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Shop.Use");
        var tag = Assert.Single(consumer.GetProperty("functions")[0].GetProperty("returnTags").EnumerateArray());
        Assert.Equal("@Level(N: Policy.Label([redacted]))", tag.GetProperty("text").GetString());
        var field = consumer.GetProperty("unions")[0].GetProperty("variants")[0].GetProperty("fields")[0];
        var visible = Assert.Single(field.GetProperty("tags").EnumerateArray());
        Assert.Equal("@Level(N: Policy.Show(\"PUBLIC_TAG_53\"))", visible.GetProperty("text").GetString());
        foreach (var file in Directory.GetFiles(Path.Combine(root, "docs", "generated"), "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("HIDDEN_", File.ReadAllText(file));
    }

    [Fact]
    public void UnknownDestination_WithholdsTheModuleAndItsConsumers()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Tags.trulic"), """
            module Shop.Tags
            tag Vault propagates blocks [Logging]
            shape Account {
              @Vault
              Pin: String
              example Sample { Pin: "LEGACY_FIELD_41" }
            }
            """);
        File.WriteAllText(Path.Combine(root, "Use.trulic"), """
            module Shop.Use
            import Shop.Tags
            pure Echo(x: @Vault String): String
            {
              return x

              verify "copy" { ("LEGACY_INPUT_42") == "LEGACY_INPUT_42" }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2047", output);
        var text = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(text);
        using var docs = JsonDocument.Parse(text);
        Assert.Empty(docs.RootElement.GetProperty("modules").EnumerateArray());
        foreach (var file in Directory.GetFiles(Path.Combine(root, "docs", "generated"), "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("LEGACY_", File.ReadAllText(file));
    }

    [Fact]
    public void SameTitleAndLocation_KeepTheResultOfEachModuleAfterAnExpectationEdit()
    {
        var root = NewRoot();
        const string source = """
            module Shop.East
            pure Fee(weight: Integer): Integer
            {
              return weight >= 20 ? 9 : 5

              verify "rates" {
                (10) == 5
                (20) == 9
              }
            }
            """;
        var west = source.Replace("Shop.East", "Shop.West", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "East.trulic"), source);
        File.WriteAllText(Path.Combine(root, "West.trulic"), west);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(exit == 0, output);
        using var before = JsonDocument.Parse(ReadGenerated(root, "docs.json"));

        File.WriteAllText(Path.Combine(root, "West.trulic"), west.Replace("(20) == 9", "(20) == 5", StringComparison.Ordinal));
        var (failed, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, failed);
        var text = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(text);
        using var after = JsonDocument.Parse(text);
        Assert.Equal("failed", after.RootElement.GetProperty("build").GetProperty("outcome").GetString());
        var revision = after.RootElement.GetProperty("revision");
        var prior = before.RootElement.GetProperty("revision");
        Assert.Equal(prior.GetProperty("logicDigest").GetString(), revision.GetProperty("logicDigest").GetString());
        Assert.NotEqual(prior.GetProperty("sourceDigest").GetString(), revision.GetProperty("sourceDigest").GetString());
        Assert.Equal(revision.GetProperty("sourceDigest").GetString(), revision.GetProperty("evidenceRevision").GetString());
        var modules = after.RootElement.GetProperty("modules").EnumerateArray().ToArray();
        Assert.Equal(2, modules.Length);
        foreach (var name in new[] { "Shop.East", "Shop.West" })
        {
            var module = Assert.Single(modules, m => m.GetProperty("name").GetString() == name);
            var block = module.GetProperty("functions")[0].GetProperty("verifications")[0];
            var cases = block.GetProperty("assertions").EnumerateArray().Select(a => a.GetProperty("example")).ToList();
            var verdict = name == "Shop.West" ? "failed" : "verified";
            Assert.Equal(verdict, block.GetProperty("result").GetProperty("kind").GetString());
            Assert.Equal(["verified", verdict], cases.Select(c => c.GetProperty("result").GetProperty("kind").GetString()));
            Assert.All(cases, c => Assert.Equal(name + ".Fee", c.GetProperty("reference").GetProperty("target").GetString()));
            Assert.Equal(["5", "9"], cases.Select(c => c.GetProperty("observed").GetProperty("text").GetString()));
        }
    }

    [Fact]
    public void Orders_ParseError_ReplacesAllPreviousFilesWithDiagnosticsAlone()
    {
        var root = NewRoot();
        var ordersText = File.ReadAllText(RepoFile("examples", "Orders.trulic"));
        var ordersPath = Path.Combine(root, "Orders.trulic");
        File.WriteAllText(ordersPath, ordersText);

        // First: clean passing build creates all 4 files.
        var (passExit, passOutput) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(passExit == 0, passOutput);
        Assert.Equal(["Commerce.Orders.md", "GLOSSARY.md", "README.md", "docs.json", "index.html"], GeneratedEntries(root));
        using (var passJson = JsonDocument.Parse(ReadGenerated(root, "docs.json")))
            Assert.Equal("passed", passJson.RootElement.GetProperty("build").GetProperty("outcome").GetString());

        // Path 1 from #939: insert `?` after `type Money:`.
        var broken = ordersText.Replace("type Money:", "type Money: ?", StringComparison.Ordinal);
        Assert.NotEqual(ordersText, broken);
        File.WriteAllText(ordersPath, broken);

        var (failExit, failOutput) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, failExit);
        Assert.Contains("TRULIC1001", failOutput, StringComparison.Ordinal);

        // Previous module page is gone; all requested formats are refreshed as a unit.
        Assert.Equal(["README.md", "docs.json", "index.html"], GeneratedEntries(root));

        var jsonText = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(jsonText);
        using var json = JsonDocument.Parse(jsonText);
        Assert.Equal(DocSystem.ArtifactVersion, json.RootElement.GetProperty("version").GetString());
        Assert.Empty(json.RootElement.GetProperty("modules").EnumerateArray());
        var build = json.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());
        Assert.Contains(build.GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("code").GetString() == "TRULIC1001"
                && d.GetProperty("file").GetString() == "Orders.trulic");
        var unavailable = Assert.Single(build.GetProperty("unavailableModules").EnumerateArray());
        Assert.Equal("Commerce.Orders", unavailable.GetProperty("name").GetString());
        Assert.Equal("invalid", unavailable.GetProperty("kind").GetString());
        Assert.Equal("Orders.trulic", unavailable.GetProperty("file").GetString());

        var readme = ReadGenerated(root, "README.md");
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC1001", readme, StringComparison.Ordinal);
        Assert.Contains("Commerce.Orders", readme, StringComparison.Ordinal);
        Assert.Contains("No valid module model is available", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("Commerce.Orders.md", readme, StringComparison.Ordinal);

        var html = ReadGenerated(root, "index.html");
        Assert.Contains("<title>Build failed — Documentation</title>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"build-banner\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"build-alert\"", html, StringComparison.Ordinal);
        Assert.Contains("TRULIC1001", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"m-Commerce.Orders\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"trust-report\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Orders_MissingRow_ReportsFailedBuildSeparatelyFromPassingClaims()
    {
        var root = NewRoot();
        var ordersText = File.ReadAllText(RepoFile("examples", "Orders.trulic"));
        var ordersPath = Path.Combine(root, "Orders.trulic");

        // Continue from the first payment when the rejection and its retry are absent.
        var without1999 = string.Join("\n", ordersText.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !line.Contains("19.99", StringComparison.Ordinal) && !line.Contains("then Pay(", StringComparison.Ordinal))) + "\n";
        Assert.NotEqual(ordersText.ReplaceLineEndings("\n"), without1999);
        File.WriteAllText(ordersPath, without1999);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3005", output, StringComparison.Ordinal);
        Assert.Contains("TRULIC3017", output, StringComparison.Ordinal);

        Assert.Equal(["Commerce.Orders.md", "GLOSSARY.md", "README.md", "docs.json", "index.html"], GeneratedEntries(root));

        var jsonText = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(jsonText);
        using var json = JsonDocument.Parse(jsonText);
        var build = json.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());
        var codes = build.GetProperty("diagnostics").EnumerateArray()
            .Select(d => d.GetProperty("code").GetString()!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Contains("TRULIC3005", codes);
        Assert.Contains("TRULIC3017", codes);
        Assert.All(build.GetProperty("diagnostics").EnumerateArray(),
            d => Assert.Equal("Commerce.Orders", d.GetProperty("module").GetString()));

        // Actual claim verdicts stay preserved (verified), separate from build.outcome = failed.
        var module = Assert.Single(json.RootElement.GetProperty("modules").EnumerateArray());
        Assert.Equal("Commerce.Orders", module.GetProperty("name").GetString());
        Assert.Equal("verified", module.GetProperty("badge").GetString());
        var rows = module.GetProperty("entities")[0].GetProperty("transitionGraph")
            .GetProperty("verifications")[0].GetProperty("assertions").EnumerateArray().ToList();
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.Equal("verified", row.GetProperty("example").GetProperty("result").GetProperty("kind").GetString()));
        var aliases = module.GetProperty("types").EnumerateArray()
            .SelectMany(t => t.GetProperty("verifications")[0].GetProperty("assertions").EnumerateArray()).ToArray();
        Assert.Equal(5, aliases.Length);
        Assert.All(aliases, row => Assert.Equal("unknown", row.GetProperty("example").GetProperty("execution").GetString()));
        Assert.Equal(["returned", "returned", "returned", "returned", "rejected", "returned"],
            rows.Select(row => row.GetProperty("example").GetProperty("execution").GetString()));

        var readme = ReadGenerated(root, "README.md");
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC3005", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC3017", readme, StringComparison.Ordinal);
        Assert.Contains("_[verified]_ (**build failed**:", readme, StringComparison.Ordinal);

        var page = ReadGenerated(root, "Commerce.Orders.md");
        Assert.Contains("Build failed", page, StringComparison.Ordinal);
        Assert.Contains("TRULIC3005", page, StringComparison.Ordinal);
        Assert.Contains("TRULIC3017", page, StringComparison.Ordinal);
        // Every example passes, and the summary still leads with the failure and the evidence the build lacks.
        var summary = page.Split('\n').SkipWhile(line => !line.StartsWith("**Evidence in this build**", StringComparison.Ordinal))
            .Skip(2).TakeWhile(line => line.Length > 0).Select(line => Regex.Replace(line, @"\]\([^)]*\)", "]")).ToArray();
        Assert.Equal(new[]
        {
            "- **Build:** failed in this module (`TRULIC3005`, `TRULIC3017`)",
            "- **Examples:** 17 passed ([AmountDue] 2, [IsOverdue] 4, [Money] 2, [Rate] 3, [Order] 6)",
            "- **Claims about all inputs:** 1 proven: [AmountDue “no discount leaves the total unchanged”] `forall (order)`",
            "- **Outcomes:** 10 of 11 with passing evidence (10 by examples: [Money] 2, [Rate] 4, [Order] 4) · 1 reached by no example: [Order] line 46",
            "- **Would we notice a change?** [18 changes] · 17 detected · 1 unresolved (1 missed change): [Order]",
            "- **Assumptions and limits:** none listed in the trust report",
        }, summary);

        var html = ReadGenerated(root, "index.html");
        Assert.Contains("class=\"build-alert\"", html, StringComparison.Ordinal);
        Assert.Contains("TRULIC3005", html, StringComparison.Ordinal);
        Assert.Contains("TRULIC3017", html, StringComparison.Ordinal);
        Assert.Contains("href=\"#m-Commerce.Orders\"><span class=\"status failed\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MultiModule_RendersValidIndependentNeighbor_WithRedactionIntact_AndIdentifiesInvalidAndBlockedModules(bool parseError)
    {
        var root = NewRoot();
        const string validCore = """
            module Demo.Core

            pure BaseValue(n: Integer): Integer
            {
              return n + 1

              verify "base" {
                (1) == 2
              }
            }
            """;
        const string middle = """
            module Demo.Middle

            import Demo.Core

            pure Step(n: Integer): Integer
            {
              return BaseValue(n) + 1

              verify "step" {
                (1) == 3
              }
            }
            """;
        const string leaf = """
            module Demo.Leaf

            import Demo.Middle

            pure Final(n: Integer): Integer
            {
              return Step(n) + 1

              verify "final" {
                (1) == 4
              }
            }
            """;
        const string neighbor = """
            module Demo.Neighbor

            tag Secret propagates redacts

            pure Mask(pin: @Secret Integer): Integer
            {
              return 1

              verify "mask" {
                (998877) == 1
              }
            }
            """;

        File.WriteAllText(Path.Combine(root, "Core.trulic"), validCore);
        File.WriteAllText(Path.Combine(root, "Middle.trulic"), middle);
        File.WriteAllText(Path.Combine(root, "Leaf.trulic"), leaf);
        File.WriteAllText(Path.Combine(root, "Neighbor.trulic"), neighbor);

        // Initial passing build writes all 4 module pages.
        var (passExit, passOut) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore");
        Assert.True(passExit == 0, passOut);
        Assert.Equal(
            ["Demo.Core.md", "Demo.Leaf.md", "Demo.Middle.md", "Demo.Neighbor.md", "GOVERNANCE.md", "README.md", "docs.json", "index.html"],
            GeneratedEntries(root));

        // Break Demo.Core (either parse error or semantic error).
        var brokenCore = parseError
            ? "module Demo.Core\n\npure BaseValue(: Integer\n"
            : validCore.Replace("return n + 1", "return n + unknown_symbol", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "Core.trulic"), brokenCore);

        var (failExit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore");
        Assert.Equal(1, failExit);

        // Unit replacement: Core, Middle, Leaf pages are removed; only valid Neighbor + Governance + Index/JSON/HTML remain.
        Assert.Equal(
            ["Demo.Neighbor.md", "GOVERNANCE.md", "README.md", "docs.json", "index.html"],
            GeneratedEntries(root));

        var jsonText = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(jsonText);
        using var json = JsonDocument.Parse(jsonText);
        var build = json.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());

        var unavailable = build.GetProperty("unavailableModules").EnumerateArray()
            .ToDictionary(m => m.GetProperty("name").GetString()!, m => m, StringComparer.Ordinal);
        Assert.Equal(["Demo.Core", "Demo.Leaf", "Demo.Middle"], unavailable.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("invalid", unavailable["Demo.Core"].GetProperty("kind").GetString());
        Assert.Equal("blocked", unavailable["Demo.Middle"].GetProperty("kind").GetString());
        Assert.Equal(["Demo.Core"], unavailable["Demo.Middle"].GetProperty("blockedBy").EnumerateArray().Select(s => s.GetString()!).ToArray());
        Assert.Equal("blocked", unavailable["Demo.Leaf"].GetProperty("kind").GetString());
        Assert.Equal(["Demo.Middle"], unavailable["Demo.Leaf"].GetProperty("blockedBy").EnumerateArray().Select(s => s.GetString()!).ToArray());

        // Valid independent neighbor is rendered, with claims marked notRun (never verified) and redaction intact.
        var renderedModule = Assert.Single(json.RootElement.GetProperty("modules").EnumerateArray());
        Assert.Equal("Demo.Neighbor", renderedModule.GetProperty("name").GetString());
        Assert.False(renderedModule.TryGetProperty("badge", out _));
        var claimResult = renderedModule.GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("result").GetProperty("kind").GetString();
        Assert.Equal("notRun", claimResult);

        foreach (var file in GeneratedEntries(root))
            Assert.DoesNotContain("998877", ReadGenerated(root, file), StringComparison.Ordinal);

        var readme = ReadGenerated(root, "README.md");
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("`Demo.Core`", readme, StringComparison.Ordinal);
        Assert.Contains("`Demo.Middle` (`Middle.trulic`) — blocked by `Demo.Core`", readme, StringComparison.Ordinal);
        Assert.Contains("`Demo.Leaf` (`Leaf.trulic`) — blocked by `Demo.Middle`", readme, StringComparison.Ordinal);
        Assert.Contains("Claims did not run in this attempt.", readme, StringComparison.Ordinal);

        var neighborPage = ReadGenerated(root, "Demo.Neighbor.md");
        Assert.Contains("Build failed", neighborPage, StringComparison.Ordinal);
        Assert.Contains("_[not run]_", neighborPage, StringComparison.Ordinal);
        Assert.Contains("[redacted]", neighborPage, StringComparison.Ordinal);
        Assert.DoesNotContain("_[verified]_", neighborPage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@Secret ", true)]
    [InlineData("@Vault ", true)]
    [InlineData("", false)]
    public void FailedBuild_ProtectsTheWitnessOfAFilterDefect(string tag, bool redact)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Gate.trulic"), $$"""
            module Demo.SecretFilter
            tag Secret propagates redacts
            tag Vault propagates redacts
            pure Gate(pin: {{tag}}Integer): Boolean
            {
              return pin > 0

              verify "one" { (1) == true }
              verify "allowed" forall (pin) where pin + 1 > 0 {
                (pin) == true
              }
            }
            """);

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        using var docs = JsonDocument.Parse(ReadGenerated(root, "docs.json"));
        var defect = Assert.Single(docs.RootElement.GetProperty("build").GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("code").GetString() == "TRULIC3026");
        Assert.Equal(("Gate.trulic", 9, 39), (defect.GetProperty("file").GetString(),
            defect.GetProperty("line").GetInt32(), defect.GetProperty("column").GetInt32()));
        Assert.Equal(redact ? "[redacted]" : "Forall claim 'allowed' on `Demo.SecretFilter.Gate`: arithmetic overflow is reachable "
            + "in the `where` clause — counter-example: pin = 9223372036854775807", defect.GetProperty("message").GetString());
        if (redact)
            foreach (var file in GeneratedEntries(root))
                Assert.DoesNotContain("9223372036854775807", ReadGenerated(root, file), StringComparison.Ordinal);
        foreach (var file in new[] { "README.md", "Demo.SecretFilter.md", "index.html" })
        {
            var text = ReadGenerated(root, file);
            Assert.Contains("TRULIC3026", text, StringComparison.Ordinal);
            Assert.Contains("Gate.trulic(9,39)", text, StringComparison.Ordinal);
            if (!redact) Assert.Contains("pin = 9223372036854775807", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("@Secret ", true)]
    [InlineData("@Vault ", true)]
    [InlineData("", false)]
    public void FailedBuild_ProtectsTheMissingDecisionInput(string tag, bool redact)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Gate.trulic"), $$"""
            module Demo.SecretDecision
            tag Secret propagates redacts
            tag Vault propagates redacts
            pure Gate(pin: {{tag}}Integer): Boolean
            {
              return match pin { <= 8765431 => true, >= 8765433 => false }

              verify "both" {
                (1) == true
                (9000000) == false
              }
            }
            """);
        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile",
            ["--report", "junit=cases.xml", "--report", "trx=cases.trx"]);
        Assert.Equal(1, exit);
        BuildReportTests.Check(root, ("Gate_both_Case1", "Passed"), ("Gate_both_Case2", "Passed"),
            ("vc.table.reach.Gate.6_22", "Passed"), ("vc.table.reach.Gate.6_42", "Passed"),
            ("TRULIC3027 Demo.SecretDecision.Gate (6,10)", "Failed"), ("Explore Demo.SecretDecision.Gate", "Failed"));
        foreach (var file in new[] { "cases.xml", "cases.trx" })
        {
            var xml = File.ReadAllText(Path.Combine(root, file));
            Assert.Contains(redact ? "(Failed): [redacted]" : "pin = 8765432", xml);
            if (redact) Assert.DoesNotContain("8765432", xml);
        }
        using var docs = JsonDocument.Parse(ReadGenerated(root, "docs.json"));
        var gap = Assert.Single(docs.RootElement.GetProperty("build").GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("code").GetString() == "TRULIC3027");
        Assert.Equal(("Gate.trulic", 6, 10), (gap.GetProperty("file").GetString(),
            gap.GetProperty("line").GetInt32(), gap.GetProperty("column").GetInt32()));
        Assert.Equal(redact ? "[redacted]" : "match in `Gate` is not exhaustive: no arm matches pin = 8765432",
            gap.GetProperty("message").GetString());
        if (redact)
            foreach (var file in GeneratedEntries(root))
                Assert.DoesNotContain("8765432", ReadGenerated(root, file), StringComparison.Ordinal);
        else
            foreach (var file in new[] { "README.md", "Demo.SecretDecision.md", "index.html" })
                Assert.Contains("pin = 8765432", ReadGenerated(root, file), StringComparison.Ordinal);
    }

    [Fact]
    public void FailedBuild_RedactsProtectedValuesInDiagnosticsAndPreservesNoResultVerdicts()
    {
        var root = NewRoot();
        const string source = """
            module Demo.RedactedFail

            tag Secret propagates redacts

            pure Gate(pin: @Secret Integer): Boolean
            {
              if (pin > 8765432) {
                return true
              }
              return false

              verify "partial" {
                (555999) == false
              }
            }

            pure Pending(n: Integer): Integer
            {
              return n

              verify "pending" {
              }
              verify "ok" {
                (1) == 1
              }
            }
            """;
        File.WriteAllText(Path.Combine(root, "Redacted.trulic"), source);

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);

        // Neither the @Secret row input nor a witness for the @Secret parameter may appear in any doc format.
        foreach (var file in GeneratedEntries(root))
        {
            var text = ReadGenerated(root, file);
            Assert.DoesNotContain("555999", text, StringComparison.Ordinal);
            Assert.DoesNotContain("8765433", text, StringComparison.Ordinal);
        }

        var jsonText = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(jsonText);
        using var json = JsonDocument.Parse(jsonText);
        var build = json.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());
        Assert.Contains(build.GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("code").GetString() == "TRULIC3005" && d.GetProperty("message").GetString() == "[redacted]");
        Assert.Contains(build.GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("code").GetString() == "TRULIC3017" && d.GetProperty("message").GetString() == "[redacted]");

        // Pending's empty verify block preserves `noResult` (never replaced with `verified`),
        // and the module rollup folds verified + unanswered to `unverified` (#930, #940).
        var module = Assert.Single(json.RootElement.GetProperty("modules").EnumerateArray());
        Assert.Equal("unverified", module.GetProperty("badge").GetString());
        var pending = module.GetProperty("functions").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Pending");
        Assert.Equal("noResult", pending.GetProperty("verifications")[0].GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void NoModuleHeader_ParseFailure_ShowsDiagnosticsAloneByRelativeFilePath()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Broken.trulic"), "? not a module\n");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(["README.md", "docs.json", "index.html"], GeneratedEntries(root));

        var jsonText = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(jsonText);
        using var json = JsonDocument.Parse(jsonText);
        Assert.Empty(json.RootElement.GetProperty("modules").EnumerateArray());
        var unavailable = Assert.Single(json.RootElement.GetProperty("build").GetProperty("unavailableModules").EnumerateArray());
        Assert.Equal("Broken.trulic", unavailable.GetProperty("name").GetString());
        Assert.Equal("invalid", unavailable.GetProperty("kind").GetString());
    }

    [Fact]
    public void FailedBuild_WhenOutputCannotBeReplaced_ReportsWriteFailureAndMarksPreviousOutputStale()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Demo.Stale

            pure Ok(n: Integer): Integer
            {
              return n

              verify "ok" {
                (1) == 1
              }
            }
            """);

        var (passExit, passOut) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(passExit == 0, passOut);
        var generated = Path.Combine(root, "docs", "generated");
        var previousReadme = File.ReadAllText(Path.Combine(generated, "README.md"));

        // Break the file and fail the swap so the old passing docs cannot be replaced.
        File.WriteAllText(Path.Combine(root, "M.trulic"), "module Demo.Stale\n\npure Ok(: Integer\n");
        using (DocsOutput.Override(new DocsOutputHooks(MoveStaging: (_, _) => throw new IOException("folder is locked"))))
        {
            var (failExit, failOutput) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
            Assert.Equal(1, failExit);
            var joined = System.Text.RegularExpressions.Regex.Replace(failOutput, @"\s+", " ");
            Assert.Contains($"Error: could not write the docs into {generated}: folder is locked.", joined, StringComparison.Ordinal);
            Assert.Contains("The previous docs in this folder were not replaced and are stale.", joined, StringComparison.Ordinal);
            Assert.Equal(previousReadme, File.ReadAllText(Path.Combine(generated, "README.md")));
        }
    }

    [Fact]
    public void ExecutionAbort_MissingExternImpl_MarksExternInvalid_BlocksDependent_AndRendersNeighbor()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Ext.trulic"), """
            extern module Demo.Ext impl "Ext.impl.cs"

            union ExtKind {
              Fast
              Slow
            }

            public extern Run(x: Integer): Integer
              because "host implementation"
              verify "runs" {
                (1) == 1
              }
            """);
        File.WriteAllText(Path.Combine(root, "Consumer.trulic"), """
            module Demo.Consumer

            import Demo.Ext

            pure IsFast(kind: ExtKind): Boolean
            {
              return match kind {
                Fast => true
                Slow => false
              }

              verify "fast" {
                (ExtKind.Fast) == true
                (ExtKind.Slow) == false
              }
            }
            """);
        File.WriteAllText(Path.Combine(root, "App.trulic"), """
            module Demo.App

            pure Double(x: Integer): Integer
            {
              return x * 2

              verify "doubles" {
                (2) == 4
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3012", output, StringComparison.Ordinal);

        Assert.Equal(["Demo.App.md", "README.md", "docs.json", "index.html"], GeneratedEntries(root));

        var jsonText = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(jsonText);
        using var json = JsonDocument.Parse(jsonText);
        var build = json.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());

        var unavailable = build.GetProperty("unavailableModules").EnumerateArray()
            .ToDictionary(m => m.GetProperty("name").GetString()!, m => m, StringComparer.Ordinal);
        Assert.Equal(["Demo.Consumer", "Demo.Ext"], unavailable.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("invalid", unavailable["Demo.Ext"].GetProperty("kind").GetString());
        Assert.Equal("Ext.trulic", unavailable["Demo.Ext"].GetProperty("file").GetString());
        Assert.Equal("blocked", unavailable["Demo.Consumer"].GetProperty("kind").GetString());
        Assert.Equal(["Demo.Ext"], unavailable["Demo.Consumer"].GetProperty("blockedBy").EnumerateArray().Select(s => s.GetString()!).ToArray());

        var diag = Assert.Single(build.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("TRULIC3012", diag.GetProperty("code").GetString());
        Assert.Equal("Demo.Ext", diag.GetProperty("module").GetString());
        Assert.Equal("Ext.trulic", diag.GetProperty("file").GetString());

        var rendered = Assert.Single(json.RootElement.GetProperty("modules").EnumerateArray());
        Assert.Equal("Demo.App", rendered.GetProperty("name").GetString());
        Assert.Equal("notRun", rendered.GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("result").GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProtectedValuesStayOutOfChecksExamplesAndSearch(bool fail)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Contact.trulic"), $$"""
            module Audit.Contact
            tag Secret propagates redacts
            tag Vault propagates redacts
            tag Public
            error E {
              Invalid(@Secret Name: String)
            }
            shape Card {
              @Vault
              Pin: String
              Label: String
            }
            private pure Copy(x: String): @Public String {
              return x
            }
            pure Echo(x: @Secret String): String
            {
              return Copy(x)

              verify "copy" { ("CANARY47") == "CANARY47" }
            }
            pure Read(card: Card): String
            {
              return card.Pin

              verify "field" { (Card { Pin: "CANARY48", Label: "open" }) == "CANARY48" }
            }
            pure Display(card: Card): String
            {
              return card.Label

              verify "label" { (Card { Pin: "CANARY48", Label: "open" }) == "open" }
            }
            pure Replace(x: @Secret String): @Public String
            {
              return "public"

              verify "replacement" { ("CANARY49") == "public" }
            }
            pure Forward(x: String): String
            {
              return Echo("CANARY51")

              verify "call" { ("open") == "{{(fail ? "CANARY50" : "CANARY51")}}" }
            }
            pure Guard(x: @Secret String): String
              rejects E
              check x != "CANARY60" rejects E.Invalid("CANARY61")
            {
              return x

              verify "gate" {
                ("other") == "other"
                ("CANARY60") rejects E.Invalid("CANARY61")
              }
            }
            pure Pass(x: String): String
            {
              return Copy(x)

              verify "via" {
                (Echo("CANARY54")) == "CANARY54"
                (Replace("CANARY55")) == "public"
              }
            }
            pure Check(x: String): String
              rejects E
              check x != Replace("CANARY52") rejects E.Invalid("CANARY53")
            {
              return x

              verify "gate" {
                ("open") == "open"
                ("public") rejects E.Invalid("CANARY53")
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--update-baseline");
        Assert.True(exit == (fail ? 1 : 0), output);
        var json = ReadGenerated(root, "docs.json");
        AssertConformsToSchema(json);
        var system = JsonNode.Parse(json)!;
        Assert.Equal(fail ? "failed" : "passed", system["build"]!["outcome"]!.GetValue<string>());
        var functions = system["modules"]![0]!["functions"]!.AsArray().ToDictionary(f => f!["name"]!.GetValue<string>(), f => f!);
        JsonNode Result(string name) => functions[name]["verifications"]![0]!["assertions"]![0]!["expected"]!["value"]!;
        Assert.All(GeneratedEntries(root), file => Assert.DoesNotContain("CANARY", ReadGenerated(root, file), StringComparison.Ordinal));
        Assert.Equal("[redacted]", functions["Guard"]["checks"]![0]!["condition"]!.GetValue<string>());
        var check = functions["Check"]["checks"]![0]!;
        Assert.Equal("E.Invalid([redacted])", check["rejects"]!.GetValue<string>());
        Assert.Equal("x != Replace([redacted])", check["condition"]!.GetValue<string>());
        Assert.Equal(new[] { "redacted", "redacted", "redacted" },
            new[] { "Echo", "Read", "Forward" }.Select(name => Result(name)["kind"]!.GetValue<string>()));
        Assert.Equal("redacted", Result("Pass")["kind"]!.GetValue<string>());
        var second = functions["Pass"]["verifications"]![0]!["assertions"]![1]!;
        Assert.Equal("\"public\"", second["expected"]!["value"]!["text"]!.GetValue<string>());
        Assert.Equal("\"open\"", Result("Display")["text"]!.GetValue<string>());
        Assert.Equal("\"public\"", Result("Replace")["text"]!.GetValue<string>());
        var html = ReadGenerated(root, "index.html");
        var echo = Assert.Single(html.Split('\n'), line => line.StartsWith("<li><a id=\"m-Audit.Contact/functions/Echo/verify/", StringComparison.Ordinal) && line.Contains("data-input=", StringComparison.Ordinal));
        Assert.Equal("[redacted]", System.Xml.Linq.XElement.Parse(echo).Element("a")!.Attribute("data-input")!.Value);
    }

    [Fact]
    public void TransitionChecksInputsAndWritesHideProtectedValues()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Transitions.trulic"), """
            module Audit.Transitions
            tag Secret propagates redacts
            error GateError { Wrong }
            union Gate {
              Shut
              Open
              transitions {
                Unlock(pin: @Secret Integer, label: String): Shut => Open
                  check pin != 471247 rejects GateError.Wrong
                Lock(pin: @Secret Integer) {
                  Open => Shut when pin == 471248
                  Open => unchanged
                }
                verify "gate" {
                  Unlock(Shut, 471246, "visitor") == Gate.Open
                  Unlock(Shut, 471247, "guest") rejects GateError.Wrong
                  Lock(Open, 471248) == Gate.Shut
                  Lock(Open, 471249) == Gate.Open
                }
              }
            }
            shape Vault {
              @Secret
              Code: String
              Label: String
              transitions {
                init { Code: "CANARY70", Label: "first" }
                Reset: _ => with { Code: "CANARY71", Label: "second" }
                verify "reset" {
                  Reset(Vault { Code: "CANARY70", Label: "first" }) is { Code: "CANARY71", Label: "second" }
                }
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--update-baseline");
        Assert.True(exit == 0, output);
        var pages = GeneratedEntries(root).ToDictionary(file => file, file => ReadGenerated(root, file));
        Assert.All(new[] { "471246", "471247", "471248", "471249", "CANARY70", "CANARY71" }, secret =>
            Assert.All(pages.Values, page => Assert.DoesNotContain(secret, page, StringComparison.Ordinal)));
        var system = JsonNode.Parse(pages["docs.json"])!;
        var module = system["modules"]![0]!;
        var gate = module["unions"]![0]!["transitionGraph"]!;
        Assert.Equal("[redacted]", gate["transitions"]![0]!["checks"]![0]!["condition"]!.GetValue<string>());
        var drop = Assert.Single(system["evidence"]!["variants"]!.AsArray(), variant => variant!["op"]!.GetValue<string>() == "CheckOperandDrop");
        Assert.Equal("[redacted]", drop!["edit"]!.GetValue<string>());
        var vault = module["shapes"]![0]!["transitionGraph"]!;
        Assert.Equal(new[] { "[redacted]", "\"first\"" }, vault["init"]!.AsArray().Select(field => field!["value"]!.GetValue<string>()));
        var arrow = vault["commands"]![0]!["arrows"]![0]!;
        Assert.Equal(new[] { "[redacted]", "\"second\"" }, arrow["with"]!.AsArray().Select(field => field!["value"]!.GetValue<string>()));
        Assert.Equal("_ => with { Code: [redacted], Label: \"second\" }", arrow["text"]!.GetValue<string>());
        var search = pages["index.html"].Split('\n').Where(line => line.StartsWith("<li><a id=\"m-Audit.Transitions/unions/Gate/verify/", StringComparison.Ordinal) && line.Contains("data-input=", StringComparison.Ordinal));
        Assert.Equal(new[]
        {
            "Unlock(Shut, [redacted], \"visitor\")", "Unlock(Shut, [redacted], \"guest\")",
            "Lock(Open, [redacted])", "Lock(Open, [redacted])",
        },
            search.Select(line => System.Xml.Linq.XElement.Parse(line).Element("a")!.Attribute("data-input")!.Value));
    }

    [Fact]
    public void TransitionResultsHideOnlyFieldsThatDependOnProtectedInputs()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Writes.trulic"), """
            module Audit.Writes
            tag Secret propagates redacts
            tag Public
            private pure Replace(_x: Integer): @Public Integer { return 12 }
            shape Counter {
              Count: Integer
              Label: Integer
              transitions {
                init { Count: 0, Label: 0 }
                Set(n: @Secret Integer): _ => with { Count: n, Label: Replace(n) }
                verify "set" {
                  Set(Counter { Count: 0, Label: 0 }, 918273) is { Count: 918273, Label: 12 }
                }
              }
            }
            union Store {
              Empty
              Full(Count: Integer, Label: Integer)
              transitions {
                Put(n: @Secret Integer): Empty => Full { Count: n, Label: Replace(n) }
                verify "put" {
                  Put(Empty, 918274) == Store.Full { Count: 918274, Label: 12 }
                }
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--update-baseline");
        Assert.True(exit == 0, output);
        var pages = GeneratedEntries(root).ToDictionary(file => file, file => ReadGenerated(root, file));
        Assert.All(new[] { "918273", "918274" }, secret =>
            Assert.All(pages.Values, page => Assert.DoesNotContain(secret, page, StringComparison.Ordinal)));
        var module = JsonNode.Parse(pages["docs.json"])!["modules"]![0]!;
        Assert.Equal(new[]
        {
            "Replace([redacted]) → 12 (via Counter \"set\": Set(Counter { Count: 0, Label: 0 }, [redacted]) is { Count: [redacted], Label: 12 })",
            "Replace([redacted]) → 12 (via Store \"put\": Put(Empty, [redacted]) == Store.Full { Count: [redacted], Label: 12 })",
        }, module["functions"]![0]!["callers"]!["quotes"]!.AsArray().Select(quote => quote!.GetValue<string>()));
    }

    [Fact]
    public void RejectionPayloadsAndPositionalTargetsKeepInputProtection()
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Writes.trulic"), """
            module Audit.Writes
            tag Secret propagates redacts
            error E { Wrong(Code: Integer) }
            pure Reject(n: @Secret Integer): Integer
              rejects E
              check n != 918276 rejects E.Wrong(n)
            {
              return n

              verify "checked" {
                (2) == 2
                (918276) rejects E.Wrong(918276)
              }
            }
            union Store {
              Empty
              Full(Count: Integer)
              transitions {
                Put(n: @Secret Integer): Empty => Full(n)
                  check n != 918275 rejects E.Wrong(n)
                verify "put" {
                  Put(Empty, 918274) == Store.Full(918274)
                  Put(Empty, 918275) rejects E.Wrong(918275)
                }
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--update-baseline");
        Assert.True(exit == 0, output);
        var pages = GeneratedEntries(root).ToDictionary(file => file, file => ReadGenerated(root, file));
        Assert.All(new[] { "918274", "918275", "918276" }, secret =>
            Assert.All(pages.Values, page => Assert.DoesNotContain(secret, page, StringComparison.Ordinal)));
        var module = JsonNode.Parse(pages["docs.json"])!["modules"]![0]!;
        static string Expected(JsonNode owner, int index) =>
            owner["verifications"]![0]!["assertions"]![index]!["expected"]!["value"]!["text"]!.GetValue<string>();
        var graph = module["unions"]![0]!["transitionGraph"]!;
        Assert.Equal("Store.Full([redacted])", Expected(graph, 0));
        Assert.Equal("E.Wrong([redacted])", Expected(graph, 1));
        Assert.Equal("E.Wrong([redacted])", Expected(module["functions"]![0]!, 1));
    }

    /// <summary>A help that writes a row or a definition again hides each value the guide hides there, in the build output
    /// and in every page. The case, the field names and each public value stay, as a public row shows them all.</summary>
    [Theory]
    [InlineData("@Secret ")]
    [InlineData("")]
    public void QuotedRowHelp_HidesWhatTheGuideHides(string tag)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Help.trulic"), $$"""
            module Probe.Help

            tag Secret redacts

            union Audit {
                Stamped(Code: String, Count: Integer)
            }

            error Refusal {
                Held(Code: String, Count: Integer)
            }

            {{tag}}const Key: String = "KEY7770003"
            const Seed: Audit = Audit.Stamped("PRE" + Key, 3)

            pure Save(token: {{tag}}String, n: Integer): Integer
                rejects Refusal
                check n > 0 rejects Refusal.Held { Code: token, Count: n }
            {
                emit Audit.Stamped { Code: token, Count: n }
                return n

                verify "save" {
                    ("KEY7770001", 2) == 2 emits [Audit.Stamped("KEY7770001", 2)]
                    ("KEY7770002", 0) rejects Refusal.Held("KEY7770002", 0)
                }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        // A positional rejection shows no field of its payload once one is protected, and a constant that reads a
        // protected one shows no part of its definition (§9.6).
        string[] helps = tag.Length > 0
            ? ["write `Audit.Stamped { Code: [redacted], Count: [redacted] }`", "write `Audit.Stamped { Code: [redacted], Count: 2 }`",
                "write `Refusal.Held { Code: [redacted], Count: [redacted] }`"]
            : ["write `Audit.Stamped { Code: \"PRE\" + Key, Count: 3 }`", "write `Audit.Stamped { Code: \"KEY7770001\", Count: 2 }`",
                "write `Refusal.Held { Code: \"KEY7770002\", Count: 0 }`"];
        Assert.Equal(helps, output.ReplaceLineEndings("\n").Split('\n')
            .Where(line => line.StartsWith("       write ", StringComparison.Ordinal)).Select(line => line.Trim()));
        using var docs = JsonDocument.Parse(ReadGenerated(root, "docs.json"));
        Assert.Equal([("TRULIC2067", 14, 21, helps[0]), ("TRULIC2067", 24, 39, helps[1]), ("TRULIC2067", 25, 35, helps[2])],
            docs.RootElement.GetProperty("build").GetProperty("diagnostics").EnumerateArray().Select(d => (
                d.GetProperty("code").GetString(), d.GetProperty("line").GetInt32(), d.GetProperty("column").GetInt32(),
                d.GetProperty("help").GetString())));
        Assert.Equal(tag.Length == 0, output.Contains("KEY777000", StringComparison.Ordinal));
        foreach (var file in new[] { "README.md", "docs.json", "index.html" })
            Assert.Equal(tag.Length == 0, ReadGenerated(root, file).Contains("KEY777000", StringComparison.Ordinal));
    }

    /// <summary>The label help of a row hides a protected input and keeps the public one, and <c>compile fix</c> names
    /// the inputs without a change to their values.</summary>
    [Theory]
    [InlineData("@Secret ")]
    [InlineData("")]
    public void LabelHelp_HidesAProtectedInput_AndTheFixKeepsItsValue(string tag)
    {
        var root = NewRoot();
        string Source(string row) => $$"""
            module Probe.Inputs

            tag Secret redacts

            pure Echo(token: {{tag}}String, code: String): String {
                return token + code

                verify "echo" { {{row}} == "KEY7770001o" }
            }

            """;
        File.WriteAllText(Path.Combine(root, "Echo.trulic"), Source("(\"KEY7770001\", \"o\")"));

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(exit == 0, output);
        Assert.Equal([tag.Length > 0 ? "write (token: [redacted], code: \"o\")" : "write (token: \"KEY7770001\", code: \"o\")"],
            output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("       write ", StringComparison.Ordinal))
                .Select(line => line.Trim()));
        Assert.Contains("WRN TRULIC6006 Echo.trulic(8,22)", output, StringComparison.Ordinal);
        Assert.Equal(tag.Length == 0, output.Contains("KEY7770001", StringComparison.Ordinal));

        var (fixExit, fixOutput) = CliCommandHarness.RunIn<CompileFixCommand>(root, "fix");
        Assert.True(fixExit == 0, fixOutput);
        Assert.Equal(Source("(token: \"KEY7770001\", code: \"o\")"), File.ReadAllText(Path.Combine(root, "Echo.trulic")));
        var (after, afterOutput) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(after == 0, afterOutput);
        Assert.DoesNotContain("TRULIC6006", afterOutput, StringComparison.Ordinal);
    }

    /// <summary>A retired <c>is v</c> row quotes its expected value in the build output and the guide only where the
    /// guide shows the value, and <c>compile fix</c> writes <c>==</c> before the same value.</summary>
    [Theory]
    [InlineData("@Secret ")]
    [InlineData("")]
    public void RetiredRowSpelling_HidesAProtectedResult_AndTheFixKeepsIt(string tag)
    {
        var root = NewRoot();
        string Source(string expectation) => $$"""
            module Probe.Retired

            tag Secret redacts

            pure Echo(token: {{tag}}String): String {
                return token

                verify "echo" { ("KEY7770001") {{expectation}} "KEY7770001" }
            }

            """;
        File.WriteAllText(Path.Combine(root, "Echo.trulic"), Source("is"));

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        var value = tag.Length > 0 ? "[redacted]" : "\"KEY7770001\"";
        var message = $"`is {value}` is a retired spelling; write `== {value}`";
        Assert.Contains($"ERR TRULIC2220 Echo.trulic(8,36): {message}", output, StringComparison.Ordinal);
        using (var docs = JsonDocument.Parse(ReadGenerated(root, "docs.json")))
            Assert.Equal([("TRULIC2220", message)], docs.RootElement.GetProperty("build").GetProperty("diagnostics").EnumerateArray()
                .Select(d => (d.GetProperty("code").GetString(), d.GetProperty("message").GetString())));
        Assert.Equal(tag.Length == 0, output.Contains("KEY7770001", StringComparison.Ordinal));
        foreach (var file in new[] { "README.md", "docs.json", "index.html" })
            Assert.Equal(tag.Length == 0, ReadGenerated(root, file).Contains("KEY7770001", StringComparison.Ordinal));

        var (fixExit, fixOutput) = CliCommandHarness.RunIn<CompileFixCommand>(root, "fix");
        Assert.True(fixExit == 0, fixOutput);
        Assert.Equal(Source("=="), File.ReadAllText(Path.Combine(root, "Echo.trulic")));
    }

    /// <summary>The hint that writes an <c>if</c>-reject again as a <c>check</c> hides what the guide hides of the rule, and
    /// <c>compile fix</c> keeps the source.</summary>
    [Theory]
    [InlineData("@Secret ")]
    [InlineData("")]
    public void GuardHint_HidesWhatTheGuideHides_AndTheFixKeepsTheSource(string tag)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Guards.trulic"), $$"""
            module Probe.Guards

            tag Secret redacts

            error Refusal { Wrong, Held({{tag}}Code: Integer, Count: Integer) }

            pure Guard(pin: {{tag}}Integer, n: Integer): Integer rejects Refusal {
                if (pin == 7770001) { reject Refusal.Wrong }
                let limit = 7770002
                if (pin == limit) { reject Refusal.Wrong }
                if (pin > 7770003 && n > 1) { reject Refusal.Wrong }
                if (n > 2) { reject Refusal.Held { Code: 7770005, Count: 3 } }
                return n

                verify "guard" {
                    (1, 1) == 1
                    (7770001, 1) rejects Refusal.Wrong
                    (7770002, 1) rejects Refusal.Wrong
                    (7770004, 2) rejects Refusal.Wrong
                    (1, 3) rejects Refusal.Held { Code: 7770005, Count: 3 }
                }
            }

            """);

        var (_, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--no-explore");
        string[] checks = tag.Length > 0
            ? ["[redacted] rejects Refusal.Wrong", "[redacted] rejects Refusal.Wrong", "[redacted] rejects Refusal.Wrong",
                "n <= 2 rejects Refusal.Held { Code: [redacted], Count: 3 }"]
            : ["pin != 7770001 rejects Refusal.Wrong", "pin != 7770002 rejects Refusal.Wrong",
                "!(pin > 7770003 && n > 1) rejects Refusal.Wrong", "n <= 2 rejects Refusal.Held { Code: 7770005, Count: 3 }"];
        Assert.Equal(checks, Regex.Matches(output, "as a precondition: `check (.*?)`").Select(match => match.Groups[1].Value));
        Assert.Equal(tag.Length == 0, output.Contains("777000", StringComparison.Ordinal));

        var (fixExit, fixOutput) = CliCommandHarness.RunIn<CompileFixCommand>(root, "fix");
        Assert.True(fixExit == 0, fixOutput);
        Assert.Contains("check pin != 7770001 rejects Refusal.Wrong", File.ReadAllText(Path.Combine(root, "Guards.trulic")), StringComparison.Ordinal);
    }

    /// <summary>An error that quotes a calculation shows it in the guide of the failed build only where the guide shows the
    /// rule. An error in the same place that quotes no number keeps its text.</summary>
    [Theory]
    [InlineData("@Secret ")]
    [InlineData("")]
    public void FailedBuild_HidesAQuotedCalculationThatTheGuideHides(string tag)
    {
        var root = NewRoot();
        File.WriteAllText(Path.Combine(root, "Share.trulic"), $$"""
            module Probe.Share

            tag Secret redacts

            pure Share(pin: {{tag}}Integer, n: Integer): Rational {
                return n > 1 ? 100 / (pin - 7770001) : Missing(pin)
            }

            pure Route(pin: {{tag}}Integer, level: Integer): Integer {
                return match (pin == 7770001, level) {
                    (true, 2) => 4
                    (_, _) => 0
                }
            }
            """);

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        using var docs = JsonDocument.Parse(ReadGenerated(root, "docs.json"));
        var messages = docs.RootElement.GetProperty("build").GetProperty("diagnostics").EnumerateArray().ToLookup(
            d => d.GetProperty("code").GetString()!, d => d.GetProperty("message").GetString()!);
        Assert.Equal(tag.Length > 0 ? "[redacted]"
            : "divisor `pin - 7770001` is not guaranteed to be non-zero, so this division can throw at runtime", Assert.Single(messages["TRULIC2053"]));
        Assert.Equal(tag.Length > 0 ? "[redacted]"
            : "the input `pin == 7770001` of a `match` over several inputs is not a name or a field path", Assert.Single(messages["TRULIC2226"]));
        Assert.Contains(messages.SelectMany(message => message), message => message.Contains("Missing", StringComparison.Ordinal));
        foreach (var file in new[] { "README.md", "docs.json", "index.html" })
            Assert.Equal(tag.Length == 0, ReadGenerated(root, file).Contains("7770001", StringComparison.Ordinal));
    }
}
