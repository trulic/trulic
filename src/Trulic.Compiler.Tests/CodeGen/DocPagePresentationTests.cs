using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// What a module page prints of its evidence and metadata (#1382, #1383):
/// each owner's figures below its declaration, each module figure once, no
/// column that every row leaves empty, and a coverage reference that names
/// its source block and row and links to it.
/// </summary>
public class DocPagePresentationTests
{
    private const string Page = """
        module Probe.Page

        error Fault {
          Bad
        }

        type Rate: Decimal
          check value >= 0.0 rejects Fault.Bad
          verify "a share" {
            (-0.01) rejects Fault.Bad
            (0.5) == 0.5
          }

        union Status {
          Draft
          Paid
        }

        union Event {
          Opened
          Closed
        }

        entity Order {
          Id: Uuid
          Total: Rate
          Status: Status

          check Total <= 1.0 rejects Fault.Bad

          transitions on Status {
            Pay: Draft => Paid
            Pay(note: String): Paid => unchanged

            verify "paying" {
              Pay(Order.Draft) is { Status: Status.Paid }
              Pay(Order.Draft with { Status: Status.Paid }, "again") is { Status: Status.Paid }
            }
          }

          example Draft {
            Id: "11111111-1111-1111-1111-111111111111"
            Total: 0.5
            Status: Status.Draft
          }
        }

        shape Tally {
          Count: Integer

          transitions {
            init { Count: 0 }

            Event {
              Opened: _ => with { Count: Count + 1 }
              Closed: _ => unchanged
            }
          }
        }

        pure Double(n: Integer): Integer
        {
          return n + n

          verify "doubles" {
            (2) == 4
          }
        }
        """;

    /// <summary>The owners of <see cref="Page"/>, written out: the page must
    /// show each one, and the fixture must hold exactly these.</summary>
    private static readonly string[] PageOwners =
    [
        "check:Probe.Page.Rate", "check:Probe.Page.Order", "Probe.Page.Double",
        "Probe.Page.Order.Pay@0", "Probe.Page.Order.Pay@1", "Probe.Page.Tally.handles:Event",
    ];

    private static DocOutcomeEvidence Outcome(DocCoverageKind kind, int ordinal = 0, bool requiresEvidence = true,
        int line = 1, int column = 1, params DocEvidenceReference[] references) =>
        new(new DocOutcomeId("Probe.Page.Owner", line, column, BranchSiteKind.If, ordinal), kind, requiresEvidence, references);

    private static DocMutationVariant Variant(string owner, DocMutationVerdict verdict, int occurrence) =>
        new(owner, [owner], "ArithmeticSwap", "+ -> -", occurrence, verdict, null, null, null, null, null, null);

    private static DocOwnerEvidence Owner(int cc, DocOutcomeEvidence[] outcomes, DocMutationVariant[]? variants) =>
        new(cc, DocCoverageCounts.Of(outcomes), variants is null ? null : DocMutationCounts.Of(variants), outcomes, variants);

    private static DocEvidenceReport Report(string module, IReadOnlyDictionary<string, DocOwnerEvidence> owners)
    {
        var outcomes = owners.Values.SelectMany(owner => owner.Outcomes).ToArray();
        var variants = owners.Values.Any(owner => owner.Variants is null) ? null : owners.Values.SelectMany(owner => owner.Variants!).ToArray();
        return new(owners, new Dictionary<string, DocOwnerEvidence>
        {
            [module] = Owner(owners.Values.Sum(owner => owner.Cc), outcomes, variants),
        });
    }

    private static Dictionary<string, DocOwnerEvidence> PageEvidence() => new(StringComparer.Ordinal)
    {
        ["check:Probe.Page.Rate"] = Owner(2, [Outcome(DocCoverageKind.ByExample), Outcome(DocCoverageKind.ByExample, 1)],
            [Variant("Probe.Page.Rate", DocMutationVerdict.DistinguishedByAnalysis, 1), Variant("Probe.Page.Rate", DocMutationVerdict.DistinguishedByDefect, 2)]),
        ["check:Probe.Page.Order"] = Owner(2, [Outcome(DocCoverageKind.Dead)], null),
        ["Probe.Page.Double"] = Owner(1, [],
            [Variant("Probe.Page.Double", DocMutationVerdict.DistinguishedByRowFailure, 1), Variant("Probe.Page.Double", DocMutationVerdict.DistinguishedByAnalysis, 2)]),
        ["Probe.Page.Order.Pay@0"] = Owner(1, [Outcome(DocCoverageKind.ByExample)], []),
        ["Probe.Page.Order.Pay@1"] = Owner(1, [Outcome(DocCoverageKind.None, requiresEvidence: false)], []),
        ["Probe.Page.Tally.handles:Event"] = Owner(1, [], [Variant("Probe.Page.Tally", DocMutationVerdict.Indistinguishable, 1)]),
    };

    private static ParsedModule Parse(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return module;
    }

    [Fact]
    public void TheReaderExplainsEachChangeWithoutInventingACatchingExample()
    {
        var module = Parse(Page);
        var variants = Enum.GetValues<DocMutationVerdict>()
            .Select((verdict, index) => Variant("Probe.Page.Double", verdict, index + 1)).ToArray();
        var evidence = Report(module.Name, new Dictionary<string, DocOwnerEvidence>
        {
            ["Probe.Page.Double"] = Owner(1, [], variants),
        });
        var system = DocSystemBuilder.Build([module], SemanticAnalyzer.Analyze([module]), run: new DocRunFacts
        {
            Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest([module]),
        }).System;
        var mark = DocumentationHtmlEmitter.NewBadgeMark();
        var html = DocumentationHtmlEmitter.Emit(system, DocumentationMarkdownEmitter.ModulePages(system, mark).ToList(), "", mark);
        var results = Regex.Matches(html, "<p class=\"change-result\">([^<]*)</p>").Select(m => m.Groups[1].Value);
        Assert.Equal(new[]
        {
            "An example passed on the original rule and caught this change.",
            "The changed rule caused a runtime error.",
            "The compiler rejected the change.",
            "A claim lost its previous verification result.",
            "No independent example caught the change.",
            "Every candidate example depended on the edited rule.",
            "Trulic could not finish this check.",
            "The solver proved the same behavior in the modeled domain.",
            "Both versions agreed on every input in the finite domain.",
        }, results);
        Assert.DoesNotContain("class=\"caught-examples\"", html);
    }

    [Fact]
    public void AModulePage_PrintsEachOwnersEvidenceBelowItsDeclaration_AndTheModuleFigureOnce()
    {
        var module = Parse(Page);
        Assert.Equal(PageOwners.Order(StringComparer.Ordinal),
            DocOutcomeOwners.Of(module, ModuleAnalysis.Build(module)).Select(owner => owner.Target).Order(StringComparer.Ordinal));
        var evidence = Report(module.Name, PageEvidence());

        var markdown = DocRender.Markdown(module, null, out var diagnostics, evidence: evidence);

        Assert.Empty(diagnostics);
        Assert.Equal("""
            # Module: Probe.Page

            ## Scenarios

            - doubles · `Double` · not run
            - a share · `Rate` · not run
            - paying · `Order` · not run

            ## Functions

            <a id="/declarations/function/446f75626c65"></a>

            ### `pure Double`(n: `Integer`): `Integer`

            **Rule:** `n + n`

            **Verified behaviors:**

            - **doubles** _[not run]_
              - `2` == 4

            **Evidence:** no branch outcomes to cover · CC 1

            **Mutation:** 2 changes · 1 caught by examples · 1 rejected by the compiler

            ## Types

            <a id="/declarations/alias/52617465"></a>

            ### `Rate`

            **Base type:** `Decimal`

            **Constraints:**

            - `value >= 0.0` rejects `Fault.Bad`

            **Verified construction:**

            - **a share** _[not run]_
              - `-0.01` rejects Fault.Bad
              - `0.5` == 0.5

            **Evidence:**

            - checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 1 caused runtime errors · 1 rejected by the compiler

            ## Unions

            <a id="/declarations/union/537461747573"></a>

            ### `Status`

            - **`Draft`**
            - **`Paid`**

            <a id="/declarations/union/4576656e74"></a>

            ### `Event`

            **Event** · [Probe.Page.Event.Closed](EVENT-FLOW.md) · Host supplied · Handled by [Probe.Page.Tally](Probe.Page.md#/declarations/shape/54616c6c79)

            **Event** · [Probe.Page.Event.Opened](EVENT-FLOW.md) · Host supplied · Handled by [Probe.Page.Tally](Probe.Page.md#/declarations/shape/54616c6c79)

            - **`Opened`**
            - **`Closed`**

            ## Errors

            <a id="/declarations/error/4661756c74"></a>

            ### `Fault`

            - **`Bad`**

            ## Shapes

            <a id="/declarations/shape/54616c6c79"></a>

            ### `Tally`

            **Event** · [Probe.Page.Event.Closed](EVENT-FLOW.md) · Host supplied

            **Event** · [Probe.Page.Event.Opened](EVENT-FLOW.md) · Host supplied

            | Field | Type |
            |-------|------|
            | `Count` | `Integer` |

            **Creation and restoration:**

            - **Creation mode:** `seed`
            - **Create:** `TallyTransitions.Initial` (complete declared `init` seed; direct `Parse` / JSON creation returns `CreationNotAllowed`)
            - **Restore:** `DomainRestorer.Restore<Tally>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
            - **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
            - **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.

            **Action field effects:**

            | Action | From | `Count` |
            | --- | --- | --- |
            | `Opened` | `_` | changed |
            | `Closed` | `_` | preserved |

            **Built from:** `Event`

            **Initial record:** `Count: 0`

            | Fact | Arrow |
            |------|-------|
            | `Opened` | `_ => with { Count: Count + 1 }` |
            | `Closed` | `_ => unchanged` |

            **Evidence:**

            - `Event` facts: no branch outcomes to cover · CC 1; mutation: 1 change · 1 missed

            - The checks missed a change · `+ -> -`

            ## Entities

            <a id="/declarations/entity/4f72646572"></a>

            ### `Order`

            **Identity:** `Id`

            | Field | Type |
            |-------|------|
            | `Id` | `Uuid` |
            | `Total` | [Rate](Probe.Page.md#/declarations/alias/52617465) |
            | `Status` | [Status](Probe.Page.md#/declarations/union/537461747573) |

            **Invariants:**

            - `Total <= 1.0` rejects `Fault.Bad`

            **Example `Draft`**

            ```trulic
            Id: "11111111-1111-1111-1111-111111111111"
            Total: 0.5
            Status: Status.Draft
            ```

            **Creation and restoration:**

            - **Creation mode:** `none`
            - **Create:** No public creation (`init` is absent; direct `Parse` / JSON creation returns `CreationNotAllowed`)
            - **Restore:** `DomainRestorer.Restore<Order>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
            - **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
            - **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
            - **Reachable from creation:** _none_
            - **Restorable only (not reachable from creation):** `Draft`, `Paid`

            **Action field effects:**

            | Action | From | `Id` | `Total` | `Status` |
            | --- | --- | --- | --- | --- |
            | `Pay()` | `Draft` | preserved | preserved | changed |
            | `Pay(note: String)` _(keeps status)_ | `Paid` | preserved | preserved | preserved |

            **State commands:**

            - <a id="/entities/Order/command/Pay()"></a>`Pay`
            - <a id="/entities/Order/command/Pay(String)"></a>`Pay(note: String)`

            **Commands by state:**

            | State | `Pay()` | `Pay(String)` |
            | --- | --- | --- |
            | `Draft` | → `Paid` (plain arrow; no row owed) | not allowed |
            | `Paid` | not allowed | keeps `Paid` (plain arrow; no row owed) |

            **State transitions:**

            ```mermaid
            flowchart LR
                Draft
                Paid
                Draft -->|"Pay()"| Paid
            ```

            - `Pay() · Draft → Paid` · ○ Declared · no recorded evidence
            - `Pay(String) · Paid → Paid` · ○ Declared · no recorded evidence

            **Final states:** `Paid`

            **Verified transitions:**

            - **paying** _[not run]_
              - `Pay(Order.Draft)` is { Status: Status.Paid } _(assumed start)_
                - checks `result.Status`
              - `Pay(Order.Draft with { Status: Status.Paid }, "again")` is { Status: Status.Paid } _(assumed start)_
                - checks `result.Status`

            **Evidence:**

            - checks: 1 outcome · 1 dead · CC 2; mutation: Not measured
            - `Pay()`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
            - `Pay(note: String)`: 1 outcome · 1 without evidence (1 plain; no row owed) · CC 1; mutation: No changes tested

            ## Module evidence

            **Evidence:** 5 outcomes · 3 by rows · 1 dead · 1 without evidence (1 plain; no row owed) · CC 8

            **Mutation:** Not measured

            ## Trust

            No trust entries.


            """.ReplaceLineEndings("\n"), markdown);

        // Every owner the model holds prints once, under its declaration.
        using var json = JsonDocument.Parse(DocRender.Json([module], evidence: evidence));
        var owners = json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray().ToArray();
        Assert.Equal(PageOwners.Length, owners.Length);
        Assert.Equal(PageOwners.Length, Regex.Count(markdown, "^(- .*; mutation: |\\*\\*Evidence:\\*\\* .* · CC )", RegexOptions.Multiline) - 1);
        Assert.DoesNotContain("check:", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ADocsJson_KeepsEveryCounter_AndTheOwnersDeclaration()
    {
        var module = Parse(Page);
        var json = DocRender.Json([module], evidence: Report(module.Name, PageEvidence()));
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        using var parsed = JsonDocument.Parse(json);
        var owners = parsed.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray().ToArray();
        Assert.Equal(new[]
        {
            ("check:Probe.Page.Rate", "check", "Probe.Page.Rate", (string?)null),
            ("check:Probe.Page.Order", "check", "Probe.Page.Order", null),
            ("Probe.Page.Double", "function", "Probe.Page.Double", null),
            ("Probe.Page.Order.Pay@0", "transition", "Probe.Page.Order", "Pay()"),
            ("Probe.Page.Order.Pay@1", "transition", "Probe.Page.Order", "Pay(note: String)"),
            ("Probe.Page.Tally.handles:Event", "facts", "Probe.Page.Tally", "Event"),
        }, owners.Select(owner => (owner.GetProperty("target").GetString()!, owner.GetProperty("kind").GetString()!,
            owner.GetProperty("declaration").GetString()!, owner.TryGetProperty("name", out var name) ? name.GetString() : null)));
        var double_ = owners.Single(owner => owner.GetProperty("target").GetString() == "Probe.Page.Double").GetProperty("evidence");
        Assert.Equal(new[] { 0, 0, 0, 0, 0, 0 }, double_.GetProperty("coverage").EnumerateObject().Select(item => item.Value.GetInt32()));
        Assert.Equal(new[] { 2, 1, 0, 1, 0, 0, 0, 0, 0, 0 }, double_.GetProperty("mutation").EnumerateObject().Select(item => item.Value.GetInt32()));
    }

    /// <summary>Every owner kind on every host kind: a union's block, a
    /// shape that decorates it, a union with an overload after an unrelated
    /// entry and no row, a whole record with two fact groups, a checked
    /// shape, and a private type and function of one name.</summary>
    private const string Owners = """
        module Probe.Owners

        error Fault {
          Bad
        }

        union Ev {
          Seen(N: Integer)
        }

        union Ping {
          Pinged
        }

        union Phase {
          Open
          Shut

          transitions {
            Go {
              Open => Shut
              Shut => Open
            }
          }
        }

        union Lamp {
          Off
          On

          transitions {
            Flip {
              Off => On
              On => Off
            }
            Dim: Off => unchanged
            Dim(level: Integer): On => unchanged
          }
        }

        shape Door {
          Phase: Phase
          N: Integer

          check N >= 0 rejects Fault.Bad

          transitions on Phase {
            Go
              with { N: N + 1 }
          }
        }

        shape Profile {
          Name: String
          Renames: Integer

          transitions {
            init { Name: "", Renames: 0 }
            Reset: _ => with { Name: "" }
            Rename(name: String): _ => with { Name: name }
            Ev {
              Seen evt: _ => with { Renames: Renames + evt.N }
            }
            Ping {
              Pinged: _ => unchanged
            }
          }
        }

        private type Code: Integer
          check value > 0 rejects Fault.Bad

        private pure Code(n: Integer): Integer {
          return n
        }
        """;

    /// <summary>The owners of <see cref="Owners"/>, written out from the
    /// source: target, kind, declaration, and the label the page gives.</summary>
    private static readonly (string Target, string Kind, string Declaration, string? Name)[] OwnerMetadata =
    [
        ("check:Probe.Owners.Door", "check", "Probe.Owners.Door", null),
        ("check:Probe.Owners.Code", "check", "Probe.Owners.Code", null),
        ("Probe.Owners.Code", "function", "Probe.Owners.Code", null),
        ("Probe.Owners.Phase.Go", "transition", "Probe.Owners.Phase", "Go"),
        ("Probe.Owners.Lamp.Flip", "transition", "Probe.Owners.Lamp", "Flip"),
        ("Probe.Owners.Lamp.Dim@1", "transition", "Probe.Owners.Lamp", "Dim()"),
        ("Probe.Owners.Lamp.Dim@2", "transition", "Probe.Owners.Lamp", "Dim(level: Integer)"),
        ("Probe.Owners.Door.Go", "transition", "Probe.Owners.Door", "Go"),
        ("Probe.Owners.Profile.Reset", "transition", "Probe.Owners.Profile", "Reset"),
        ("Probe.Owners.Profile.Rename", "transition", "Probe.Owners.Profile", "Rename"),
        ("Probe.Owners.Profile.handles:Ev", "facts", "Probe.Owners.Profile", "Ev"),
        ("Probe.Owners.Profile.handles:Ping", "facts", "Probe.Owners.Profile", "Ping"),
    ];

    private static (string Target, string Kind, string Declaration, string? Name)[] MetadataOf(string json)
    {
        using var parsed = JsonDocument.Parse(json);
        return [.. parsed.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray().Select(owner => (
            owner.GetProperty("target").GetString()!, owner.GetProperty("kind").GetString()!,
            owner.GetProperty("declaration").GetString()!, owner.TryGetProperty("name", out var name) ? name.GetString() : null))];
    }

    [Fact]
    public void EachOwner_NamesItsDeclaration_AndATransitionOrFactGroupItsLabel_MeasuredOrNot()
    {
        var module = Parse(Owners);
        Assert.Equal(OwnerMetadata.Select(owner => owner.Target),
            DocOutcomeOwners.Of(module, ModuleAnalysis.Build(module)).Select(owner => owner.Target));

        var unmeasured = DocRender.Json([module]);
        DocArtifactSchemaTests.AssertConformsToSchema(unmeasured);
        Assert.Equal(OwnerMetadata, MetadataOf(unmeasured));

        var evidence = Report(module.Name, OwnerMetadata.Select((owner, index) => (owner.Target, Evidence: Owner(index + 1, [Outcome(DocCoverageKind.ByExample)], [])))
            .ToDictionary(pair => pair.Target, pair => pair.Evidence, StringComparer.Ordinal));
        var measured = DocRender.Json([module], evidence: evidence);
        DocArtifactSchemaTests.AssertConformsToSchema(measured);
        Assert.Equal(OwnerMetadata, MetadataOf(measured));
    }

    [Fact]
    public void EachMeasuredOwner_PrintsOnceUnderItsDeclaration_InMarkdownAndHtml()
    {
        var module = Parse(Owners);
        var evidence = Report(module.Name, OwnerMetadata.Select((owner, index) => (owner.Target, Evidence: Owner(index + 1, [Outcome(DocCoverageKind.ByExample)], [])))
            .ToDictionary(pair => pair.Target, pair => pair.Evidence, StringComparer.Ordinal));
        var build = DocSystemBuilder.Build([module], analysis: null, run: new DocRunFacts { Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest([module]) }).System;
        var page = DocumentationMarkdownEmitter.Emit(build, build.Modules.Single());
        static string Line(int cc) => $"1 outcome · 1 by rows · CC {cc}; mutation: No changes tested";

        // Each declaration section, by its heading, and the evidence lines in it.
        var sections = Regex.Split(page, "\n(?=#{2,3} )").Where(section => section.StartsWith("### ", StringComparison.Ordinal))
            .ToDictionary(section => section[..section.IndexOf('\n')], section => section.Split('\n')
                .Where(line => line.StartsWith("- ", StringComparison.Ordinal) && line.Contains("; mutation: ", StringComparison.Ordinal)
                    || line.StartsWith("**Evidence:** ", StringComparison.Ordinal) || line.StartsWith("**Mutation:** ", StringComparison.Ordinal))
                .ToArray());
        Assert.Equal(new Dictionary<string, string[]>
        {
            ["### `Ev`"] = [],
            ["### `Ping`"] = [],
            ["### `Phase`"] = ["- `Go`: " + Line(4)],
            ["### `Lamp`"] = ["- `Flip`: " + Line(5), "- `Dim()`: " + Line(6), "- `Dim(level: Integer)`: " + Line(7)],
            ["### `Fault`"] = [],
            ["### `Door`"] = ["- checks: " + Line(1), "- `Go`: " + Line(8)],
            ["### `Profile`"] = ["- `Reset`: " + Line(9), "- `Rename`: " + Line(10), "- `Ev` facts: " + Line(11), "- `Ping` facts: " + Line(12)],
            ["### `private type Code`"] = ["- checks: " + Line(2)],
            ["### `private pure Code`(n: `Integer`): `Integer`"] = ["**Evidence:** 1 outcome · 1 by rows · CC 3", "**Mutation:** No changes tested"],
        }, sections);
        foreach (var internalName in new[] { "check:", "handles:", "Dim@1", "Dim@2", "Outcome owner" })
            Assert.DoesNotContain(internalName, page, StringComparison.Ordinal);

        // The single page puts the same lines in the same declaration's block.
        var html = DocumentationHtmlEmitter.Emit(build, [new HtmlDocPage("m-" + module.Name, module.Name, page, module.Name)], "");
        var blocks = Regex.Matches(html, "<div class=\"decl\" id=\"([^\"]+)\"[^>]*>(.*?)</div>", RegexOptions.Singleline)
            .ToDictionary(match => match.Groups[1].Value, match => Regex.Matches(match.Groups[2].Value,
                "<li>((?:(?!</li>).)*?; mutation: (?:(?!</li>).)*)</li>|<p><strong>(?:Evidence|Mutation):</strong> ([^<]*)</p>", RegexOptions.Singleline)
                .Select(item => (item.Groups[1].Success ? item.Groups[1].Value : item.Groups[2].Value).Replace("<code>", "`").Replace("</code>", "`")).ToArray());
        Assert.Equal(new Dictionary<string, string[]>
        {
            ["d-Probe.Owners.Ev"] = [],
            ["d-Probe.Owners.Ping"] = [],
            ["d-Probe.Owners.Phase"] = ["`Go`: " + Line(4)],
            ["d-Probe.Owners.Lamp"] = ["`Flip`: " + Line(5), "`Dim()`: " + Line(6), "`Dim(level: Integer)`: " + Line(7)],
            ["d-Probe.Owners.Fault"] = [],
            ["d-Probe.Owners.Door"] = ["checks: " + Line(1), "`Go`: " + Line(8)],
            ["d-Probe.Owners.Profile"] = ["`Reset`: " + Line(9), "`Rename`: " + Line(10), "`Ev` facts: " + Line(11), "`Ping` facts: " + Line(12)],
            ["d-Probe.Owners.Code"] = ["checks: " + Line(2)],
            ["d-Probe.Owners.Code-function"] = ["1 outcome · 1 by rows · CC 3", "No changes tested"],
        }, blocks);
    }

    private const string Links = """
        module Probe.Links

        error Fault {
          Bad
        }

        type Rate: Decimal
          check value >= 0.0 rejects Fault.Bad
          verify "a share" {
            (-0.01) rejects Fault.Bad
            (0.5) == 0.5
          }

        union Light {
          Off
          On

          transitions {
            Flip {
              Off => On
              On => Off
            }

            verify "paying" {
              Flip(Off) == Light.On
              Flip(On) == Light.Off
            }
          }
        }

        pure Rate(n: Decimal): Decimal
        {
          return n

          verify "a share" {
            (0.5) == 0.5
          }
          verify "doubling is even" forall (n) {
            (n) == n
          }
        }
        """;

    private const string Other = """
        module Probe.Other

        pure Use(n: Integer): Integer
        {
          return n

          verify "paying" {
            (1) == 1
          }
          verify "calls: a|b [c] *d*" {
            (2) == 2
            (3) == 3
          }
        }
        """;

    /// <summary>The pages of <see cref="Links"/> and <see cref="Other"/>
    /// whose matrix names rows and claims of both modules, and references
    /// the model cannot place.</summary>
    private static (DocSystem System, ParsedModule[] Modules) LinkSystem(string lineBreak = "")
    {
        var source = Links.Replace("\"paying\"", "\"pay" + lineBreak + "ing\"", StringComparison.Ordinal)
            .Replace("doubling is even", "doubling is" + (lineBreak.Length == 0 ? " " : lineBreak) + "even", StringComparison.Ordinal);
        ParsedModule[] modules = [TrulicParser.Parse(source), TrulicParser.Parse(Other)];
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claimEntry = VerifyEntryNaming.ClaimEntryName(Trulic.Runtime.Internal.Verification.ClaimKind.Forall, "Rate",
            modules[0].Declarations.OfType<FunctionDeclarationSyntax>().Single().ForallBlocks.Single().Name!);
        var flip = modules[0].Declarations.OfType<UnionDeclarationSyntax>().Single().Transitions!.Entries.Single().Arrows;
        DocEvidenceReference Row(string target, string entry) => new(target, entry, DocEvidenceReferenceKind.Row);
        var owner = Owner(1,
        [
            Outcome(DocCoverageKind.ByExample, 0, true, flip[0].Location.Line, flip[0].Location.Column,
                Row("Probe.Links.Light", "Light_paying_Case1"),
                Row("Probe.Other.Use", "Use_paying"),
                Row("Probe.Other.Use", "Use_calls_ab_c_d_Case2"),
                Row("check:Probe.Links.Rate", "type_Rate_a_share_Case2"),
                Row("Probe.Links.Rate", "Rate_a_share"),
                new("Probe.Links.Rate", claimEntry, DocEvidenceReferenceKind.Proof)),
            Outcome(DocCoverageKind.ByExample, 1, true, flip[1].Location.Line, flip[1].Location.Column,
                Row("Probe.Links.Light", "Light_paying_Case2"),
                new("Probe.Links.Rate", claimEntry, DocEvidenceReferenceKind.Sampled),
                Row("Probe.Links.Light", "Light_paying_Case3"),
                Row("Probe.Links.Light", "init_Light"),
                Row("Probe.Missing.Gone", "Gone_x"),
                new("Probe.Links.Rate", "Rate_a_share", DocEvidenceReferenceKind.Proof)),
        ], []);
        var evidence = new DocEvidenceReport(
            new Dictionary<string, DocOwnerEvidence>(StringComparer.Ordinal) { ["Probe.Links.Light.Flip"] = owner },
            new Dictionary<string, DocOwnerEvidence>(StringComparer.Ordinal));
        return (DocSystemBuilder.Build(modules, analysis: null, run: new DocRunFacts { Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest(modules) }).System, modules);
    }

    [Fact]
    public void ACoverageReference_NamesItsSourceBlockAndRow_AndLinksToThatRowAlone()
    {
        var (system, _) = LinkSystem();
        var pages = system.Modules.ToDictionary(module => module.Name + ".md", module => DocumentationMarkdownEmitter.Emit(system, module));

        Assert.Equal(new[]
        {
            "| `Off` | → `On` (plain arrow; no row owed) \\[[\"paying\", row 1](Probe.Links.md#/unions/Light/verify/1/row/1), "
                + "[\"paying\", row 1](Probe.Other.md#/functions/Use/verify/1/row/1), "
                + "[\"calls: a\\|b \\[c\\] \\*d\\*\", row 2](Probe.Other.md#/functions/Use/verify/2/row/2), "
                + "[\"a share\", row 2](Probe.Links.md#/types/Rate/verify/1/row/2), "
                + "[\"a share\", row 1](Probe.Links.md#/functions/Rate/verify/1/row/1), "
                + "[\"doubling is even\", proof](Probe.Links.md#/functions/Rate/forall/1)\\] |",
            "| `On` | → `Off` (plain arrow; no row owed) \\[[\"paying\", row 2](Probe.Links.md#/unions/Light/verify/1/row/2), "
                + "[\"doubling is even\", sampled](Probe.Links.md#/functions/Rate/forall/1), "
                + "row `Probe.Links.Light.Light_paying_Case3`, row `Probe.Links.Light.init_Light`, "
                + "row `Probe.Missing.Gone.Gone_x`, proof `Probe.Links.Rate.Rate_a_share`\\] |",
        }, pages["Probe.Links.md"].Split('\n').Where(line => line.StartsWith("| `O", StringComparison.Ordinal)));

        // Each anchor sits on the row or claim it names, and only a row a
        // reference names carries one.
        Assert.Equal(new[]
        {
            "<a id=\"/declarations/function/52617465\"></a>",
            "  - <a id=\"/functions/Rate/verify/1/row/1\"></a>`0.5` == 0.5",
            "- <a id=\"/functions/Rate/forall/1\"></a>**doubling is even** _[not run]_ — `forall (n)`",
            "<a id=\"/declarations/alias/52617465\"></a>",
            "  - <a id=\"/types/Rate/verify/1/row/2\"></a>`0.5` == 0.5",
            "<a id=\"/declarations/union/4c69676874\"></a>",
            "- <a id=\"/unions/Light/command/Flip\"></a>`Flip`",
            "  - <a id=\"/unions/Light/verify/1/row/1\"></a>`Flip(Off)` == Light.On _(assumed start)_",
            "  - <a id=\"/unions/Light/verify/1/row/2\"></a>`Flip(On)` == Light.Off _(assumed start)_",
            "<a id=\"/declarations/error/4661756c74\"></a>",
        },pages["Probe.Links.md"].Split('\n').Where(line => line.Contains("<a id=", StringComparison.Ordinal)));
        Assert.Equal(new[]
        {
            "<a id=\"/declarations/function/557365\"></a>",
            "  - <a id=\"/functions/Use/verify/1/row/1\"></a>`1` == 1",
            "  - <a id=\"/functions/Use/verify/2/row/2\"></a>`3` == 3",
        }, pages["Probe.Other.md"].Split('\n').Where(line => line.Contains("<a id=", StringComparison.Ordinal)));

        // Every link reaches exactly one anchor on its page.
        var links = pages.Values.SelectMany(page => Regex.Matches(page, @"\]\(([A-Za-z.]+\.md)#([^)]+)\)").Select(match => (Page: match.Groups[1].Value, Fragment: match.Groups[2].Value))).ToList();
        Assert.Equal(8, links.Count);
        foreach (var (page, fragment) in links)
            Assert.Equal(1, Regex.Count(pages[page], Regex.Escape($"<a id=\"{fragment}\"></a>")));

        // The single page keeps each target: every link's id is on the page once.
        var html = DocumentationHtmlEmitter.Emit(system,
            [.. system.Modules.Select(module => new HtmlDocPage("m-" + module.Name, module.Name, pages[module.Name + ".md"], module.Name))], "");
        var hrefs = Regex.Matches(html, "href=\"#(m-Probe\\.[A-Za-z]+/[^\"]+)\"").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(links.Select(link => "m-" + link.Page[..^3] + link.Fragment), hrefs);
        foreach (var href in hrefs)
            Assert.Equal(1, Regex.Count(html, Regex.Escape($"id=\"{href}\"")));
    }

    [Theory]
    [InlineData("\\n", "\n", "\\n")]
    [InlineData("\\r", "\r", "\\r")]
    [InlineData("\\r\\n", "\r\n", "\\r\\n")]
    public void ACoverageLabel_KeepsLineBreaksInTheModel_AndEscapesThemInMatrixLinks(string sourceBreak, string decodedBreak, string displayBreak)
    {
        var (baseline, _) = LinkSystem();
        var (system, _) = LinkSystem(sourceBreak);
        var module = system.Modules.Single(m => m.Name == "Probe.Links");
        Assert.Equal("pay" + decodedBreak + "ing", module.Unions.Single().TransitionGraph!.Verifications.Single().Name);
        Assert.Equal("doubling is" + decodedBreak + "even", module.Functions.Single().ForallClaims.Single().Name);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(system, DocJson.Options));
        var jsonModule = json.RootElement.GetProperty("modules")[0];
        Assert.Equal("pay" + decodedBreak + "ing", jsonModule.GetProperty("unions")[0].GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("name").GetString());
        Assert.Equal("doubling is" + decodedBreak + "even", jsonModule.GetProperty("functions")[0].GetProperty("forallClaims")[0].GetProperty("name").GetString());
        static string[] Matrix(string page) => page.Split('\n').Where(line => line.StartsWith("| `O", StringComparison.Ordinal)).ToArray();
        var writtenBreak = displayBreak.Replace("\\", "\\\\", StringComparison.Ordinal);
        var expected = Matrix(DocumentationMarkdownEmitter.Emit(baseline, baseline.Modules[0]))
            .Select(line => line.Replace("\"paying\", row 1](Probe.Links", "\"pay" + writtenBreak + "ing\", row 1](Probe.Links", StringComparison.Ordinal)
                .Replace("\"paying\", row 2](Probe.Links", "\"pay" + writtenBreak + "ing\", row 2](Probe.Links", StringComparison.Ordinal)
                .Replace("doubling is even", "doubling is" + writtenBreak + "even", StringComparison.Ordinal)).ToArray();
        var markdown = DocumentationMarkdownEmitter.Emit(system, module);
        Assert.Equal(expected, Matrix(markdown));
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-Probe.Links", module.Name, markdown, module.Name)], "");
        Assert.Equal(2, Regex.Count(html, "<tr><td><code>O(?:ff|n)</code></td>"));
        Assert.Equal(2, Regex.Count(html, Regex.Escape("pay" + displayBreak + "ing") + "\", row"));
        Assert.Equal(2, Regex.Count(html, Regex.Escape("doubling is" + displayBreak + "even") + "\", (?:proof|sampled)"));
    }

    private const string Columns = """
        module Probe.Columns

        tag PII propagates

        tag Secret propagates redacts

        tag Owner {
          Team: String
        }

        /// The channel.
        enum Channel {
          Web
          Store
        }

        enum Plain {
          One
          Two
        }

        shape Bare {
          Id: Uuid
          Count: Integer
        }

        shape Tagged {
          @PII Email: String
          Count: Integer
        }

        shape Described {
          /// The id.
          Id: Uuid
          Count: Integer
        }
        """;

    [Fact]
    public void ATable_LeavesOutAColumnEveryRowLeavesEmpty_AndKeepsAnyOtherColumn()
    {
        var markdown = DocRender.Markdown(Parse(Columns));
        Assert.Equal(new[]
        {
            "| Tag | Propagates | Declares `redacts` | Parameters |",
            "|-----|:---------:|:----------------:|------------|",
            "| `@PII` | yes | no | — |",
            "| `@Secret` | yes | yes | — |",
            "| `@Owner` | no | no | `Team: String` |",
            "| Member | Value | Wire string |",
            "|---|---|---|",
            "| `Web` | 0 | `Web` |",
            "| `Store` | 1 | `Store` |",
            "| Member | Value | Wire string |",
            "|---|---|---|",
            "| `One` | 0 | `One` |",
            "| `Two` | 1 | `Two` |",
            "| Field | Type |",
            "|-------|------|",
            "| `Id` | `Uuid` |",
            "| `Count` | `Integer` |",
            "| Field | Type | Tags |",
            "|-------|------|------|",
            "| `Email` | `String` | `@PII` |",
            "| `Count` | `Integer` | — |",
            "| Field | Type | Description |",
            "|-------|------|-------------|",
            "| `Id` | `Uuid` | The id. |",
            "| `Count` | `Integer` | — |",
        }, markdown.Split('\n').Where(line => line.StartsWith('|')));

        var bare = DocRender.Markdown(Parse("""
            module Probe.Bare

            tag Plain
            """));
        Assert.Equal(new[] { "| Tag | Propagates | Declares `redacts` |", "|-----|:---------:|:----------------:|", "| `@Plain` | no | no |" },
            bare.Split('\n').Where(line => line.StartsWith('|')));
    }

    [Fact]
    public void TheIndex_GivesTheNumericModelOnce_AndAModuleWithoutRationaleItsNameAlone()
    {
        ParsedModule[] modules =
        [
            Parse("module Probe.Index.Bare"),
            Parse("module Probe.Index.Told\n\nrationale {\n  Why it is here. More.\n}"),
            Parse("module Probe.Index.Empty\n\nrationale {\n}"),
        ];
        var actualIndex = DocRender.Index(modules, hasRequirements: false, hasGovernance: false);
        var revisionLine = Assert.Single(actualIndex.Split('\n'), l => l.StartsWith("_Revision: source `", StringComparison.Ordinal));
        Assert.Equal("""
            # Modules

            Auto-generated by `trulic compile`. Each build replaces this folder whole, so do not edit or add files here.

            _Numeric model: `exact-rational-v1` (language reference §4.8)._

            ## `Probe.Index`

            - [`Bare`](Probe.Index.Bare.md)
            - [`Empty`](Probe.Index.Empty.md) — _empty rationale_
            - [`Told`](Probe.Index.Told.md) — Why it is here.

            """.ReplaceLineEndings("\n"), actualIndex.Replace(revisionLine + "\n\n", "", StringComparison.Ordinal));
        foreach (var module in modules)
            Assert.DoesNotContain("Numeric model", DocRender.Markdown(module), StringComparison.Ordinal);
    }

    [Fact]
    public void TheSinglePage_ShowsEachModuleFigureOnce_AndKeepsTheSystemFigureAndTrustEntries()
    {
        var module = Parse(Page);
        var evidence = Report(module.Name, PageEvidence());
        var build = DocSystemBuilder.Build([module], analysis: null, run: new DocRunFacts { Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest([module]) }).System;
        var page = DocumentationMarkdownEmitter.Emit(build, build.Modules.Single());
        var index = DocumentationMarkdownEmitter.EmitIndex(build, hasRequirements: false, hasGovernance: false);
        var html = DocumentationHtmlEmitter.Emit(build,
            [new HtmlDocPage("index", "Modules", index, null), new HtmlDocPage("m-" + module.Name, module.Name, page, module.Name)], "");
        var moduleFigure = evidence.Modules[module.Name].CoverageSummary;
        var systemFigure = build.Evidence!.Summary;
        // One module makes the system figure the module figure plus its mutation.
        Assert.Equal(1, Regex.Count(html, Regex.Escape(moduleFigure) + "(?!;)"));
        Assert.Equal(1, Regex.Count(html, Regex.Escape(systemFigure)));
        Assert.Equal("""
            <section id="trust-report" class="page">
            <h1>Trust report</h1>
            <p>What the system's claims rest on, module by module: the externs reached, the claims refused or only sampled, the rows that observe a canonical capability default, and the unresolved mutation comparisons.</p>
            <p>No trust entries.</p>
            </section>
            """.ReplaceLineEndings("\n"), html[html.IndexOf("<section id=\"trust-report\"", StringComparison.Ordinal)..(html.IndexOf("</section>", html.IndexOf("<section id=\"trust-report\"", StringComparison.Ordinal), StringComparison.Ordinal) + "</section>".Length)]);
    }
}
