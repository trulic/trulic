using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Testing;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A function's rule joined to the rows that ran it (#1384): each verify row
/// names the outcomes it took, by owner and source site, and each table row
/// or case of a rule names the rows that took its outcome. Both directions
/// come from the same run and must agree.
/// </summary>
public sealed class DocRuleEvidenceTests : IDisposable
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void LoweredRecordPaths_KeepTheDeclaredOwnerAndBothRowJoinDirections(bool dotted, bool table, bool hidden)
    {
        var pattern = dotted ? "Box { In.Pin: 9137, In.N: 2718 }" : "Box { In: { Pin: 9137, N: 2718 } }";
        var decision = table ? $"table (b) {{\n    ({pattern}) => true\n    (_) => false\n}}"
            : $"match b {{\n    {pattern} => true\n    _ => false\n}}";
        var source = "module Probe.PathJoin\ntag Secret propagates blocks [Logging]\nshape Leaf {\n"
            + (hidden ? " @Secret" : "") + " Pin: Integer\n N: Integer\n}\nshape Box { In: Leaf }\n"
            + "pure Rule(b: Box): Boolean\n verify \"branches\" {\n"
            + " (Box { In: Leaf { Pin: 9137, N: 2718 } }) == true\n"
            + " (Box { In: Leaf { Pin: 0, N: 0 } }) == false\n}\n{ return " + decision + "; }\n";
        var path = Path.Combine(_directory, "Paths.trulic");
        File.WriteAllText(path, source);
        var run = VerifyRunner.RunFiles([path], cacheRoot: _directory);
        Assert.Empty(run.Diagnostics);
        var executed = run.Results.Where(row => row.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(2, executed.Count);
        Assert.All(executed, row => Assert.Equal(VerificationState.Verified, row.State));
        var docs = DocSystemBuilder.Build(run.Modules, run.Analysis!, null,
            new DocRunFacts { Evidence = DocEvidenceEntries.From(run, null) }).System;
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(docs));
        var site = Locate(source, table ? "table (b)" : "match b");
        Outcome At(int ordinal) => Outcome.At("Probe.PathJoin.Rule", site, table ? "Table" : "Match", ordinal);
        Assert.Equal(new[] { At(0), At(1) }, RuleOutcomes(json));
        var rows = Rows(json);
        Assert.Equal(new Dictionary<(string, string), Outcome[]>
        {
            [("Probe.PathJoin.Rule", "Rule_branches_Case1")] = [At(0)],
            [("Probe.PathJoin.Rule", "Rule_branches_Case2")] = [At(1)],
        }, rows.ToDictionary(row => row.Key, row => row.Value!.ToArray()));
        var evidence = Evidence(json);
        Assert.Equal(new[] { At(0), At(1) }, evidence.Keys.OrderBy(key => key.Ordinal));
        for (var ordinal = 0; ordinal < 2; ordinal++)
        {
            var references = evidence[At(ordinal)].GetProperty("references").EnumerateArray().ToArray();
            var reference = Assert.Single(references);
            Assert.Equal("row", reference.GetProperty("kind").GetString());
            Assert.Equal("Probe.PathJoin.Rule", reference.GetProperty("target").GetString());
            Assert.Equal($"Rule_branches_Case{ordinal + 1}", reference.GetProperty("entry").GetString());
        }
        Assert.Equal(new[] { "Probe.PathJoin.Rule" }, docs.Modules[0].OutcomeOwners.Select(owner => owner.Target));
        var markdown = DocumentationMarkdownEmitter.Emit(docs, docs.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(docs, [new HtmlDocPage("m-Probe.PathJoin", "Probe.PathJoin", markdown, "Probe.PathJoin")], "");
        foreach (var output in new[] { DocumentationJsonEmitter.Emit(docs), markdown, html })
        {
            Assert.Equal(!hidden, output.Contains("9137", StringComparison.Ordinal));
            Assert.DoesNotContain("global::", output, StringComparison.Ordinal);
        }
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "trulic-rule-evidence-" + Guid.NewGuid().ToString("N"));

    public DocRuleEvidenceTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private const string Joins = """
        module Probe.Joins

        error Fault {
          Negative
        }

        type Fee: Decimal
          check value >= 0.0 rejects Fault.Negative
          verify "fees are not negative" {
            (-1.0) rejects Fault.Negative
            (1.0) == 1.0
          }

        union Shade {
          Red
          Blue
        }

        pure Fee(zip: String, subtotal: Decimal): Decimal
          verify "fees" {
            ("90210", 20.0) == 15.0
            ("10001", 120.0) == 0.0
            ("10001", 100.0) == 0.0
            ("10001", 30.0) == 8.0
          }
        {
          return table (zip, subtotal) {
            ("90210", _) => 15.0
            ("10001", >= 100.0) => 0.0
            ("10001", _) => 8.0
            (_, _) => 10.0
          };
        }

        pure Size(n: Integer): String
          verify "sizes" {
            (50) == "big"
            (5) == "small"
            (0) == "zero"
            (-1) == "negative"
          }
        {
          return match n {
            < 0 => "negative"
            x when x > 10 => "big"
            _ => match n {
              0 => "zero"
              _ => "small"
            }
          };
        }

        pure Tone(s: Shade): Integer
          verify "tones" {
            (Shade.Red) == 1
            (Shade.Blue) == 2
          }
        {
          return match s {
            Red => 1
            Red => 3
            Blue => 2
          };
        }

        pure Sign(n: Integer): Integer
          verify "positive" {
            (5) == 1
          }
          verify "never below minus one" forall (n) {
            (n) >= -1
          }
        {
          return match n {
            > 0 => 1
            _ => -1
          };
        }
        """;

    private const string Callers = """
        module Probe.Callers

        import Probe.Joins { Fee }

        union Gate {
          Open
          Shut

          transitions {
            init Open
            Close(zip: String) {
              Open => Shut when Fee(zip, 30.0) > 9.0
              Open => Open
            }
            verify "closing" {
              Close(Open, "30301") == Shut
              Close(Open, "10001") == Open
            }
          }
        }

        pure Quote(zip: String): Decimal
          verify "quote" {
            ("30301") == 10.0
          }
        {
          return Fee(zip, 30.0);
        }

        pure Size(n: Integer): Integer
          verify "size" {
            (1) == 1
            (2) == 0
          }
        {
          return match n {
            1 => 1
            _ => 0
          };
        }
        """;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static (int Line, int Column) Locate(string source, string text)
    {
        var normalized = source.Replace("\r\n", "\n");
        var at = normalized.IndexOf(text, StringComparison.Ordinal);
        Assert.True(at >= 0, text);
        var before = normalized[..at];
        return (before.Count(c => c == '\n') + 1, at - (before.LastIndexOf('\n') + 1) + 1);
    }

    /// <summary>An outcome identity as the test reads it: owner, line, column, kind and ordinal.</summary>
    private sealed record Outcome(string Owner, int Line, int Column, string Kind, int Ordinal)
    {
        public static Outcome At(string owner, (int Line, int Column) site, string kind, int ordinal) =>
            new(owner, site.Line, site.Column, kind, ordinal);

        public static Outcome Of(JsonElement id) => new(id.GetProperty("owner").GetString()!, id.GetProperty("line").GetInt32(),
            id.GetProperty("column").GetInt32(), id.GetProperty("kind").GetString()!, id.GetProperty("ordinal").GetInt32());
    }

    private (VerifyRun Run, DocSystem Docs, DocSystem Unmeasured) Build()
    {
        var joins = Path.Combine(_directory, "Joins.trulic");
        var callers = Path.Combine(_directory, "Callers.trulic");
        File.WriteAllText(joins, Joins);
        File.WriteAllText(callers, Callers);
        var run = VerifyRunner.RunFiles([joins, callers], cacheRoot: _directory);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.All(run.Results.Where(result => result.Claim == ModuleVcClaim.None), result => Assert.Equal(VerificationState.Verified, result.State));
        var docs = DocSystemBuilder.Build(run.Modules, run.Analysis!, null, new DocRunFacts
        {
            Claims = DocClaimStatusMap.Build(run.Modules, run.Results, run.SkippedClaims),
            Evidence = DocEvidenceEntries.From(run, null),
        }).System;
        var unmeasured = DocSystemBuilder.Build(run.Modules, run.Analysis!).System;
        return (run, docs, unmeasured);
    }

    /// <summary>Each verify row of the model, by its recorded host and entry,
    /// with the outcomes it names.</summary>
    private static Dictionary<(string Host, string Entry), IReadOnlyList<Outcome>?> Rows(JsonDocument json)
    {
        var rows = new Dictionary<(string, string), IReadOnlyList<Outcome>?>();
        void Add(string host, string owner, JsonElement verifications, Func<string, string, int, int, string> name)
        {
            foreach (var block in verifications.EnumerateArray())
            {
                var assertions = block.GetProperty("assertions").EnumerateArray().ToArray();
                for (var i = 0; i < assertions.Length; i++)
                    rows.Add((host, name(owner, block.GetProperty("name").GetString()!, i, assertions.Length)),
                        assertions[i].TryGetProperty("taken", out var taken) ? [.. taken.EnumerateArray().Select(Outcome.Of)] : null);
            }
        }
        foreach (var module in json.RootElement.GetProperty("modules").EnumerateArray())
        {
            var name = module.GetProperty("name").GetString()!;
            foreach (var alias in module.GetProperty("types").EnumerateArray())
                Add(CheckOwners.CheckTarget(name, alias.GetProperty("name").GetString()!), alias.GetProperty("name").GetString()!,
                    alias.GetProperty("verifications"), VerifyEntryNaming.AliasEntryName);
            foreach (var function in module.GetProperty("functions").EnumerateArray())
                Add(name + "." + function.GetProperty("name").GetString(), function.GetProperty("name").GetString()!,
                    function.GetProperty("verifications"), VerifyEntryNaming.EntryName);
            foreach (var union in module.GetProperty("unions").EnumerateArray())
                if (union.TryGetProperty("transitionGraph", out var graph) && graph.ValueKind == JsonValueKind.Object)
                    Add(name + "." + union.GetProperty("name").GetString(), union.GetProperty("name").GetString()!,
                        graph.GetProperty("verifications"), VerifyEntryNaming.EntryName);
        }
        return rows;
    }

    /// <summary>The outcome of each table row and each case of every rule in the model.</summary>
    private static List<Outcome> RuleOutcomes(JsonDocument json) =>
    [
        .. json.RootElement.GetProperty("modules").EnumerateArray().SelectMany(m => m.GetProperty("functions").EnumerateArray())
            .Where(f => f.TryGetProperty("rule", out _)).Select(f => f.GetProperty("rule"))
            .SelectMany(rule => rule.GetProperty("kind").GetString() switch
            {
                "table" => rule.GetProperty("rows").EnumerateArray(),
                "cases" => rule.GetProperty("arms").EnumerateArray(),
                _ => Enumerable.Empty<JsonElement>(),
            })
            .Select(item => Outcome.Of(item.GetProperty("outcome"))),
    ];

    /// <summary>The recorded evidence of each outcome, by identity.</summary>
    private static Dictionary<Outcome, JsonElement> Evidence(JsonDocument json) =>
        json.RootElement.GetProperty("modules").EnumerateArray()
            .SelectMany(m => m.GetProperty("outcomeOwners").EnumerateArray())
            .Where(owner => owner.TryGetProperty("evidence", out _))
            .SelectMany(owner => owner.GetProperty("evidence").GetProperty("outcomes").EnumerateArray())
            .ToDictionary(outcome => Outcome.Of(outcome.GetProperty("id")));

    [Fact]
    public void EachRowNamesTheOutcomesItTook_AndEachRuleRowNamesTheRowsThatTookIt()
    {
        var (_, docs, _) = Build();
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(docs));

        var fee = Locate(Joins, "table (zip");
        var size = Locate(Joins, "match n {\n    < 0");
        var inner = Locate(Joins, "match n {\n      0");
        var guard = Locate(Joins, "x > 10");
        var tone = Locate(Joins, "match s");
        var sign = Locate(Joins, "match n {\n    > 0");
        var local = Locate(Callers, "match n");
        Outcome Fee(int row) => Outcome.At("Probe.Joins.Fee", fee, "Table", row);
        Outcome Size(int arm) => Outcome.At("Probe.Joins.Size", size, "Match", arm);
        Outcome Inner(int arm) => Outcome.At("Probe.Joins.Size", inner, "Match", arm);
        Outcome Tone(int arm) => Outcome.At("Probe.Joins.Tone", tone, "Match", arm);
        Outcome Sign(int row) => Outcome.At("Probe.Joins.Sign", sign, "Match", row);
        Outcome Local(int arm) => Outcome.At("Probe.Callers.Size", local, "Match", arm);

        // The rule rows and cases, written out: the source ordinals, the
        // unemitted second `Red` case included.
        var ruleOutcomes = RuleOutcomes(json);
        Assert.Equal(new[] { Fee(0), Fee(1), Fee(2), Fee(3), Size(0), Size(1), Size(2), Tone(0), Tone(1), Tone(2), Sign(0), Sign(1), Local(0), Local(1) },
            ruleOutcomes);

        // The decisions each row took, read from the source: the nested
        // match's cases stay apart from the outer ones, and a callee's
        // outcomes keep the callee as their owner.
        var rows = Rows(json);
        var expected = new Dictionary<(string, string), Outcome[]>
        {
            [("Probe.Joins.Fee", "Fee_fees_Case1")] = [Fee(0)],
            [("Probe.Joins.Fee", "Fee_fees_Case2")] = [Fee(1)],
            [("Probe.Joins.Fee", "Fee_fees_Case3")] = [Fee(1)],
            [("Probe.Joins.Fee", "Fee_fees_Case4")] = [Fee(2)],
            [("Probe.Joins.Size", "Size_sizes_Case1")] = [Size(1)],
            [("Probe.Joins.Size", "Size_sizes_Case2")] = [Size(2), Inner(1)],
            [("Probe.Joins.Size", "Size_sizes_Case3")] = [Size(2), Inner(0)],
            [("Probe.Joins.Size", "Size_sizes_Case4")] = [Size(0)],
            [("Probe.Joins.Tone", "Tone_tones_Case1")] = [Tone(0)],
            [("Probe.Joins.Tone", "Tone_tones_Case2")] = [Tone(2)],
            [("Probe.Joins.Sign", "Sign_positive")] = [Sign(0)],
            [("Probe.Callers.Quote", "Quote_quote")] = [Fee(3)],
            [("Probe.Callers.Gate", "Gate_closing_Case1")] = [Fee(3)],
            [("Probe.Callers.Gate", "Gate_closing_Case2")] = [Fee(2)],
            [("Probe.Callers.Size", "Size_size_Case1")] = [Local(0)],
            [("Probe.Callers.Size", "Size_size_Case2")] = [Local(1)],
        };
        var decisions = rows.Where(row => row.Key.Host != "check:Probe.Joins.Fee").ToDictionary(row => row.Key,
            row => row.Value?.Where(o => o.Kind is "Table" or "Match").ToArray());
        Assert.Equal(expected.Keys.Order(), decisions.Keys.Order());
        foreach (var (key, outcomes) in expected)
            Assert.Equal(outcomes, decisions[key]);

        // A row that reached a guard and went on to another case names the
        // guard and not the guarded case.
        Assert.Contains(rows[("Probe.Joins.Size", "Size_sizes_Case2")]!, o => o.Kind == "Guard" && o.Line == guard.Line);
        Assert.DoesNotContain(Size(1), rows[("Probe.Joins.Size", "Size_sizes_Case2")]!);
        // The rows of the type `Fee` name the check owner, never the function.
        Assert.All(rows.Where(row => row.Key.Host == "check:Probe.Joins.Fee").SelectMany(row => row.Value!),
            o => Assert.Equal("check:Probe.Joins.Fee", o.Owner));
        Assert.Equal(new[] { "type_Fee_fees_are_not_negative_Case1", "type_Fee_fees_are_not_negative_Case2" },
            rows.Keys.Where(key => key.Host == "check:Probe.Joins.Fee").Select(key => key.Entry).Order());

        // Both directions agree: the rows an outcome's evidence names are
        // the rows that name the outcome.
        var evidence = Evidence(json);
        var joined = 0;
        foreach (var outcome in ruleOutcomes)
        {
            var named = rows.Where(row => row.Value?.Contains(outcome) == true).Select(row => row.Key).Order().ToArray();
            var referenced = evidence.TryGetValue(outcome, out var measured)
                ? measured.GetProperty("references").EnumerateArray().Where(r => r.GetProperty("kind").GetString() == "row")
                    .Select(r => (r.GetProperty("target").GetString()!, r.GetProperty("entry").GetString()!)).Order().ToArray()
                : [];
            Assert.Equal(named, referenced);
            joined += named.Length;
        }
        Assert.Equal(16, joined);
        Assert.False(evidence.ContainsKey(Tone(1)));
    }

    [Fact]
    public void ARulePage_NamesTheExamplesOfEachRowAndSaysWhereNoRowTookIt()
    {
        var (_, docs, unmeasured) = Build();
        var joins = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single(m => m.Name == "Probe.Joins"));
        var callers = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single(m => m.Name == "Probe.Callers"));

        Assert.Contains("""
            **Rule:** decision table

            | `zip` | `subtotal` | result | shown by |
            |---|---|---|---|
            | `"90210"` | `_` | `15.0` | ["fees", row 1](Probe.Joins.md#/functions/Fee/verify/1/row/1) |
            | `"10001"` | `>= 100.0` | `0.0` | ["fees", row 2](Probe.Joins.md#/functions/Fee/verify/1/row/2), ["fees", row 3](Probe.Joins.md#/functions/Fee/verify/1/row/3) |
            | `"10001"` | `_` | `8.0` | ["closing", row 2](Probe.Callers.md#/unions/Gate/verify/1/row/2), ["fees", row 4](Probe.Joins.md#/functions/Fee/verify/1/row/4) |
            | `_` | `_` | `10.0` | ["closing", row 1](Probe.Callers.md#/unions/Gate/verify/1/row/1), ["quote", row 1](Probe.Callers.md#/functions/Quote/verify/1/row/1) |

            """.Replace("\r\n", "\n"), joins, StringComparison.Ordinal);
        Assert.Contains("""
            **Rule:** cases of `n`

            | case | when | result | shown by |
            |---|---|---|---|
            | `< 0` | — | `"negative"` | ["sizes", row 4](Probe.Joins.md#/functions/Size/verify/1/row/4) |
            | `x` | `x > 10` | `"big"` | ["sizes", row 1](Probe.Joins.md#/functions/Size/verify/1/row/1) |
            | `_` | — | `match n { 0 => "zero" _ => "small" }` | ["sizes", row 2](Probe.Joins.md#/functions/Size/verify/1/row/2), ["sizes", row 3](Probe.Joins.md#/functions/Size/verify/1/row/3) |

            """.Replace("\r\n", "\n"), joins, StringComparison.Ordinal);
        Assert.Contains("""
            | `Red` | `1` | ["tones", row 1](Probe.Joins.md#/functions/Tone/verify/1/row/1) |
            | `Red` | `3` | no outcome recorded |
            | `Blue` | `2` | ["tones", row 2](Probe.Joins.md#/functions/Tone/verify/1/row/2) |
            """.Replace("\r\n", "\n"), joins, StringComparison.Ordinal);
        Assert.Contains("""
            | `> 0` | `1` | ["positive", row 1](Probe.Joins.md#/functions/Sign/verify/1/row/1); ["never below minus one", proof](Probe.Joins.md#/functions/Sign/forall/1) |
            | `_` | `-1` | no row; ["never below minus one", proof](Probe.Joins.md#/functions/Sign/forall/1) |
            """.Replace("\r\n", "\n"), joins, StringComparison.Ordinal);

        // Each row a rule names carries its anchor on its own page.
        foreach (var anchor in new[] { "/functions/Quote/verify/1/row/1", "/unions/Gate/verify/1/row/1", "/unions/Gate/verify/1/row/2" })
            Assert.Contains($"<a id=\"{anchor}\"></a>", callers, StringComparison.Ordinal);
        foreach (var row in Enumerable.Range(1, 4))
            Assert.Contains($"<a id=\"/functions/Size/verify/1/row/{row}\"></a>", joins, StringComparison.Ordinal);

        // A build that ran no claims joins nothing and says so.
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(unmeasured));
        Assert.All(Rows(json).Values, taken => Assert.Null(taken));
        var page = DocumentationMarkdownEmitter.Emit(unmeasured, unmeasured.Modules.Single(m => m.Name == "Probe.Joins"));
        Assert.Equal(1, Count(page, "_No run joined these rows to examples._"));
        Assert.Equal(3, Count(page, "_No run joined these cases to examples._"));
        Assert.DoesNotContain("shown by", page, StringComparison.Ordinal);
    }

    private const string Sides = """
        module Probe.Sides

        pure Pick(n: Integer): Integer
          verify "own" {
            (0) == 10
            (1) == 20
            (2) == 30
          }
        {
          return table (n) {
            (0) => 10
            (1) => 20
            (_) => 30
          };
        }

        pure Inner(n: Integer): Integer
          verify "inner" {
            (0) == 20
          }
        {
          return Pick(n + 1);
        }

        pure Outer(n: Integer): Integer
          verify "sides" {
            (Pick(2) - 30) == Pick(2)
          }
        {
          return Pick(n) + Inner(n);
        }

        union Gate {
          Open
          Shut

          transitions {
            init Open
            Close(n: Integer) {
              Open => Shut when Pick(n) > 15
              Open => Open
            }
            verify "closing" {
              Close(Open, Pick(2) - 29) == Shut
            }
          }
        }
        """;

    /// <summary>
    /// A row names only the outcomes its subject took (C4), as coverage
    /// credits them: <c>Pick(2)</c> on the input side and on the expected
    /// side takes the last row and credits nothing, while the subject takes
    /// the first two rows, one of them through the nested <c>Inner</c>. The
    /// callee keeps its own owner, the transition row keeps its host, and the
    /// rows each outcome's evidence names are the rows that name it.
    /// </summary>
    [Fact]
    public void ARowNamesTheOutcomesOfItsSubjectAlone()
    {
        var path = Path.Combine(_directory, "Sides.trulic");
        File.WriteAllText(path, Sides);
        var run = VerifyRunner.RunFiles([path], cacheRoot: _directory);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.All(run.Results.Where(result => result.Claim == ModuleVcClaim.None), result => Assert.Equal(VerificationState.Verified, result.State));
        var docs = DocSystemBuilder.Build(run.Modules, run.Analysis!, null, new DocRunFacts { Evidence = DocEvidenceEntries.From(run, null) }).System;
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(docs));

        var site = Locate(Sides, "table (n)");
        Outcome Pick(int row) => Outcome.At("Probe.Sides.Pick", site, "Table", row);
        var rows = Rows(json);
        Assert.Equal(new Dictionary<(string, string), Outcome[]>
        {
            [("Probe.Sides.Pick", "Pick_own_Case1")] = [Pick(0)],
            [("Probe.Sides.Pick", "Pick_own_Case2")] = [Pick(1)],
            [("Probe.Sides.Pick", "Pick_own_Case3")] = [Pick(2)],
            [("Probe.Sides.Inner", "Inner_inner")] = [Pick(1)],
            [("Probe.Sides.Outer", "Outer_sides")] = [Pick(0), Pick(1)],
        }, rows.Where(row => row.Key.Host != "Probe.Sides.Gate").ToDictionary(row => row.Key, row => row.Value!.ToArray()));
        var closing = rows[("Probe.Sides.Gate", "Gate_closing")]!;
        Assert.Equal(new[] { Pick(1) }, closing.Where(o => o.Owner == "Probe.Sides.Pick"));
        Assert.All(closing, o => Assert.Contains(o.Owner, new[] { "Probe.Sides.Pick", "Probe.Sides.Gate.Close" }));
        Assert.Contains(closing, o => o.Owner == "Probe.Sides.Gate.Close");

        var evidence = Evidence(json);
        (string, string)[] Referenced(Outcome outcome) => [.. evidence[outcome].GetProperty("references").EnumerateArray()
            .Where(r => r.GetProperty("kind").GetString() == "row")
            .Select(r => (r.GetProperty("target").GetString()!, r.GetProperty("entry").GetString()!)).Order()];
        Assert.Equal(new[] { ("Probe.Sides.Outer", "Outer_sides"), ("Probe.Sides.Pick", "Pick_own_Case1") }, Referenced(Pick(0)));
        Assert.Equal(new[] { ("Probe.Sides.Gate", "Gate_closing"), ("Probe.Sides.Inner", "Inner_inner"), ("Probe.Sides.Outer", "Outer_sides"), ("Probe.Sides.Pick", "Pick_own_Case2") },
            Referenced(Pick(1)));
        Assert.Equal(new[] { ("Probe.Sides.Pick", "Pick_own_Case3") }, Referenced(Pick(2)));
        foreach (var outcome in evidence.Keys)
            Assert.Equal(rows.Where(row => row.Value?.Contains(outcome) == true).Select(row => row.Key).Order().ToArray(),
                evidence[outcome].GetProperty("references").EnumerateArray().Where(r => r.GetProperty("kind").GetString() == "row")
                    .Select(r => (r.GetProperty("target").GetString()!, r.GetProperty("entry").GetString()!)).Order().ToArray());
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
