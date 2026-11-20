using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The rule of a function (#1384): a formula, a decision table, a list of
/// cases, or the collapsed source of any other body, in the model and on the
/// page above the function's examples. Each table row and each case carries
/// the identity of its outcome.
/// </summary>
public class DocFunctionRuleTests
{
    private const string Rules = """
        module Probe.Rules

        pure Due(total: Decimal, discount: Decimal): Decimal
          verify "discount" {
            (20.0, 0.1) == 18.0
          }
        {
          return total * (1.0 - discount);
        }

        pure Fee(zip: String, subtotal: Decimal): Decimal
          verify "fees" {
            ("90210", 20.0) == 15.0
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
          }
        {
          return match n {
            < 0 => "negative"
            x when x > 10 && x < 100 => "big"
            _ => {
              "small";
            }
          };
        }

        pure Label(n: Integer): String
          verify "labels" {
            (1) == "one"
          }
        {
          let doubled = n * 2;
          if (doubled > 10) {
            return "many";
          }
          return "one";
        }

        pure Next(n: Integer): Integer
          verify "next" {
            (1) == 2
          }
        {
          n + 1;
        }

        pure Pick(n: Integer): Integer
          verify "pick" {
            (0) == 1
          }
        {
          return n + match n {
            0 => 1
            _ => 0
          };
        }
        """;

    private const string Extern = """
        extern module Probe.Host impl "Host.impl.cs"

        public extern Now(): Instant
        """;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Q(string text) => JsonSerializer.Serialize(text, Relaxed);

    private static string Shown(string text) => $"{{\"kind\":\"shown\",\"text\":{Q(text)}}}";

    private const string Redacted = "{\"kind\":\"redacted\"}";

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element, Relaxed);

    /// <summary>The one-based line and column where <paramref name="text"/>
    /// starts in <paramref name="source"/>, read from the source text.</summary>
    private static (int Line, int Column) Locate(string source, string text)
    {
        var at = source.Replace("\r\n", "\n").IndexOf(text, StringComparison.Ordinal);
        Assert.True(at >= 0, text);
        var before = source.Replace("\r\n", "\n")[..at];
        return (before.Count(c => c == '\n') + 1, at - (before.LastIndexOf('\n') + 1) + 1);
    }

    private static string Id(string owner, (int Line, int Column) at, string kind, int ordinal) =>
        $"{{\"owner\":{Q(owner)},\"line\":{at.Line},\"column\":{at.Column},\"kind\":{Q(kind)},\"ordinal\":{ordinal}}}";

    private static JsonElement.ArrayEnumerator Functions(JsonDocument json, string module) =>
        json.RootElement.GetProperty("modules").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == module).GetProperty("functions").EnumerateArray();

    private static string? RuleOf(JsonDocument json, string module, string function) =>
        Functions(json, module).Single(f => f.GetProperty("name").GetString() == function)
            .TryGetProperty("rule", out var rule) ? Compact(rule) : null;

    [Fact]
    public void EachBodyShape_ProjectsItsRuleExactly()
    {
        var rules = TrulicParser.Parse(Rules);
        var host = TrulicParser.Parse(Extern);
        using var json = JsonDocument.Parse(DocRender.Json([rules, host]));

        var fee = Locate(Rules, "table (zip");
        var size = Locate(Rules, "match n {\n    < 0");
        Assert.Equal(
            $"{{\"kind\":\"formula\",\"text\":{Shown("total * (1.0 - discount)")}}}",
            RuleOf(json, "Probe.Rules", "Due"));
        Assert.Equal(
            "{\"kind\":\"table\",\"columns\":[" + Shown("zip") + "," + Shown("subtotal") + "],\"rows\":["
            + $"{{\"cells\":[{Shown("\"90210\"")},{Shown("_")}],\"result\":{Shown("15.0")},\"outcome\":{Id("Probe.Rules.Fee", fee, "Table", 0)}}},"
            + $"{{\"cells\":[{Shown("\"10001\"")},{Shown(">= 100.0")}],\"result\":{Shown("0.0")},\"outcome\":{Id("Probe.Rules.Fee", fee, "Table", 1)}}},"
            + $"{{\"cells\":[{Shown("\"10001\"")},{Shown("_")}],\"result\":{Shown("8.0")},\"outcome\":{Id("Probe.Rules.Fee", fee, "Table", 2)}}},"
            + $"{{\"cells\":[{Shown("_")},{Shown("_")}],\"result\":{Shown("10.0")},\"outcome\":{Id("Probe.Rules.Fee", fee, "Table", 3)}}}]}}",
            RuleOf(json, "Probe.Rules", "Fee"));
        // A guard stays apart from its pattern and its result; a block arm is
        // its whole block.
        Assert.Equal(
            $"{{\"kind\":\"cases\",\"subject\":{Shown("n")},\"arms\":["
            + $"{{\"pattern\":{Shown("< 0")},\"result\":{Shown("\"negative\"")},\"outcome\":{Id("Probe.Rules.Size", size, "Match", 0)}}},"
            + $"{{\"pattern\":{Shown("x")},\"guard\":{Shown("x > 10 && x < 100")},\"result\":{Shown("\"big\"")},\"outcome\":{Id("Probe.Rules.Size", size, "Match", 1)}}},"
            + $"{{\"pattern\":{Shown("_")},\"result\":{Shown("{\n    \"small\";\n}")},\"outcome\":{Id("Probe.Rules.Size", size, "Match", 2)}}}]}}",
            RuleOf(json, "Probe.Rules", "Size"));
        // A body with a binding is its source: no local is inlined.
        Assert.Equal(
            $"{{\"kind\":\"source\",\"body\":{Shown("{\n    let doubled = n * 2;\n    if (doubled > 10) {\n        return \"many\";\n    }\n    return \"one\";\n}")}}}",
            RuleOf(json, "Probe.Rules", "Label"));
        // A trailing expression is the body's value, as a `return` is.
        Assert.Equal($"{{\"kind\":\"formula\",\"text\":{Shown("n + 1")}}}", RuleOf(json, "Probe.Rules", "Next"));
        // A nested match is canonical source, not a placeholder.
        Assert.Equal(
            $"{{\"kind\":\"formula\",\"text\":{Shown("n + (match n {\n    0 => 1\n    _ => 0\n})")}}}",
            RuleOf(json, "Probe.Rules", "Pick"));
        // An extern's body is the host's: the docs invent no rule for it.
        Assert.Null(RuleOf(json, "Probe.Host", "Now"));

        var kinds = json.RootElement.GetProperty("modules").EnumerateArray()
            .SelectMany(m => m.GetProperty("functions").EnumerateArray())
            .Select(f => f.TryGetProperty("rule", out var rule) ? rule.GetProperty("kind").GetString()! : "none")
            .GroupBy(kind => kind).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int> { ["formula"] = 3, ["table"] = 1, ["cases"] = 1, ["source"] = 1, ["none"] = 1 }, kinds);
    }

    /// <summary>Every shown rule text is canonical source: the formatter
    /// reads it back to the same text, so no statement, guard or nested arm
    /// is lost.</summary>
    [Fact]
    public void ShownRuleText_RoundTripsThroughTheFormatter()
    {
        using var json = JsonDocument.Parse(DocRender.Json([TrulicParser.Parse(Rules)]));
        var texts = new List<(string Text, bool Block)>();
        foreach (var function in Functions(json, "Probe.Rules"))
        {
            var rule = function.GetProperty("rule");
            switch (rule.GetProperty("kind").GetString())
            {
                case "formula":
                    texts.Add((rule.GetProperty("text").GetProperty("text").GetString()!, false));
                    break;
                case "source":
                    texts.Add((rule.GetProperty("body").GetProperty("text").GetString()!, true));
                    break;
                case "table":
                    foreach (var row in rule.GetProperty("rows").EnumerateArray())
                        texts.Add((row.GetProperty("result").GetProperty("text").GetString()!, false));
                    break;
                case "cases":
                    texts.Add((rule.GetProperty("subject").GetProperty("text").GetString()!, false));
                    foreach (var arm in rule.GetProperty("arms").EnumerateArray())
                    {
                        var result = arm.GetProperty("result").GetProperty("text").GetString()!;
                        texts.Add((result, result.StartsWith('{')));
                        if (arm.TryGetProperty("guard", out var guard))
                            texts.Add((guard.GetProperty("text").GetString()!, false));
                    }
                    break;
            }
        }
        Assert.Equal(13, texts.Count);
        // A block reads back as the body of a function, which the module
        // formatter prints at the fixed options the docs use.
        foreach (var (text, block) in texts)
            Assert.Equal(block ? $"module R\n\npure F(): Integer\n{text}\n" : text, block
                ? Formatter.FormatOrThrow($"module R\npure F(): Integer\n{text}\n")
                : Formatter.FormatExpression(TrulicParser.ParseExpression(text)));
    }

    /// <summary>
    /// A page states each rule above the function's examples (#1384). With
    /// no run, a table says that no run joined its rows to examples, and the
    /// source of any other body is collapsed.
    /// </summary>
    [Fact]
    public void Page_StatesTheRuleAboveTheExamples()
    {
        var page = DocRender.Markdown(TrulicParser.Parse(Rules));
        Assert.Contains("""
            ### `pure Fee`(zip: `String`, subtotal: `Decimal`): `Decimal`

            **Rule:** decision table

            | `zip` | `subtotal` | result |
            |---|---|---|
            | `"90210"` | `_` | `15.0` |
            | `"10001"` | `>= 100.0` | `0.0` |
            | `"10001"` | `_` | `8.0` |
            | `_` | `_` | `10.0` |

            _No run joined these rows to examples._

            **Verified behaviors:**

            - **fees** _[not run]_
              - `("90210", 20.0)` == 15.0
              - `("10001", 30.0)` == 8.0

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);
        Assert.Contains("""
            ### `pure Size`(n: `Integer`): `String`

            **Rule:** cases of `n`

            | case | when | result |
            |---|---|---|
            | `< 0` | — | `"negative"` |
            | `x` | `x > 10 && x < 100` | `"big"` |
            | `_` | — | `{ "small"; }` |

            _No run joined these cases to examples._

            **Verified behaviors:**

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);
        Assert.Contains("""
            ### `pure Due`(total: `Decimal`, discount: `Decimal`): `Decimal`

            **Rule:** `total * (1.0 - discount)`

            **Verified behaviors:**

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);
        Assert.Contains("""
            ### `pure Label`(n: `Integer`): `String`

            **Rule:**

            <details><summary>Source</summary>

            ```trulic
            {
                let doubled = n * 2;
                if (doubled > 10) {
                    return "many";
                }
                return "one";
            }
            ```

            </details>

            **Verified behaviors:**

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);
        Assert.Contains("""
            ### `pure Pick`(n: `Integer`): `Integer`

            **Rule:**

            ```trulic
            n + (match n {
                0 => 1
                _ => 0
            })
            ```

            **Verified behaviors:**

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);

        // Each body-bearing function states one rule, above its examples.
        var sections = page.Split("\n### ").Skip(1).ToArray();
        Assert.Equal(6, sections.Length);
        Assert.All(sections, section =>
        {
            Assert.Equal(1, Count(section, "**Rule:**"));
            Assert.True(section.IndexOf("**Rule:**", StringComparison.Ordinal) < section.IndexOf("**Verified behaviors:**", StringComparison.Ordinal));
        });
    }

    /// <summary>The HTML page draws the collapsed source as a details element
    /// whose text is escaped; the same lines in a doc comment stay text.</summary>
    [Fact]
    public void CollapsedSource_IsADetailsElementOnlyWhereThePageWritesIt()
    {
        var module = TrulicParser.Parse("""
            module Probe.Collapse

            /// <details><summary>Source</summary>
            ///
            /// </details>
            pure Quote(n: Integer): String
              verify "quotes" {
                (1) == "<b>"
              }
            {
              let mark = "<b>";
              return mark;
            }
            """);
        var system = DocSystemBuilder.Build([module]).System;
        var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-Probe.Collapse", "Probe.Collapse", markdown, "Probe.Collapse")], "");
        Assert.Contains("""
            <details><summary>Source</summary>
            <pre class="code" data-lang="trulic">
            {
                let mark = "&lt;b&gt;";
                return mark;
            }
            </pre>
            </details>
            """.Replace("\r\n", "\n"), html, StringComparison.Ordinal);
        Assert.Equal(1, Count(html, "<details"));
        Assert.Equal(1, Count(html, "</details>"));
        Assert.Contains("&lt;details&gt;&lt;summary&gt;Source&lt;/summary&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Each state of an outcome's evidence reads one way in a rule's last
    /// column, written out case by case: rows link to their rows, a proof or
    /// a sample is no row, a dead outcome is unreachable, a reference that no
    /// block names keeps its recorded name, and an outcome the build did not
    /// record says so. Only the linked rows and the claim carry anchors.
    /// </summary>
    [Fact]
    public void EachEvidenceState_ReadsItsOwnWayInTheRule()
    {
        const string source = """
            module Probe.States

            pure Grade(n: Integer): String
              verify "grades" {
                (1) == "low"
                (2) == "mid"
              }
              verify "bounded" forall (n) {
                (n) != "none"
              }
            {
              return match n {
                1 => "low"
                2 => "mid"
                3 => "high"
                4 => "top"
                5 => "max"
                6 => "six"
                7 => "seven"
                _ => "other"
              };
            }
            """;
        var site = Locate(source, "match n");
        const string owner = "Probe.States.Grade";
        DocEvidenceReference Row(string entry) => new(owner, entry, DocEvidenceReferenceKind.Row);
        DocEvidenceReference Claim(DocEvidenceReferenceKind kind) => new(owner, "forall_Grade_bounded", kind);
        DocOutcomeEvidence Arm(int ordinal, DocCoverageKind kind, params DocEvidenceReference[] references) =>
            new(new DocOutcomeId(owner, site.Line, site.Column, BranchSiteKind.Match, ordinal), kind, true, references);
        DocOutcomeEvidence[] outcomes =
        [
            Arm(0, DocCoverageKind.ByExample, Row("Grade_grades_Case1")),
            Arm(1, DocCoverageKind.UnverifiedOnly, Row("Grade_grades_Case2")),
            Arm(2, DocCoverageKind.ByProofOnly, Claim(DocEvidenceReferenceKind.Proof)),
            Arm(3, DocCoverageKind.SampledOnly, Claim(DocEvidenceReferenceKind.Sampled)),
            Arm(4, DocCoverageKind.Dead),
            Arm(5, DocCoverageKind.ByExample, Row("Grade_gone")),
            Arm(6, DocCoverageKind.None),
        ];
        var evidence = new DocOwnerEvidence(8, DocCoverageCounts.Of(outcomes), null, outcomes, null);
        var report = new DocEvidenceReport(
            new Dictionary<string, DocOwnerEvidence> { [owner] = evidence },
            new Dictionary<string, DocOwnerEvidence> { ["Probe.States"] = evidence });
        var page = DocRender.Markdown(TrulicParser.Parse(source), config: null, out _, evidence: report);

        Assert.Contains("""
            **Rule:** cases of `n`

            | case | result | shown by |
            |---|---|---|
            | `1` | `"low"` | ["grades", row 1](Probe.States.md#/functions/Grade/verify/1/row/1) |
            | `2` | `"mid"` | ["grades", row 2](Probe.States.md#/functions/Grade/verify/1/row/2) (unverified) |
            | `3` | `"high"` | no row; ["bounded", proof](Probe.States.md#/functions/Grade/forall/1) |
            | `4` | `"top"` | no row; ["bounded", sampled](Probe.States.md#/functions/Grade/forall/1) |
            | `5` | `"max"` | no row; proved unreachable |
            | `6` | `"six"` | row `Probe.States.Grade.Grade_gone` |
            | `7` | `"seven"` | no row |
            | `_` | `"other"` | no outcome recorded |

            **Verified behaviors:**

            """.Replace("\r\n", "\n"), page, StringComparison.Ordinal);
        Assert.Equal(new[] { "/declarations/function/4772616465", "/functions/Grade/verify/1/row/1", "/functions/Grade/verify/1/row/2", "/functions/Grade/forall/1" },
            System.Text.RegularExpressions.Regex.Matches(page, "<a id=\"([^\"]+)\"></a>").Select(m => m.Groups[1].Value));
    }

    /// <summary>
    /// A table with no input column is legal (C5): its rule has no column and
    /// rows with no cell, the page shows the result column alone, and the whole
    /// artifact conforms to the schema, as a one-column control does.
    /// </summary>
    [Fact]
    public void ATableWithNoColumns_IsAValidRule()
    {
        const string source = """
            module Probe.Zero

            pure Seven(): Integer
              verify "constant" {
                () == 7
              }
            {
              return table () {
                () => 7
              };
            }

            pure Same(n: Integer): Integer
              verify "same" {
                (1) == 1
              }
            {
              return table (n) {
                (_) => n
              };
            }
            """;
        var module = TrulicParser.Parse(source);
        var json = DocRender.Json([module]);
        using var parsed = JsonDocument.Parse(json);
        var zero = Locate(source, "table ()");
        var one = Locate(source, "table (n)");
        Assert.Equal(
            $"{{\"kind\":\"table\",\"columns\":[],\"rows\":[{{\"cells\":[],\"result\":{Shown("7")},\"outcome\":{Id("Probe.Zero.Seven", zero, "Table", 0)}}}]}}",
            RuleOf(parsed, "Probe.Zero", "Seven"));
        Assert.Equal(
            $"{{\"kind\":\"table\",\"columns\":[{Shown("n")}],\"rows\":[{{\"cells\":[{Shown("_")}],\"result\":{Shown("n")},\"outcome\":{Id("Probe.Zero.Same", one, "Table", 0)}}}]}}",
            RuleOf(parsed, "Probe.Zero", "Same"));
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        Assert.Contains("""
            **Rule:** decision table

            | result |
            |---|
            | `7` |

            """.Replace("\r\n", "\n"), DocRender.Markdown(module), StringComparison.Ordinal);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
