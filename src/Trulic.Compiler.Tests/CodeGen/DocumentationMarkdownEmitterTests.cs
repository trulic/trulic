using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocumentationMarkdownEmitterTests
{
    [Fact]
    public void SharedGraphListsOnlyTheRecordsThatExtendThisUnion()
    {
        var modules = ParseModules("""
            module Shop
            union Status {
              Open
              Closed
              transitions {
                Close: Open => Closed
                verify "close" { Close(Open) == Closed }
              }
            }
            shape Ticket {
              State: Status
              transitions on State { }
            }
            shape Copy { State: Status }
            """, """
            module Desk
            import Shop { Status }
            entity CaseFile {
              Id: Uuid
              State: Status
              transitions on State { }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var system = DocSystemBuilder.Build(modules, analysis).System;
        var shop = system.Modules.Single(m => m.Name == "Shop");
        var graph = Assert.Single(shop.Unions).TransitionGraph!;
        Assert.Equal(["Desk.CaseFile", "Shop.Ticket"], graph.DecoratedBy);
        var markdown = DocumentationMarkdownEmitter.Emit(system, shop);
        Assert.Equal(["**Records that use these transitions** — `Desk.CaseFile`, `Shop.Ticket`"],
            markdown.Split('\n').Where(line => line.StartsWith("**Records that use these transitions**", StringComparison.Ordinal)));

        var local = DocSystemBuilder.Build(modules, analysis, documented: new HashSet<string> { "Shop" }).System;
        Assert.Equal(["Shop.Ticket"], Assert.Single(Assert.Single(local.Modules).Unions).TransitionGraph!.DecoratedBy);
    }

    private static string EmitMarkdown(string source)
    {
        var module = TrulicParser.Parse(source);
        return DocRender.Markdown(module);
    }

    private static List<ParsedModule> ParseModules(params string[] sources) =>
        sources.Select(TrulicParser.Parse).ToList();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyCurrentClaimChecksReachTheGuide(bool stale)
    {
        var module = TrulicParser.Parse("""
            module Shop.Fees
            pure Rate(n: Integer): Integer {
              return n
              verify "same" forall (n) { (n) == n }
            }
            """);
        var claim = new DocClaimCheck("Shop.Fees.Rate", 4, 3, new ClaimResult.Proven(null), "NotRun", null, null);
        var docs = DocSystemBuilder.Build([module], run: new DocRunFacts
        {
            EvidenceRevision = stale ? "previous" : DocSystemBuilder.SourceDigest([module]),
            Work = new Dictionary<string, DocVerificationWork> { [module.Name] = new([claim], []) },
        }).System;
        Assert.Equal(stale, docs.Revision!.StaleEvidence);
        var page = Assert.Single(docs.Modules);
        Assert.Equal(!stale, page.Work is not null);
        Assert.Equal(!stale, docs.Work is not null);
        var markdown = DocumentationMarkdownEmitter.Emit(docs, page);
        var html = DocumentationHtmlEmitter.Emit(docs, [new HtmlDocPage("m-Shop.Fees", module.Name, markdown, module.Name)], "");
        foreach (var output in new[] { markdown, html })
            Assert.Equal(!stale, output.Contains("Independent check could not confirm an input.", StringComparison.Ordinal));
        using var json = System.Text.Json.JsonDocument.Parse(DocumentationJsonEmitter.Emit(docs));
        Assert.Equal(!stale, json.RootElement.TryGetProperty("work", out _));
        Assert.Equal(!stale, json.RootElement.GetProperty("modules")[0].TryGetProperty("work", out _));
    }

    [Fact]
    public void GenericOverloadLabelsKeepTypeArgumentsInMarkdownProse()
    {
        var md = EmitMarkdown("""
            module Shop.Test
            union State {
              Open
              Shut
              transitions {
                /// By count.
                Take(n: List<Integer>): Open => Shut
                  because "Count"
                  fulfills("REQ-1")
                /// By label.
                Take(s: List<String>): Open => Shut
                  because "Label"
                  fulfills("REQ-2")
              }
            }
            """);
        Assert.Equal([
            @"- **Take(List\<Integer\>)** — By count.",
            @"- **Take(List\<String\>)** — By label.",
            @"- **Take(List\<Integer\>): Open -> Shut** — fulfills `REQ-1`",
            @"- **Take(List\<String\>): Open -> Shut** — fulfills `REQ-2`",
            @"- **Take(List\<Integer\>): Open -> Shut** — Count",
            @"- **Take(List\<String\>): Open -> Shut** — Label",
        ], md.Split('\n').Where(line => line.StartsWith("- **Take(", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("/home/user/Fees.trulic", false, null)]
    [InlineData("D:/work/Fees.trulic", false, null)]
    [InlineData(@"\\host\work\Fees.trulic", false, null)]
    [InlineData("../secret/Fees.trulic", false, null)]
    [InlineData("dir/../Fees.trulic", false, null)]
    [InlineData("dir/not-source.md", false, null)]
    [InlineData("Rates:EU.trulic", false, "Rates%3AEU.trulic")]
    [InlineData("Å:EU.trulic", false, "%C3%85%3AEU.trulic")]
    [InlineData("a:b.trulic", false, "a%3Ab.trulic")]
    [InlineData("Current.trulic", true, "Current.trulic")]
    public void OnlyLocalSourcePathsSurviveInTheModelAndBothPages(string path, bool stale, string? encoded)
    {
        var module = TrulicParser.Parse("module Shop.Fees\n");
        var docs = DocSystemBuilder.Build([module],
            config: TrulicProjectConfig.Empty with { Docs = DocsConfig.Default with { Source = DocsConfig.Links } },
            run: new DocRunFacts
        {
            EvidenceRevision = stale ? "previous" : null,
            SourceFiles = new Dictionary<string, string> { [module.Name] = path },
        }).System;
        Assert.Equal(stale, docs.Revision!.StaleEvidence);
        var markdown = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single());
        var html = DocumentationHtmlEmitter.Emit(docs, [new HtmlDocPage("m-Shop.Fees", module.Name, markdown, module.Name)], "");
        using var json = System.Text.Json.JsonDocument.Parse(DocumentationJsonEmitter.Emit(docs));
        var present = json.RootElement.GetProperty("modules")[0].TryGetProperty("sourceFile", out var file);
        if (encoded is null)
        {
            Assert.False(present);
            Assert.DoesNotContain("Source file", markdown);
            Assert.DoesNotContain("Source file", html);
            return;
        }
        Assert.Equal(path, file.GetString());
        Assert.Contains($"[Source file](../../{encoded})", markdown);
        Assert.Contains($"<a href=\"../../{encoded}\">Source file</a>", html);
    }

    [Fact]
    public void EmptyModule_ProducesHeader()
    {
        var md = EmitMarkdown("module Test.Empty");
        Assert.Contains("# Module: Test.Empty", md);
    }

    [Fact]
    public void ErrorUnion_InjectedByExternInAnotherModule_SurfacesInMarkdown()
    {
        // #380: an error union declared in one module but rejected by an extern
        // in another gains an injected `Unexpected` variant. Rendering the
        // declaring module with the full module set must surface it (matching
        // the JSON artifact); rendering it alone cannot see the foreign extern
        // and under-reports — the regression this guards.
        var modules = ParseModules(
            """
            module App.Domain
            error UserError {
              NotFound
            }
            """,
            """
            extern module Ext.Users impl "U.impl.cs"
            import App.Domain { UserError }
            public extern Get(id: String): Result<String, UserError>
            """);
        var domain = modules[0];

        var withFullSet = DocRender.Markdown(
            domain, config: null, out _, claims: null, allModules: modules);
        Assert.Contains("**`Unexpected", withFullSet);
        Assert.Contains("_(injected)_", withFullSet);

        // Single-module render cannot see Ext.Users.Get, so no injection.
        var domainOnly = DocRender.Markdown(domain);
        Assert.DoesNotContain("Unexpected", domainOnly);
    }

    [Fact]
    public void AForallClaim_PrintsItsBadge_InEachStateOfTheRun()
    {
        // #407, #1392: a claim prints a badge in each state, so a page of a
        // build that ran no claims, a claim the run answered nothing, and a
        // refused claim never read as a proven one.
        var src = """
            module Test.Doc
            pure Id(n: Integer): Integer
            {
              return n

              verify "identity" forall (n) { (n) == n }
            }
            """;
        var module = TrulicParser.Parse(src);
        var proof = module.Declarations.OfType<FunctionDeclarationSyntax>().Single().ForallBlocks.Single();
        var key = DocVerificationStatus.KeyFor("Test.Doc.Id", DocVerificationStatus.Forall,
            proof.Location.Line, proof.Location.Column);

        // The module summary links each claim, so a run gives the claim an anchor before its label.
        string Claim(DocClaimRun? claims) => System.Text.RegularExpressions.Regex.Replace(Assert.Single(
            DocRender.Markdown(module, config: null, out _, claims).Split('\n'), line => line.Contains("**identity** _[", StringComparison.Ordinal)),
            "<a id=\"[^\"]*\"></a>", "");
        DocClaimRun Run(ClaimResult result) => DocRender.Claims(new Dictionary<string, ClaimResult> { [key] = result });

        Assert.StartsWith("- **identity** _[not run]_ — ", Claim(null), StringComparison.Ordinal);
        Assert.StartsWith("- **identity** _[no result]_ — ", Claim(DocRender.Claims(new Dictionary<string, ClaimResult>())), StringComparison.Ordinal);
        Assert.StartsWith("- **identity** _[sampled(200)]_ — ", Claim(Run(new ClaimResult.Sampled(200))), StringComparison.Ordinal);
        Assert.StartsWith("- **identity** _[refused]_ — ", Claim(Run(new ClaimResult.Refused())), StringComparison.Ordinal);

        var proven = DocRender.Markdown(module, config: null, out _, Run(new ClaimResult.Proven("obligation at line 3: bounded input at line 2")));
        Assert.Contains("**identity** _[proven]_ — ", proven, StringComparison.Ordinal);
        Assert.Equal(
            "  - Assumption evidence: obligation at line 3: bounded input at line 2",
            Assert.Single(proven.Split('\n'), line => line.Contains("Assumption evidence:")));
        Assert.DoesNotContain("Assumption evidence:", DocRender.Markdown(module, config: null, out _, Run(new ClaimResult.Proven(null))));
    }

    [Fact]
    public void ReachesExtern_RendersFlag_OnExternReachingFunction()
    {
        var modules = ParseModules("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(data: Bytes): Bytes
            """, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes { return Hash(d) }
            """);
        var app = modules.Single(m => m.Name == "App.Core");

        var md = DocRender.Markdown(app, config: null, out _, allModules: modules);

        Assert.Contains("Reaches an `extern`", md);
        Assert.Contains("TRULIC3013", md);
    }

    // =========================================================================
    // #306: emit namespace in the module header
    // =========================================================================

    [Fact]
    public void EmitNamespace_NoPrefix_NotRendered()
    {
        var md = EmitMarkdown("module Test.Plain");

        Assert.DoesNotContain("Emit namespace", md);
    }

    [Fact]
    public void EmitNamespace_ConfigPrefix_Rendered()
    {
        var module = TrulicParser.Parse("module Test.Plain");
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            NamespacePrefix: "Acme");

        var md = DocRender.Markdown(module, config, out _);

        // The header keeps the Trulic module name; the resolved emit
        // namespace is surfaced as a separate annotation.
        Assert.Contains("# Module: Test.Plain", md);
        Assert.Contains("Acme.Test.Plain", md);
    }

    [Fact]
    public void Module_WithRationale_IncludesRationaleCallout()
    {
        var md = EmitMarkdown("""
            module Test.Rationale

            rationale {
              Long-term retention over acquisition.
            }
            """);
        Assert.Contains("## Rationale", md);
        Assert.Contains("> ", md);
    }

    [Fact]
    public void ExternFunctions_RenderImplicitRejects()
    {
        var md = EmitMarkdown("""
            extern module Standard.Encoding impl "Encoding.impl.cs"

            error EncodingError {
              InvalidHexCharacter
            }

            public extern ToHex(data: Bytes): String
            public extern FromHex(text: String): Result<Bytes, EncodingError>
            """);

        Assert.Contains("**Rejects:** `ExternFault`", md);
        Assert.Contains("**Rejects:** [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)", md);
    }

    [Fact]
    public void Shape_DocComments_RenderAsFieldTableDescriptions()
    {
        var md = EmitMarkdown("""
            module Test.Shape

            /// A cart line item.
            shape LineItem {
              /// Stock keeping unit
              Sku: String
              /// Ordered quantity
              Quantity: Integer
            }
            """);
        Assert.Contains("A cart line item.", md);
        // No field carries a tag, so the table has no Tags column (#1383).
        Assert.Contains("| Field | Type | Description |\n|-------|------|-------------|\n"
            + "| `Sku` | `String` | Stock keeping unit |\n| `Quantity` | `Integer` | Ordered quantity |\n\n", md);
    }

    [Fact]
    public void UnionVariants_WithDocs_RenderAsBulletList()
    {
        var md = EmitMarkdown("""
            module Test.Union

            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Confirmed
              Confirmed
            }
            """);
        Assert.Contains("- **`Draft`** — Customer is still editing", md);
        Assert.Contains("- **`Confirmed`** — Confirmed", md);
    }

    [Fact]
    public void UnionTypeCases_RenderBeforeTheInlineCases_NamingTheirType()
    {
        var md = EmitMarkdown("""
            module Test.Union

            shape Card {
              Number: Integer
            }

            union Tender(Card, List<Integer>) {
              Cash(Amount: Integer)
            }
            """);
        Assert.Contains(
            "- **`Card`** _(type case: [Card](Test.Union.md#/declarations/shape/43617264))_\n- **`List<Integer>`** _(type case: `List<Integer>`)_\n- **`Cash`(Amount: `Integer`)**",
            md, StringComparison.Ordinal);
    }

    [Fact]
    public void Trait_WithDocs_RendersTraitsSection()
    {
        var md = EmitMarkdown("""
            module Test.Trait

            /// Anything priceable.
            trait Billable {
              Total: Decimal
            }
            """);
        Assert.Contains("## Traits", md);
        Assert.Contains("### `Billable`", md);
        Assert.Contains("Anything priceable.", md);
    }

    [Fact]
    public void Function_WithDocAndVerify_ShowsBoth()
    {
        var md = EmitMarkdown("""
            module Test.Func

            /// Doubles the value.
            pure Double(n: Integer): Integer
            {
              return n + n

              verify "positive path" { (2) == 4 }
            }
            """);
        Assert.Contains("### `pure Double`(n: `Integer`): `Integer`", md);
        Assert.Contains("Doubles the value.", md);
        Assert.Contains("**Verified behaviors:**", md);
        Assert.Contains("positive path", md);
    }

    [Fact]
    public void ShapeWithTransitions_OverAnImportedUnion_PrintsStartAndFinalStates()
    {
        // The governed union resolves through the module's imports, as the
        // generated IsTerminal resolves it, so the page prints the states the
        // code answers for.
        var modules = ParseModules("""
            module Test.Shared

            union Status {
              Draft
              Shipped
            }
            """, """
            module Test.Orders

            import Test.Shared { Status }

            shape Order {
              State: Status
              transitions on State {
                Make: init => Draft
                Ship: Draft => Shipped
              }
            }
            """);
        var md = DocRender.Markdown(
            modules[1], TrulicProjectConfig.Empty, out _, claims: null, allModules: modules);

        Assert.Contains("**Starts as:** `Draft`\n\n**Final states:** `Shipped`\n\n", md);
    }

    [Fact]
    public void ShapeWithTransitions_EmbedsMermaidFencedBlock()
    {
        var md = EmitMarkdown("""
            module Test.Trans

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
              }
            }
            """);
        // The section ends where the trust report (#1047) begins.
        var start = md.IndexOf("**State transitions:**", StringComparison.Ordinal);
        Assert.True(start >= 0, md);
        Assert.Equal(
            "**State transitions:**\n\n"
            + "```mermaid\n"
            + "flowchart LR\n"
            + "    Draft\n"
            + "    Active\n"
            + "    Draft -->|\"Activate\"| Active\n"
            + "```\n\n"
            + "- `Activate · Draft → Active` · ○ Declared · no recorded evidence\n\n"
            + "**Final states:** `Active`\n\n",
            md[start..md.IndexOf("## Trust", start, StringComparison.Ordinal)].ReplaceLineEndings("\n"));
    }

    [Fact]
    public void UnionBlock_RendersItsEntry_FinalStates_NeverClaims_AndNotAllowedRows()
    {
        var md = EmitMarkdown("""
            module Test.Trans

            union Post {
              Draft
              Published
              Archived

              transitions {
                Write: init => Draft
                Publish: Draft => Published
                Archive: [Draft, Published] => Archived
                never Archived => Draft because "an archive is final"
                never ever Archived => Published

                verify "publishing" {
                  Publish(Draft) == Post.Published
                  Publish(Archived) rejects NotAllowed
                  Archive(Post.Archived) rejects NotAllowed
                }
              }
            }
            """);
        // The section ends where the trust report (#1047) begins.
        var start = md.IndexOf("**State transitions:**", StringComparison.Ordinal);
        Assert.True(start >= 0, md);
        Assert.Equal(
            "**State transitions:**\n"
            + "\n"
            + "```mermaid\n"
            + "flowchart LR\n"
            + "    Draft\n"
            + "    Published\n"
            + "    Archived\n"
            + "    __start((\" \"))\n"
            + "    __start -->|\"Write\"| Draft\n"
            + "    Draft -->|\"Publish\"| Published\n"
            + "    Draft -->|\"Archive\"| Archived\n"
            + "    Published -->|\"Archive\"| Archived\n"
            + "    Archived -.->|\"never: an archive is final\"| Draft\n"
            + "    Archived -.->|\"never, by any route\"| Published\n"
            + "    linkStyle 4,5 stroke:red,stroke-dasharray:5 5\n"
            + "```\n"
            + "\n"
            + "- `Write · init → Draft` · ○ Declared · no recorded evidence\n"
            + "- `Publish · Draft → Published` · ○ Declared · no recorded evidence\n"
            + "- `Archive · Draft → Archived` · ○ Declared · no recorded evidence\n"
            + "- `Archive · Published → Archived` · ○ Declared · no recorded evidence\n\n"
            + "**Starts as:** `Draft`\n"
            + "\n"
            + "**Final states:** `Archived`\n"
            + "\n"
            + "**Never:**\n"
            + "\n"
            + "- `Archived` never reaches `Draft` by one arrow — an archive is final\n"
            + "- `Archived` never reaches `Published`, by any route\n"
            + "\n"
            + "**Verified transitions:**\n"
            + "\n"
            + "- **publishing** _[not run]_\n"
            + "  - `Publish(Draft)` == Post.Published _(assumed start)_\n"
            + "  - `Publish(Archived)` is not allowed while `Archived` _(assumed start)_\n"
            + "  - `Archive(Post.Archived)` is not allowed while `Archived` _(assumed start)_\n"
            + "\n",
            md[start..md.IndexOf("## Trust", start, StringComparison.Ordinal)].ReplaceLineEndings("\n"));
    }

    [Fact]
    public void FieldMachine_NotAllowedRow_ReadsOnTheExample_NotAsAState()
    {
        // A field machine's row subject is an example of the record, so the
        // sentence names the example rather than calling it a state (#744).
        var md = EmitMarkdown("""
            module Test.Trans

            union Status {
              Draft
              Active
            }

            shape Doc {
              Status: Status

              example Fresh {
                Status: Status.Draft
              }

              transitions on Status {
                Activate: Draft => Active
                Reopen: Active => Draft

                verify "refusal" {
                  Reopen(Doc.Fresh) rejects NotAllowed
                }
              }
            }
            """);
        var start = md.IndexOf("**Verified transitions:**", StringComparison.Ordinal);
        Assert.True(start >= 0, md);
        var section = md[start..].ReplaceLineEndings("\n");
        var next = section.IndexOf("\n## ", StringComparison.Ordinal);
        Assert.Equal(
            "**Verified transitions:**\n"
            + "\n"
            + "- **refusal** _[not run]_\n"
            + "  - `Reopen(Doc.Fresh)` is not allowed on `Doc.Fresh` _(assumed start)_\n"
            + "\n",
            next < 0 ? section : section[..(next + 1)]);
    }

    /// <summary>An example states its state, so the page marks one that is not where the state machine starts (#1769).</summary>
    [Theory]
    [InlineData("init Draft", new[] { "**Example `Fresh`**", "**Example `Live`** _(assumed start)_", "**Example `First`**", "**Example `Next`** _(assumed start)_", "**Example `Chosen`**" })]
    [InlineData("", new[] { "**Example `Fresh`**", "**Example `Live`**", "**Example `First`**", "**Example `Next`**", "**Example `Chosen`**" })]
    public void AnExampleOutsideTheInitialState_IsMarkedAsAssumed(string init, string[] headings)
    {
        var md = EmitMarkdown($$"""
            module Test.Trans

            union Status {
              Draft
              Active(By: String)
            }

            shape Doc {
              Status: Status

              example Fresh {
                Status: Status.Draft
              }

              example Live {
                Status: Status.Active("today")
              }

              example First {
                Status: Start()
              }

              example Next {
                Status: After("now")
              }

              // The build cannot compute this one, so the page makes no claim about it.
              example Chosen {
                Status: "a".Length > 0 ? Status.Draft : Status.Active("later")
              }

              transitions on Status {
                {{init}}
                Activate(by: String): Draft => Active(by)
              }
            }

            pure Start(): Status
            {
              return Status.Draft
            }

            pure After(by: String): Status
            {
              return Status.Active(by)
            }

            shape Plain {
              Id: Integer

              example One {
                Id: 1
              }
            }

            tag Secret redacts

            shape Case {
              @Secret
              Status: Status

              example Open {
                Status: Status.Active("now")
              }

              transitions on Status {
                init Draft
                Start(by: String): Draft => Active(by)
              }
            }
            """);

        Assert.Equal([.. headings, "**Example `One`**", "**Example `Open`**"],
            md.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("**Example", StringComparison.Ordinal)));
    }

    [Fact]
    public void GenericTypes_RenderWithTypeArguments()
    {
        var md = EmitMarkdown("""
            module Test.GenericRender

            shape Audit {
              UpdatedAt: Option<Instant>
              Events: List<Map<String, Integer>>
            }

            pure FindOne(id: Integer): Option<String>
            {
              return None

              verify "miss" { (0) == None }
            }
            """);
        Assert.Contains("| `UpdatedAt` | `Option<Instant>` |", md);
        Assert.Contains("| `Events` | `List<Map<String, Integer>>` |", md);
        Assert.Contains("): `Option<String>`", md);
    }

    [Fact]
    public void TypeAliasChecks_RenderAsConstraintBullets()
    {
        var md = EmitMarkdown("""
            module Test.Constraints

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("must be non-negative")
            """);
        Assert.Contains("**Constraints:**", md);
        Assert.Contains("`value >= 0.0` rejects `InvalidMoney(\"must be non-negative\")`", md);
        // Regression against the old "**Checks:** 1" placeholder — the real
        // condition must be rendered, not just the count.
        Assert.DoesNotContain("**Checks:** 1", md);
    }

    [Fact]
    public void TypeAliasVerifications_RenderRows()
    {
        var md = EmitMarkdown("""
            module Test.AliasDocs
            error Bad { Invalid }
            type Positive: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" {
                (0) rejects Bad.Invalid
                (1) == 1
              }
            """);
        Assert.Contains("**Verified construction:**", md);
        Assert.Contains("- **boundary**", md);
        Assert.Contains("  - `0` rejects Bad.Invalid", md);
        Assert.Contains("  - `1` == 1", md);
    }

    [Fact]
    public void ExampleBlock_RendersFieldAssignmentsAsFencedBlock()
    {
        var md = EmitMarkdown("""
            module Test.Examples

            shape LineItem {
              Sku: String
              Quantity: Integer

              example Standard {
                Sku: "WIDGET-001"
                Quantity: 2
              }
            }
            """);
        Assert.Contains("**Example `Standard`**", md);
        Assert.Contains("```trulic", md);
        Assert.Contains("Sku: \"WIDGET-001\"", md);
        Assert.Contains("Quantity: 2", md);
    }

    [Fact]
    public void ExampleBlock_HeadingShowsAWrittenType()
    {
        // #700: the heading reads like the source line `example One: Box<Integer>`.
        var md = EmitMarkdown("""
            module Test.Examples

            shape Box<T> {
              Payload: T

              example One: Box<Integer> {
                Payload: 1
              }
            }
            """);
        Assert.Contains("**Example `One: Box<Integer>`**\n\n```trulic\nPayload: 1\n```\n", md);
    }

    [Fact]
    public void NestedBlockDocs_RenderAtTheirNamedOwners()
    {
        var md = EmitMarkdown("""
            module Test.NestedDocs
            union State {
              A
              B
            }
            shape Sample {
              Status: State
              /// The standard fixture.
              example Standard { Status: State.A }
              transitions on Status {
                /// Advances the state.
                Go() { A => B }
                /// Checks the transition.
                verify "go" { Go(Sample.Standard) is { Status: State.B } }
              }
            }
            pure Identity(n: Integer): Integer
            {
              return n

              /// Checks the function.
              verify "identity" { (1) == 1 }
            }
            """);

        Assert.Contains("**Example `Standard`** — The standard fixture.", md);
        Assert.Contains("- **Go** — Advances the state.", md);
        Assert.Contains("- **go** — Checks the transition.", md);
        Assert.Contains("- **identity** — Checks the function.", md);
    }

    [Fact]
    public void Function_WithRejectsAndCapabilities_RendersBothLines()
    {
        var md = EmitMarkdown("""
            module Test.FuncClauses

            error OrderError {
              Invalid(Reason: String)
            }

            shape Order { Id: Uuid }

            contextual SubmitOrder(order: Order): Order
              rejects OrderError
              using [Moment]
            {
              return order

              verify "stub" { (Order.Sample) == Order.Sample }
            }

            shape OrderSample {
              Id: Uuid
              example Sample {
                Id: "00000000-0000-0000-0000-000000000000"
              }
            }
            """);
        Assert.Contains("**Rejects:** [OrderError](Test.FuncClauses.md#/declarations/error/4f726465724572726f72)", md);
        Assert.Contains("**Uses capabilities:** `Moment`", md);
    }

    [Fact]
    public void FunctionSection_RendersEveryRejectsChannel()
    {
        // #751: the clause is a set of channels, and the page names each one.
        var md = EmitMarkdown("""
            module Test.Channels

            error MathError {
              DivideByZero
            }

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Both(i: Integer, d: Integer): WireId
              rejects MathError.DivideByZero | WireId.OutOfRange
            {
              if (d == 0) {
                reject MathError.DivideByZero
              }
              let w: WireId = i - d
              return w

              verify "both" {
                (4, 2) == 2
                (4, 0) rejects MathError.DivideByZero
                (-4, 2) rejects WireId.OutOfRange
              }
            }
            """);
        // The whole section, not a line of it: a channel list that drops or
        // reorders a channel, or a row that loses its owner, reddens here.
        var start = md.IndexOf("### `pure Both`(", StringComparison.Ordinal);
        Assert.True(start >= 0, md);
        var end = md.IndexOf("\n## ", start, StringComparison.Ordinal);
        var section = (end < 0 ? md.Substring(start) : md.Substring(start, end - start)).TrimEnd();
        Assert.Equal(
            string.Join("\n",
                "### `pure Both`(i: `Integer`, d: `Integer`): [WireId](Test.Channels.md#/declarations/alias/576972654964)",
                "",
                "_The guide omits the function body. See the signature and verification evidence._",
                "",
                "**Rejects:** `MathError.DivideByZero` | `WireId.OutOfRange`",
                "",
                "**Verified behaviors:**",
                "",
                "- **both** _[not run]_",
                "  - `(4, 2)` == 2",
                "  - `(4, 0)` rejects MathError.DivideByZero",
                "  - `(-4, 2)` rejects WireId.OutOfRange"),
            section.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadModel_RendersOnItsShapesPage_BuiltFromItsUnion()
    {
        // Re-expressed from a projection's section (#744, D5): a read model
        // is its shape's `transitions` block, so its page is the shape's,
        // which names the union it is built from.
        var md = EmitMarkdown("""
            module Test.Proj

            union Evt {
              A(Id: Uuid)
              B(Id: Uuid)
            }

            shape State {
              Count: Integer

              transitions {
                init {
                  Count: 0
                }

                Evt {
                  A evt: _ => with { Count: Count + 1 }
                  B evt: _ => with { Count: Count - 1 }
                }
              }
            }
            """);
        Assert.DoesNotContain("## Projections", md);
        Assert.Contains("### `State`", md);
        Assert.Contains("**Built from:** `Evt`", md);
    }

    [Fact]
    public void TypedTag_RendersParametersColumn()
    {
        var md = EmitMarkdown("""
            module Test.Tags

            tag Plain
            tag Owner {
              Name: String
              Team: String
            }
            """);
        Assert.Contains("| Tag | Propagates | Declares `redacts` | Parameters |\n|-----|:---------:|:----------------:|------------|\n"
            + "| `@Plain` | no | no | — |\n| `@Owner` | no | no | `Name: String`, `Team: String` |\n\n", md);
    }

    [Fact]
    public void Function_ParamAndReturnTags_RenderedInSignature()
    {
        var md = EmitMarkdown("""
            module Test.ReturnTags

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"
            }
            """);
        // The signature line shows both the parameter's and the return type's
        // tag annotations, matching the source form.
        Assert.Contains("`pure Anonymize`(input: @PII `String`): @Public `String`", md);
    }

    [Fact]
    public void Function_NoTags_KeepsItsNameAndTypeSpelling()
    {
        var md = EmitMarkdown("""
            module Test.Plain

            pure Identity(x: String): String
            {
              return x
            }
            """);
        Assert.Contains("`pure Identity`(x: `String`): `String`", md);
    }

    [Fact]
    public void Function_WithCheckClauses_RendersPreconditionsSection()
    {
        var md = EmitMarkdown("""
            module Test.FuncChecks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(items: String, item: String): String
              rejects OrderError
              check items.Length < 10
                rejects OrderError.TooManyItems(items.Length + 1, 10)
            {
              return items
            }
            """);
        Assert.Contains("**Preconditions:**", md);
        Assert.Contains("`items.Length < 10` rejects", md);
    }

    [Fact]
    public void Function_WithCheckClauseAndBecause_RendersBecauseRationale()
    {
        var md = EmitMarkdown("""
            module Test.FuncChecks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(items: String, item: String): String
              rejects OrderError
              check items.Length < 10
                rejects OrderError.TooManyItems(items.Length + 1, 10)
                because "Orders are capped at 10 line items"
            {
              return items
            }
            """);
        Assert.Contains("Orders are capped at 10 line items", md);
    }

    [Fact]
    public void Function_WithoutCheckClauses_NoPreconditionsSection()
    {
        var md = EmitMarkdown("""
            module Test.FuncChecks

            pure Add(a: Integer, b: Integer): Integer {
              return a + b
            }
            """);
        Assert.DoesNotContain("**Preconditions:**", md);
    }

    [Fact]
    public void Function_WithForallClaims_RendersOneSection()
    {
        // Every forall block renders under one heading, with the
        // forall-binding list, optional `where`, and the comparison
        // operator surfacing in each assertion bullet (#922).
        var md = EmitMarkdown("""
            module Test.PropertyBlocks

            pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
            {
              return item * (1.0 - rate)

              verify "discount never exceeds the input" forall (item, rate) where rate >= 0.0 {
                (item, rate) <= item
              }
              verify "non-negative when bounded" forall (item, rate) where rate >= 0.0 {
                (item, rate) >= 0.0
              }
            }
            """);

        Assert.Single(md.Split('\n'), line => line == "**Claims about all inputs:**");
        Assert.DoesNotContain("**Proofs:**", md);
        Assert.DoesNotContain("**Conjectures:**", md);
        Assert.Contains("**discount never exceeds the input**", md);
        Assert.Contains("forall (item, rate) where rate >= 0.0", md);
        Assert.Contains("<= item", md);
        Assert.Contains("**non-negative when bounded**", md);
        Assert.Contains(">= 0.0", md);
    }

    [Fact]
    public void Function_TypedForallBinding_RendersTypeAnnotation()
    {
        // A fresh `forall (x: T)` binding that does not match an
        // enclosing parameter must show its explicit type annotation in
        // the rendered binding list.
        var md = EmitMarkdown("""
            module Test.TypedBinding

            pure Identity(): Integer
            {
              return 0

              verify "round-trip" forall (x: Integer) {
                () == 0
              }
            }
            """);
        Assert.Contains("forall (x: Integer)", md);
    }

    // =========================================================================
    // EmitRequirements — repo-wide Requirements Coverage page
    // =========================================================================

    [Fact]
    public void EmitRequirements_ReturnsNull_WhenNoFulfillsAnywhere()
    {
        var modules = ParseModules(
            "module Demo.Empty",
            """
            module Demo.HasFn

            pure Add(a: Integer, b: Integer): Integer { return a + b }
            """);
        Assert.Null(DocRender.Requirements(modules));
    }

    [Fact]
    public void EmitRequirements_GroupsFunctionAndTransitionAnchorsUnderOneId()
    {
        // A function-level fulfills and a transition-arrow fulfills on
        // the same REQ-id must surface as one section listing both
        // anchors with their kind-specific suffix rendered.
        var modules = ParseModules(
            """
            module Demo.Fn

            pure Double(n: Integer): Integer
              fulfills("REQ-7")
            {
              return n + n
            }
            """,
            """
            module Demo.Tr

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active fulfills("REQ-7")
                }
              }
            }
            """);

        var md = DocRender.Requirements(modules);
        Assert.NotNull(md);
        Assert.Contains("# Requirements Coverage", md);
        Assert.Contains("## REQ-7", md);
        Assert.Contains("**Demo.Fn** — function `Double`", md);
        Assert.Contains("**Demo.Tr** — transition on `Order` — `Activate: Draft -> Active`", md);
    }

    [Fact]
    public void EmitRequirements_LinksAConfiguredTrackerIdInItsHeading()
    {
        // The module page links a fulfills ID through the trackers map, so
        // the page that groups by that ID links it too. An ID with no
        // configured prefix stays plain.
        var config = TrulicProjectConfig.Empty with
        {
            Trackers = new Dictionary<string, string> { ["PRIV"] = "https://example.com/privacy/{id}" },
        };
        var modules = ParseModules("""
            module Demo.Req

            pure Double(n: Integer): Integer
              fulfills("PRIV-12", "REQ-7")
            {
              return n + n

              verify "doubles" {
                (2) == 4
              }
            }
            """);

        var md = DocRender.Requirements(modules, config);

        Assert.NotNull(md);
        var headings = md.Split('\n').Where(l => l.StartsWith("## ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["## [PRIV-12](https://example.com/privacy/12)", "## REQ-7"], headings);
    }

    [Fact]
    public void EmitRequirements_NamesTheOwnerOfEveryVerifyHeaderAnchor()
    {
        var modules = ParseModules("""
            module Demo.V

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }

                verify "activates" fulfills("REQ-7") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "Basic" fulfills("REQ-7") {
                (2) == 4
              }
            }

            union OrderEvent {
              Placed(Id: Integer)
            }

            shape Count {
              Total: Integer

              transitions {
                init {
                  Total: 0
                }

                OrderEvent {
                  Placed evt: _ => with { Total: Total + 1 }
                }

                verify "counts" fulfills("REQ-7") {
                  [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
                }
              }
            }

            error PositiveError { NotPositive }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "bounds" fulfills("REQ-7") {
                (1) == 1
              }
            """);

        // Anchors sort by (module, kind, function, verify name): the three
        // function-less verifications come first, by their block name.
        var md = DocRender.Requirements(modules);
        Assert.NotNull(md);
        var section = md[md.IndexOf("## REQ-7", StringComparison.Ordinal)..];
        Assert.Equal(
            """
            ## REQ-7

            - **Demo.V** — verification on `Order` / verify `activates` — not run
            - **Demo.V** — verification on type `Positive` / verify `bounds` — not run
            - **Demo.V** — verification on `Count` / verify `counts` — not run
            - **Demo.V** — verification `Double` / verify `Basic` — not run


            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            section);
    }

    [Fact]
    public void EmitRequirements_WritesTheOutcomeOfEachVerifyBlock()
    {
        // A verification anchor reads its block's own outcome, whichever
        // declaration owns the block and whether or not it has `forall`.
        // A function anchor has no outcome of its own.
        var module = TrulicParser.Parse("""
            module Demo.S

            pure Double(n: Integer): Integer
              fulfills("REQ-7")
            {
              return n + n

              verify "Basic" fulfills("REQ-7") {
                (2) == 4
              }
              verify "adds" fulfills("REQ-7") forall (n) {
                (n) == n + n
              }
            }

            error PositiveError { NotPositive }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "bounds" fulfills("REQ-7") {
                (1) == 2
              }

            union Door {
              Closed
              Open

              transitions {
                init Closed

                OpenIt: Closed => Open

                verify "opens" fulfills("REQ-7") {
                  OpenIt(Closed) == Open
                }
                verify "always opens" fulfills("REQ-7") forall (state) {
                  OpenIt(state) == Open
                }
              }
            }
            """);
        var function = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var alias = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        var door = module.Declarations.OfType<UnionDeclarationSyntax>().Single().Transitions!;
        string Key(string target, string kind, SyntaxView block) =>
            DocVerificationStatus.KeyFor(target, kind, block.Location.Line, block.Location.Column);
        var statuses = new Dictionary<string, ClaimResult>
        {
            [Key("Demo.S.Double", DocVerificationStatus.Verify, function.VerifyBlocks[0])] = new ClaimResult.Verified(),
            [Key("Demo.S.Double", DocVerificationStatus.Forall, function.ForallBlocks[0])] = new ClaimResult.Proven(null),
            [Key(CheckOwners.CheckTarget("Demo.S", "Positive"), DocVerificationStatus.Verify, alias.VerifyBlocks[0])] = new ClaimResult.Failed(),
            [Key("Demo.S.Door", DocVerificationStatus.Forall, door.ForallBlocks[0])] = new ClaimResult.Sampled(200),
        };

        var md = DocRender.Requirements([module], claims: DocRender.Claims(statuses));

        Assert.NotNull(md);
        var section = md[md.IndexOf("## REQ-7", StringComparison.Ordinal)..];
        Assert.Equal(
            """
            ## REQ-7

            - **Demo.S** — function `Double`
            - **Demo.S** — verification on `Door` / verify `always opens` — sampled(200)
            - **Demo.S** — verification on type `Positive` / verify `bounds` — failed
            - **Demo.S** — verification on `Door` / verify `opens` — no result
            - **Demo.S** — verification `Double` / verify `Basic` — verified
            - **Demo.S** — verification `Double` / verify `adds` — proven


            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            section);
    }

    [Fact]
    public void VerifyHeaderFulfills_RendersOnEveryVerificationSite()
    {
        var md = EmitMarkdown("""
            module Test.VerifyFulfills

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }

                verify "activates" fulfills("JIRA-42") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "Basic" fulfills("SPEC-104-B", "GH-123") {
                (2) == 4
              }
            }

            union OrderEvent {
              Placed(Id: Integer)
            }

            shape Count {
              Total: Integer

              transitions {
                init {
                  Total: 0
                }

                OrderEvent {
                  Placed evt: _ => with { Total: Total + 1 }
                }

                verify "counts" fulfills("REQ-9") {
                  [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
                }
              }
            }
            """);
        Assert.Contains("- **Basic** _[not run]_ — fulfills `SPEC-104-B`, `GH-123`\n", md);
        Assert.Contains("- **activates** _[not run]_ — fulfills `JIRA-42`\n", md);
        Assert.Contains("- **counts** _[not run]_ — fulfills `REQ-9`\n", md);
    }

    private const string VerifyFulfillsOnEverySite = """
        module Test.VerifyTrackers

        union Status {
          Draft
          Active
        }

        shape Order {
          Status: Status
          transitions on Status {
            Activate {
              Draft => Active
            }

            verify "activates" fulfills("REQ-1") {
              Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
            }
          }
        }

        pure Double(n: Integer): Integer
        {
          return n + n

          verify "Basic" fulfills("REQ-2") {
            (2) == 4
          }
        }

        union OrderEvent {
          Placed(Id: Integer)
        }

        shape Count {
          Total: Integer

          transitions {
            init {
              Total: 0
            }

            OrderEvent {
              Placed evt: _ => with { Total: Total + 1 }
            }

            verify "counts" fulfills("REQ-3") {
              [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
            }
          }
        }

        error WeightError { NotPositive }

        type WeightKg: Integer
          check value > 0 rejects WeightError.NotPositive
          verify "positive" fulfills("REQ-4") {
            (0) rejects WeightError.NotPositive
            (1) == 1
          }
        """;

    [Fact]
    public void VerifyHeaderFulfills_LinksTheTrackerOnEveryVerificationSite()
    {
        var config = new TrulicProjectConfig(
            new Dictionary<string, string> { ["REQ"] = "https://example.com/req/{id}" },
            new Dictionary<string, ConfigSeverityOverride>());

        var md = DocRender.Markdown(TrulicParser.Parse(VerifyFulfillsOnEverySite), config, out var diagnostics);

        Assert.Contains("- **activates** _[not run]_ — fulfills [REQ-1](https://example.com/req/1)\n", md);
        Assert.Contains("- **Basic** _[not run]_ — fulfills [REQ-2](https://example.com/req/2)\n", md);
        Assert.Contains("- **counts** _[not run]_ — fulfills [REQ-3](https://example.com/req/3)\n", md);
        Assert.Contains("- **positive** _[not run]_ — fulfills [REQ-4](https://example.com/req/4)\n", md);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void VerifyHeaderFulfills_UnknownTrackerPrefix_WarnsOnceAtEveryVerificationSite()
    {
        var config = new TrulicProjectConfig(
            new Dictionary<string, string> { ["JIRA"] = "https://example.com/jira/{id}" },
            new Dictionary<string, ConfigSeverityOverride>());

        var md = DocRender.Markdown(TrulicParser.Parse(VerifyFulfillsOnEverySite), config, out var diagnostics);

        Assert.Contains("- **activates** _[not run]_ — fulfills `REQ-1`\n", md);
        Assert.Contains("- **Basic** _[not run]_ — fulfills `REQ-2`\n", md);
        Assert.Contains("- **counts** _[not run]_ — fulfills `REQ-3`\n", md);
        Assert.Contains("- **positive** _[not run]_ — fulfills `REQ-4`\n", md);
        // One warning per rendered reference: the four verify lines, plus
        // the function's aggregate `**Fulfills:**` line, which lists its
        // verify references again (as it does for a proof's).
        Assert.Equal(5, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticCodes.FulfillsUnknownTracker, d.Code));
        Assert.Equal(["REQ-1", "REQ-2", "REQ-2", "REQ-3", "REQ-4"], diagnostics.Select(d => d.Message[(d.Message.IndexOf('\'') + 1)..d.Message.IndexOf('\'', d.Message.IndexOf('\'') + 1)]).Order());
    }

    [Fact]
    public void TransitionArrowFulfills_IsListedOnTheModulePage()
    {
        // The arrow owns its IDs, so the module page lists them beside the
        // arrow and links or warns as it does for every other site.
        var config = new TrulicProjectConfig(
            new Dictionary<string, string> { ["JIRA"] = "https://example.com/jira/{id}" },
            new Dictionary<string, ConfigSeverityOverride>());
        var module = TrulicParser.Parse("""
            module Test.ArrowTrackers

            union Status {
              Draft
              Active
              Closed
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                    fulfills("JIRA-42", "REQ-7")
                }
                Close {
                  Active => Closed
                }
              }
            }
            """);

        var md = DocRender.Markdown(module, config, out var diagnostics);

        var start = md.IndexOf("**Transition requirements:**\n\n", StringComparison.Ordinal);
        Assert.True(start >= 0, md);
        var section = md[start..md.IndexOf("\n\n", start + "**Transition requirements:**\n\n".Length, StringComparison.Ordinal)];
        Assert.Equal(
            "**Transition requirements:**\n\n- **Activate: Draft -> Active** — fulfills [JIRA-42](https://example.com/jira/42), `REQ-7`",
            section);
        var warning = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.FulfillsUnknownTracker, warning.Code);
        Assert.Contains("'REQ-7'", warning.Message);
    }

    [Fact]
    public void EmitGlossary_ListsEachExportedTermWithItsDefinitionAndUsers()
    {
        var docs = DocSystemBuilder.Build(ParseModules(
            """
            module Sales.Orders

            tag Reviewed

            /// A request to buy goods that a client
            /// has confirmed.
            ///
            /// The second paragraph stays on the module page.
            @Reviewed
            shape Order { Id: OrderId, Status: Status }

            /// The number of an order.
            type OrderId: String

            enum Status { Open, Paid }

            /// Internal.
            private shape Draft { Id: OrderId }

            pure Same(id: OrderId): OrderId { return id }
            """,
            """
            module Billing.Invoices
            import Sales.Orders { Order }

            /// A demand for payment | one confirmed order.
            entity Invoice(Id) {
              Id: String
              Order: Order
            }

            /// The state of an invoice.
            union Status { Sent, Settled(At: Instant) }

            error BillingError { NotDue }

            trait Dated { At: Instant }
            """)).System;

        var glossary = DocumentationMarkdownEmitter.EmitGlossary(docs);

        Assert.Equal("""
            # Glossary

            The terms that the modules of this system declare for others to use. Each definition is the first paragraph of the description in the source.

            | Term | Kind | Module | Definition | Tags | Used by |
            |----|----|------|----------|----|-------|
            | [BillingError](Billing.Invoices.md#/declarations/error/42696c6c696e674572726f72) | error | [Billing.Invoices](Billing.Invoices.md) | _No description_ | — | — |
            | [Dated](Billing.Invoices.md#/declarations/trait/4461746564) | trait | [Billing.Invoices](Billing.Invoices.md) | _No description_ | — | — |
            | [Invoice](Billing.Invoices.md#/declarations/entity/496e766f696365) | entity | [Billing.Invoices](Billing.Invoices.md) | A demand for payment \| one confirmed order. | — | — |
            | [Order](Sales.Orders.md#/declarations/shape/4f72646572) | shape | [Sales.Orders](Sales.Orders.md) | A request to buy goods that a client has confirmed. | `@Reviewed` | [Billing.Invoices](Billing.Invoices.md) |
            | [OrderId](Sales.Orders.md#/declarations/alias/4f726465724964) | type alias | [Sales.Orders](Sales.Orders.md) | The number of an order. | — | — |
            | [Status](Billing.Invoices.md#/declarations/union/537461747573) | union | [Billing.Invoices](Billing.Invoices.md) | The state of an invoice. | — | — |
            | [Status](Sales.Orders.md#/declarations/enum/537461747573) | enum | [Sales.Orders](Sales.Orders.md) | _No description_ | — | — |


            """, glossary);

        // The offline page shows the same rows, and each link opens a section of the page.
        var pages = docs.Modules.Select(m => new HtmlDocPage("m-" + m.Name, m.Name, DocumentationMarkdownEmitter.Emit(docs, m), m.Name))
            .Append(new HtmlDocPage("glossary", "Glossary", glossary!, null)).ToList();
        var html = DocumentationHtmlEmitter.Emit(docs, pages, "");
        var section = html[html.IndexOf("<section id=\"glossary\"", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("</section>", StringComparison.Ordinal)];
        var terms = Regex.Matches(glossary!, @"^\| \[(\w+)\]\(([\w.]+)\.md#(\S+)\)", RegexOptions.Multiline)
            .Select(m => $"#m-{m.Groups[2]}{m.Groups[3]} {m.Groups[1]}").ToList();
        Assert.Equal(7, terms.Count);
        Assert.Equal(terms, Regex.Matches(section, "<tr><td><a href=\"([^\"]+)\">(\\w+)</a>").Select(m => $"{m.Groups[1]} {m.Groups[2]}"));
        Assert.Contains("<li><a href=\"#glossary\">Glossary</a></li>", html);
        Assert.Contains("- [Glossary](GLOSSARY.md)\n", DocumentationMarkdownEmitter.EmitIndex(docs, hasRequirements: false, hasGovernance: false));
    }

    [Fact]
    public void EmitGlossary_ReturnsNull_WhenNoModuleExportsATerm()
    {
        var docs = DocSystemBuilder.Build(ParseModules("module Demo\nprivate type Id: String\npure One(): Integer { return 1 }")).System;

        Assert.Null(DocumentationMarkdownEmitter.EmitGlossary(docs));
        Assert.DoesNotContain("GLOSSARY.md", DocumentationMarkdownEmitter.EmitIndex(docs, hasRequirements: false, hasGovernance: false));
    }

    // =========================================================================
    // EmitTagGovernance — repo-wide Tag Governance page
    // =========================================================================

    [Fact]
    public void EmitTagGovernance_ReturnsNull_WhenNoTags()
    {
        var modules = ParseModules("module Demo.Empty");
        Assert.Null(DocRender.TagGovernance(modules));
    }

    [Fact]
    public void EmitTagGovernance_RendersDeclarationApplicationAndPropagation()
    {
        var modules = ParseModules(
            "module Demo.Decl\ntag PII propagates",
            """
            module Demo.App
            import Demo.Decl

            shape Customer {
              @PII
              Name: String
            }
            """,
            """
            module Demo.Fns
            import Demo.Decl

            pure Scrub(x: @PII String): String { return x }
            """);

        var md = DocRender.TagGovernance(modules);
        Assert.NotNull(md);
        Assert.Contains("# Tag Governance", md);
        Assert.Contains("## @PII", md);
        Assert.Contains("**Declared in:**", md);
        Assert.Contains("- `Demo.Decl` — propagates", md);
        Assert.Contains("**Applied to:**", md);
        Assert.Contains("`Demo.App` — field `Customer` (`Name`)", md);
        Assert.Contains("`Demo.Fns` — param `Scrub` (`x`)", md);
        Assert.Contains("**Signatures with this propagating tag:**", md);
        Assert.Contains("- `Demo.Fns.Scrub`", md);
    }

    [Fact]
    public void EmitTagGovernance_RendersRedactionAndOrphanedTag()
    {
        var modules = ParseModules(
            "module Demo.Decl\ntag Secret propagates redacts",
            """
            module Demo.App

            shape Customer {
              @Secret
              @Undeclared
              Name: String
            }
            """);

        var md = DocRender.TagGovernance(modules);
        Assert.NotNull(md);
        Assert.Contains("`Demo.Decl` — propagates — redacts", md);
        Assert.Contains("## @Undeclared", md);
        Assert.Contains("_none_ — this tag is applied but not declared", md);
        Assert.Contains("**Signatures with this propagating tag:** _none_", md);
    }

    // =========================================================================
    // Fulfills tracker link substitution + unknown-tracker diagnostic
    // =========================================================================

    [Fact]
    public void Fulfills_WithConfiguredTracker_SubstitutesAsMarkdownLink()
    {
        var module = TrulicParser.Parse("""
            module Demo.Linked

            pure Work(): Integer
              fulfills("REQ-42")
            {
              return 0
            }
            """);
        var config = new TrulicProjectConfig(
            new Dictionary<string, string> { ["REQ"] = "https://example.com/req/{id}" },
            new Dictionary<string, ConfigSeverityOverride>());

        var md = DocRender.Markdown(module, config, out var diagnostics);

        Assert.Contains("[REQ-42](https://example.com/req/42)", md);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Fulfills_WithUnknownTrackerPrefix_EmitsFulfillsUnknownTrackerDiagnostic()
    {
        // `REQ-42` looks like a tracker ref (PREFIX-digits) but no
        // `REQ` entry exists in the configured trackers map; the
        // emitter must surface a warning so users discover the drift,
        // and still render the bare identifier in backticks.
        var module = TrulicParser.Parse("""
            module Demo.Missing

            pure Work(): Integer
              fulfills("REQ-42")
            {
              return 0
            }
            """);
        var config = new TrulicProjectConfig(
            new Dictionary<string, string> { ["JIRA"] = "https://example.com/jira/{id}" },
            new Dictionary<string, ConfigSeverityOverride>());

        var md = DocRender.Markdown(module, config, out var diagnostics);

        Assert.Contains("`REQ-42`", md);
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.FulfillsUnknownTracker, diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("'REQ-42'", diag.Message);
        Assert.Contains("'REQ'", diag.Message);
    }

    [Fact]
    public void Fulfills_WithFreeFormReference_DoesNotEmitDiagnostic()
    {
        // A non-tracker-shaped reference (no PREFIX-digits pattern) must
        // not trigger the unknown-tracker warning.
        var module = TrulicParser.Parse("""
            module Demo.FreeForm

            pure Work(): Integer
              fulfills("ad-hoc reason")
            {
              return 0
            }
            """);

        DocRender.Markdown(module, config: null, out var diagnostics);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void NeverBecause_WithFencePayload_CannotEscapeMermaidBlock()
    {
        // #503: a `because` string carrying a closing fence plus markdown must
        // not break out of the mermaid block in the rendered page. After
        // sanitization the whole page contains exactly one opening mermaid
        // fence and its matching closer — the label's newlines/backticks are
        // neutralized before interpolation.
        var md = EmitMarkdown("""
            module Test.Injection

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never Active => Draft because "x\n```\n# Injected heading\nSome injected body"
              }
            }
            """);

        // The sanitized label sits on one line inside the diagram.
        Assert.Contains("    Active -.->|\"never: x ''' # Injected heading Some injected body\"| Draft\n", md);
        // No stray fence: exactly one ``` pair for the single mermaid block.
        Assert.Equal(2, md.Split("```", StringSplitOptions.None).Length - 1);
        // The heading never lands at line start, so it cannot render as markdown.
        Assert.DoesNotContain("\n# Injected heading", md);
    }

    // =========================================================================
    // #210 — check labels render a stable anchor and the label name
    // =========================================================================

    [Fact]
    public void LabelledConstraint_RendersAnchorAndLabel()
    {
        var md = EmitMarkdown("""
            module Demo.Labels

            type Age: Integer
              check "at-least-18" value >= 18 rejects InvalidAge
            """);
        // The anchor id is the fragment without its leading `#`.
        Assert.Contains("<a id=\"/types/Age/check/at-least-18\"></a>`at-least-18`", md);
    }

    [Fact]
    public void UnlabelledConstraint_RendersOnlyTheDeclarationAnchor()
    {
        var md = EmitMarkdown("""
            module Demo.Labels

            type Age: Integer
              check value >= 18 rejects InvalidAge
            """);
        Assert.Equal(["/declarations/alias/416765"],
            System.Text.RegularExpressions.Regex.Matches(md, "<a id=\"([^\"]+)\"></a>").Select(m => m.Groups[1].Value));
        Assert.Contains("- `value >= 18` rejects `InvalidAge`", md);
    }

    // =========================================================================
    // #787 — EmitIndex: the output directory's front page (written as README.md)
    //
    // Pinned by stated properties rather than by a golden alone, per the
    // "state the property, keep a golden only where the property cannot be
    // stated" rule in AGENTS.md. The goldens at the end of this section pin
    // rendered shape — heading levels, blank lines, the exact marker
    // spellings — and nothing else; every contract that can fail with a
    // sentence does so above them.
    // =========================================================================

    private const string IndexAlpha = """
        module Alpha.First
        """;

    private const string IndexMid = """
        module Mid.Second

        rationale {
          The second module. A sentence that must not reach the index cell.
        }
        """;

    private const string IndexZed = """
        module Zed.Third

        rationale {
          The third module.
        }
        """;

    // `Alpha.First` is a proper prefix of this name.
    private const string IndexPrefix = """
        module Alpha.FirstExtra
        """;

    // Sorts before `Alpha.First` under OrdinalIgnoreCase and after it under
    // Ordinal, so the two comparers disagree on this set.
    private const string IndexLowercase = """
        module Alpha.aardvark
        """;

    [Fact]
    public void EmitIndex_ListsEveryModuleExactlyOnce()
    {
        // Counted by the whole link target, not by the bare name: `Alpha.First`
        // occurs inside `Alpha.FirstExtra`, so a name count reads four for the
        // shorter module and fails on correct output.
        var modules = ParseModules(IndexAlpha, IndexPrefix, IndexMid, IndexZed);
        var md = DocRender.Index(modules, false, false);

        foreach (var module in modules)
        {
            var token = $"]({module.Name}.md)";
            Assert.Equal(1, md.Split(token).Length - 1);
        }
    }

    [Fact]
    public void EmitIndex_SortsEntriesByName_EntriesBeforeSubgroups()
    {
        // Fed in reverse so a passing assertion cannot be explained by the
        // caller having sorted already. `Alpha.aardvark` is what separates
        // Ordinal from OrdinalIgnoreCase: the two comparers put it on
        // opposite sides of `Alpha.First`. The `Alpha` group comes after the
        // two entries at the root, because its heading would end their list.
        var md = DocRender.Index(
            ParseModules(IndexZed, IndexMid, IndexLowercase, IndexAlpha), false, false);

        var rows = md.Split('\n')
            .Where(l => l.StartsWith("- [`", StringComparison.Ordinal) || l.StartsWith('#'))
            .ToList();
        Assert.Equal(
            [
                "# Modules",
                "- [`Mid.Second`](Mid.Second.md) — The second module.",
                "- [`Zed.Third`](Zed.Third.md) — The third module.",
                "## `Alpha`",
                "- [`First`](Alpha.First.md)",
                "- [`aardvark`](Alpha.aardvark.md)",
            ],
            rows);
    }

    [Fact]
    public void EmitIndex_SplitsWhereASegmentHasTwoChildren_AndCollapsesOneChildChains()
    {
        // `Shop` has two children, so it is a heading; `Shop.Billing` has two
        // as well, so it is a heading one level down; `Shop.Catalog.Items` is
        // the only module under `Shop.Catalog`, so that chain is one entry.
        // `Solo.Deep.Chain` collapses all the way to an entry at the root.
        // `Shop.Billing` is also a module, so its own entry opens its group.
        var md = DocRender.Index(
            ParseModules(
                "module Shop.Billing.Refunds",
                "module Shop.Catalog.Items",
                "module Shop.Billing",
                "module Solo.Deep.Chain",
                "module Shop.Billing.Invoices"),
            false, false);

        var revisionLine = Assert.Single(md.Split('\n'), l => l.StartsWith("_Revision: source `", StringComparison.Ordinal));
        Assert.Equal(
            """
            # Modules

            Auto-generated by `trulic compile`. Each build replaces this folder whole, so do not edit or add files here.

            _Numeric model: `exact-rational-v1` (language reference §4.8)._

            - [`Solo.Deep.Chain`](Solo.Deep.Chain.md)

            ## `Shop`

            - [`Catalog.Items`](Shop.Catalog.Items.md)

            ### `Shop.Billing`

            - [`Shop.Billing`](Shop.Billing.md)
            - [`Invoices`](Shop.Billing.Invoices.md)
            - [`Refunds`](Shop.Billing.Refunds.md)

            """.ReplaceLineEndings("\n"),
            md.Replace(revisionLine + "\n\n", "", StringComparison.Ordinal));
    }

    [Fact]
    public void EmitIndex_HeadingsStopAtLevelSix()
    {
        // Markdown has six heading levels; a seventh `#` is a paragraph.
        var names = new[] { "A", "A.B", "A.B.C", "A.B.C.D", "A.B.C.D.E", "A.B.C.D.E.F" };
        var modules = names.SelectMany(n => new[] { $"module {n}.X", $"module {n}.Y" }).ToArray();
        var md = DocRender.Index(ParseModules(modules), false, false);

        var headings = md.Split('\n').Where(l => l.StartsWith('#')).ToList();
        Assert.Equal(
            [
                "# Modules",
                "## `A`",
                "### `A.B`",
                "#### `A.B.C`",
                "##### `A.B.C.D`",
                "###### `A.B.C.D.E`",
                "###### `A.B.C.D.E.F`",
            ],
            headings);
    }

    [Fact]
    public void EmitIndex_LinksTheFileNameThePerModuleEmitWrites()
    {
        var modules = ParseModules(IndexAlpha, IndexMid);
        var md = DocRender.Index(modules, false, false);

        foreach (var module in modules)
            Assert.Contains($"[`{module.Name}`]({module.Name}.md)", md, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_RendersEveryRowOnExactlyOneLine()
    {
        // A Markdown cell cannot hold a newline: a rationale spanning
        // paragraphs must still occupy one row, or the table ends early and
        // every module below it disappears from the page.
        var md = DocRender.Index(
            ParseModules("""
                module Multi.Paragraph

                rationale {
                  First line
                  continues here.

                  A second paragraph entirely.
                }
                """), false, false);

        var rows = md.Split('\n').Where(l => l.StartsWith("- [`", StringComparison.Ordinal)).ToList();
        var row = Assert.Single(rows);
        Assert.Equal("- [`Multi.Paragraph`](Multi.Paragraph.md) — First line continues here.", row);
    }

    [Fact]
    public void EmitIndex_ModuleWithoutRationale_IsItsLinkAlone()
    {
        var md = DocRender.Index(ParseModules(IndexAlpha), false, false);

        // No placeholder and no declaration count: the entry is the link (#1383).
        Assert.Equal("- [`Alpha.First`](Alpha.First.md)",
            Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal)));
    }

    [Fact]
    public void EmitIndex_TakesOnlyTheFirstSentenceOfTheRationale()
    {
        var md = DocRender.Index(ParseModules(IndexMid), false, false);

        Assert.Contains("— The second module.\n", md, StringComparison.Ordinal);
        Assert.DoesNotContain("must not reach", md, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_TerminatorFollowedByALowercaseWord_IsNotASentenceBoundary()
    {
        // "e.g." ends with a terminator and a space; the lookahead at the
        // following lowercase letter is what stops the cell at "The rule, e.g."
        // This is the half of the abbreviation case the rule gets right —
        // EmitIndex_TheSentenceRuleCutsUnlessTheFollowerIsLowercase has the other.
        var md = DocRender.Index(
            ParseModules("""
                module Abbrev.Case

                rationale {
                  The rule, e.g. the parser, holds. Dropped.
                }
                """), false, false);

        Assert.Contains("— The rule, e.g. the parser, holds.\n", md, StringComparison.Ordinal);
        Assert.DoesNotContain("Dropped", md, StringComparison.Ordinal);
    }

    [Theory]
    // An abbreviation whose next word is capitalized or numeric ends the cell.
    [InlineData("The rule follows U.S. GAAP for rounding. The ledger keeps cents.",
                "The rule follows U.S.")]
    [InlineData("Implements the rule from Fig. 2 of the spec. Nothing else.",
                "Implements the rule from Fig.")]
    // A terminator inside a closing delimiter has no space after it, so it
    // never cuts and the cell shows both sentences.
    [InlineData("Rounds half up (see ADR-0014.) The ledger must not lose a cent.",
                "Rounds half up (see ADR-0014.) The ledger must not lose a cent.")]
    public void EmitIndex_TheSentenceRuleCutsUnlessTheFollowerIsLowercase(string rationale, string expected)
    {
        // The rule's two documented limits, asserted rather than described.
        // Widening the lookahead into an abbreviation heuristic is a decision
        // this page does not make: the summary is the first sentence by a
        // stated rule, and these are the cases that rule does not reach.
        var md = DocRender.Index(
            ParseModules($$"""
                module Limit.Case

                rationale {
                  {{rationale}}
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal($"- [`Limit.Case`](Limit.Case.md) — {expected}", row);
    }

    [Theory]
    // The author's control for an abbreviation: GFM renders `\.` as a literal
    // `.`, so an escaped terminator is not a boundary.
    [InlineData(@"Rounds per U.S\. GAAP with banker's rounding. The ledger must not lose a cent.",
                @"Rounds per U.S\. GAAP with banker's rounding.")]
    [InlineData(@"Asks why\? Because. Dropped.",
                @"Asks why\? Because.")]
    [InlineData(@"Stops here\! Then. Dropped.",
                @"Stops here\! Then.")]
    // An escaped backslash leaves the terminator live.
    [InlineData(@"Ends at C:\\. Dropped.",
                @"Ends at C:\\.")]
    [InlineData(@"Asks C:\\? Dropped. Also dropped.",
                @"Asks C:\\?")]
    [InlineData(@"Stops C:\\! Dropped. Also dropped.",
                @"Stops C:\\!")]
    public void EmitIndex_AnEscapedTerminator_IsNotASentenceBoundary(string rationale, string expected)
    {
        var md = DocRender.Index(
            ParseModules($$"""
                module Escape.Case

                rationale {
                  {{rationale}}
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal($"- [`Escape.Case`](Escape.Case.md) — {expected}", row);
    }

    [Fact]
    public void EmitIndex_ACutIsRefusedInsideALink_BecauseItWouldDropTheTarget()
    {
        // The one inline construct a cut damages rather than blemishes.
        // Measured through cmark-gfm: the truncated prefix renders
        // `Rounding follows [ISO 80000-1.` — the URL is gone, not merely
        // shown literally.
        var md = DocRender.Index(
            ParseModules("""
                module Link.Cut

                rationale {
                  Rounding follows [ISO 80000-1. Part 2](https://example.com) here. Dropped.
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal(
            "- [`Link.Cut`](Link.Cut.md) — Rounding follows [ISO 80000-1. Part 2](https://example.com) here.",
            row);
    }

    [Theory]
    // Every row holds a link that GFM renders with its href, and every row
    // fails a different half of the bracket rule. Each wrong answer cuts
    // inside the link and drops the target.
    //
    // The nested `[`: reading the FIRST `]` as the close finds `.` after it.
    [InlineData("Rounding follows [ISO [80000-1]. Annex B](https://example.com) here. Dropped.",
                "Rounding follows [ISO [80000-1]. Annex B](https://example.com) here.")]
    // An unclosed `[` BEFORE the link: abandoning the search on it, instead of
    // going on to the next `[`, never reaches the link.
    [InlineData("Note [0, n) and see [the spec. Part B](https://example.com) here. Dropped.",
                "Note [0, n) and see [the spec. Part B](https://example.com) here.")]
    // An escaped `\]` in the link text: counting it closes the search early.
    [InlineData(@"See [the spec \] Annex. Part B](https://example.com) for detail. Dropped.",
                @"See [the spec \] Annex. Part B](https://example.com) for detail.")]
    // An escaped `\[` AFTER the boundary: counting it leaves the depth above
    // zero at the true close, and the boundary precedes the second `[` that
    // would otherwise find the link.
    [InlineData(@"See [the spec. Part \[B](https://example.com) for detail. Dropped.",
                @"See [the spec. Part \[B](https://example.com) for detail.")]
    // An escaped `\[` BEFORE the link opens nothing, so the search goes on to
    // the real `[` and finds the boundary inside its link (#943).
    [InlineData(@"See \[a and [b. c](url) here. Dropped.",
                @"See \[a and [b. c](url) here.")]
    public void EmitIndex_ACutInsideALink_IsRefusedHoweverTheBracketsAreWritten(
        string rationale, string expected)
    {
        var md = DocRender.Index(
            ParseModules($$"""
                module Link.Brackets

                rationale {
                  {{rationale}}
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal($"- [`Link.Brackets`](Link.Brackets.md) — {expected}", row);
    }

    [Theory]
    // Delimiters that pair only ACROSS the boundary. Suppressing the cut for
    // these is what put a whole paragraph in the summary cell; two of them
    // (`*`, `` ` ``) do build a real construct in GFM, and cutting it costs a
    // stray literal character and no information — measured, see the limit
    // test below.
    [InlineData("The cap is max_size for every caller. Then min_size also.",
                "The cap is max_size for every caller.")]
    [InlineData("Compute a*b first. Then c*d also.", "Compute a*b first.")]
    [InlineData("Costs 5` per unit. Then 3` more.", "Costs 5` per unit.")]
    [InlineData("The range is [0, n) here. Then see [the docs].", "The range is [0, n) here.")]
    // An escaped `\[` opens nothing, so it must not borrow the `]` of the real
    // link after the boundary and make the boundary read as inside a link.
    [InlineData(@"See \[a. Then [b](https://example.com) here.", @"See \[a.")]
    // An escaped `\[` with no link anywhere: there is nothing to protect (#943).
    [InlineData(@"Plain \[a. A second sentence follows here.", @"Plain \[a.")]
    public void EmitIndex_DelimitersPairingAcrossTheBoundary_DoNotSuppressTheCut(
        string rationale, string expected)
    {
        var md = DocRender.Index(
            ParseModules($$"""
                module Cross.Sentence

                rationale {
                  {{rationale}}
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal($"- [`Cross.Sentence`](Cross.Sentence.md) — {expected}", row);
    }

    [Theory]
    // The accepted cost of protecting only the link. A cut inside a code span
    // or an emphasis run leaves a stray delimiter, which cmark-gfm renders
    // literally: `The ledger key is `Account.` and `The rule is *mandatory.`
    // Nothing is lost. Predicting these needs CommonMark's flanking and
    // run-length rules, and approximating them is what suppressed the cuts
    // above.
    [InlineData("The ledger key is `Account. Currency` and never else. Dropped.",
                "The ledger key is `Account.")]
    [InlineData("The rule is *mandatory. Always* for every caller. Dropped.",
                "The rule is *mandatory.")]
    public void EmitIndex_ACutMayLeaveAStrayDelimiter_AKnownLimit(string rationale, string expected)
    {
        var md = DocRender.Index(
            ParseModules($$"""
                module Stray.Delimiter

                rationale {
                  {{rationale}}
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal($"- [`Stray.Delimiter`](Stray.Delimiter.md) — {expected}", row);
    }

    [Theory]
    // An UNPAIRED delimiter is ordinary prose, not an open construct. Reading
    // it as one latches the state and the cell holds the whole rationale, so
    // the summary silently stops being a summary.
    [InlineData("The cap is max_size for every caller. Dropped.", "The cap is max_size for every caller.")]
    [InlineData("Compute a*b first. Dropped.", "Compute a*b first.")]
    [InlineData("The range is [0, n) here. Dropped.", "The range is [0, n) here.")]
    [InlineData("Costs 5` per unit. Dropped.", "Costs 5` per unit.")]
    public void EmitIndex_AnUnpairedDelimiter_DoesNotSwallowTheWholeRationale(
        string rationale, string expected)
    {
        var md = DocRender.Index(
            ParseModules($$"""
                module Unpaired.Delimiter

                rationale {
                  {{rationale}}
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal($"- [`Unpaired.Delimiter`](Unpaired.Delimiter.md) — {expected}", row);
    }

    [Fact]
    public void EmitIndex_ATrackerReferenceInTheFirstSentence_IsLinked()
    {
        // The reference is substituted and the cut still lands correctly.
        //
        // This does NOT discriminate the ORDER of the two. Now that only the
        // link is protected, an injected `[PREFIX-id](url)` can never span a
        // boundary — neither half holds a terminator followed by a space — so
        // substituting first would give the same cell. The emitter still cuts
        // first, because a boundary is a fact about what the author wrote,
        // but no fixture can tell; claiming otherwise in a name is what this
        // rename removes.
        var config = TrulicProjectConfig.Empty with
        {
            Trackers = new Dictionary<string, string> { ["ISSUE"] = "https://example.com/my_project/{id}" },
        };
        var md = DocRender.Index(
            ParseModules("module Tracker.Underscore\n\nrationale {\n  Closes ISSUE-407 today. Dropped.\n}"),
            false, false, moduleBadges: null, config: config);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal(
            "- [`Tracker.Underscore`](Tracker.Underscore.md) — Closes [ISSUE-407](https://example.com/my_project/407) today.",
            row);
    }

    [Fact]
    public void ATransitionsBlockWithOnlyAVerify_StillRendersTheClaim()
    {
        // No arrows and no never claim, so there is no diagram to draw —
        // but the block still owns a claim the module rollup folds into the
        // index badge. Skipping the whole section here would badge a claim
        // with no page to explain it, which is the disagreement one tier up.
        var md = DocRender.Markdown(ParseModules("""
            module Transitions.VerifyOnly

            union DocStatus {
              Draft
              Done
            }

            shape Doc {
              State: DocStatus

              transitions on State {
                verify "lifecycle" {
                  Finish(Doc.Start) is { State: DocStatus.Done }
                }
              }

              example Start {
                State: DocStatus.Draft
              }
            }
            """)[0]);

        Assert.Contains("**Verified transitions:**", md, StringComparison.Ordinal);
        Assert.Contains("- **lifecycle**", md, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_DeclaredButEmptyRationale_IsNotReportedAsAbsent()
    {
        // The same distinction the Status column makes. The page renders a
        // Rationale section for this module, because the block is there; a
        // summary that left the entry bare would read as no block at all.
        var md = DocRender.Index(
            ParseModules("module Empty.Rationale\n\nrationale {\n}"), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal("- [`Empty.Rationale`](Empty.Rationale.md) — _empty rationale_", row);
    }

    [Fact]
    public void EmitIndex_AppliesTrackerLinkSubstitution_AsThePageDoes()
    {
        // The page substitutes trackers in the rationale body. An index that
        // does not renders the same text as bare prose, so one artifact links
        // an issue and its neighbour does not.
        var config = TrulicProjectConfig.Empty with
        {
            Trackers = new Dictionary<string, string> { ["ISSUE"] = "https://example.com/issues/{id}" },
        };
        var md = DocRender.Index(
            ParseModules("module Tracker.Index\n\nrationale {\n  Closes ISSUE-407 for the index.\n}"),
            false, false, moduleBadges: null, config: config);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal(
            "- [`Tracker.Index`](Tracker.Index.md) — Closes [ISSUE-407](https://example.com/issues/407) for the index.",
            row);
    }

    [Fact]
    public void EmitIndex_LongFirstSentence_RendersWholeWithNoCapAndNoEllipsis()
    {
        // The summary is uncapped. A committed module already renders a
        // 400-character cell, and every property below the row-equality level
        // survives a cap because no other fixture is long enough to hit one.
        var md = DocRender.Index(
            ParseModules("""
                module Long.Sentence

                rationale {
                  This module states one long reason that runs well past any
                  plausible truncation point, so a cap or an ellipsis anywhere
                  in the summary path renders a shorter cell than this one and
                  fails the equality below. A second sentence the index must
                  not carry.
                }
                """), false, false);

        var row = Assert.Single(md.Split('\n'), l => l.StartsWith("- [`", StringComparison.Ordinal));
        Assert.Equal(
            "- [`Long.Sentence`](Long.Sentence.md) — This module states one long reason that "
            + "runs well past any plausible truncation point, so a cap or an ellipsis anywhere "
            + "in the summary path renders a shorter cell than this one and fails the equality "
            + "below.",
            row);
    }

    [Fact]
    public void EmitIndex_RationaleWithNoSentenceTerminator_ShowsTheWholeText()
    {
        // Fails towards showing more: there is no boundary to cut at, and a
        // length cap would invent one.
        var md = DocRender.Index(
            ParseModules("""
                module No.Terminator

                rationale {
                  A rationale with no terminating punctuation at all
                }
                """), false, false);

        Assert.Contains("— A rationale with no terminating punctuation at all\n", md, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_PipeInRationale_ReachesTheEntryUnescaped()
    {
        // An entry is a list item, not a table cell, so a pipe splits nothing
        // and an escape would show the author a backslash they never wrote.
        var md = DocRender.Index(
            ParseModules(
                "module Pipe.Hazard\n\nrationale {\n  Folds A | B into one outcome.\n}",
                "module Pipe.Escaped\n\nrationale {\n  Folds A \\| B into one outcome.\n}"),
            false, false);

        var rows = md.Split('\n').Where(l => l.StartsWith("- [`", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            [
                @"- [`Escaped`](Pipe.Escaped.md) — Folds A \| B into one outcome.",
                "- [`Hazard`](Pipe.Hazard.md) — Folds A | B into one outcome.",
            ],
            rows);
    }

    [Fact]
    public void AuthoredBackslashesReachThePageUnchanged()
    {
        // The emitter escapes the pipe and nothing else. Authored prose is
        // Markdown (#196) and a rationale body reaches the page raw, so
        // escaping the backslash renders one the author never wrote:
        // `\*literal\*` is the author's own escaping for two asterisks, and
        // doubling it shows a backslash instead. Inside a code span the
        // backslash is literal, so the same doubling changes the Trulic
        // expression on display.
        var md = DocRender.Markdown(ParseModules("""
            module Escape.Authored

            error PathError {
              Empty
            }

            pure Path(p: String): String
              check p != "\\"
                rejects PathError.Empty
                because "a bare \\ is not a path, nor is \\*literal\\*"
            {
              return p

              verify "windows path" {
                ("C:\\dir") == "C:\\dir"
              }
            }
            """)[0]);

        // Code spans carry the Trulic literal exactly as authored.
        Assert.Contains(@"`""C:\\dir""`", md, StringComparison.Ordinal);
        Assert.Contains(@"`p != ""\\""`", md, StringComparison.Ordinal);

        // Prose keeps the author's own escaping rather than doubling it.
        Assert.Contains(@"— a bare \ is not a path, nor is \*literal\*", md, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\*literal", md, StringComparison.Ordinal);
    }

    /// <summary>Authored prose is Markdown, so only a table cell escapes its pipe. A value outside code is text, so the
    /// pipe in it is escaped as the other Markdown characters are.</summary>
    [Fact]
    public void AnAuthoredPipe_IsEscapedInATableCell_AndNotInProse()
    {
        var page = DocRender.Markdown(ParseModules("""
            module Escape.Pipes

            error Fault { Bad }

            /// Shape a | b, `a | b`.
            shape Pair {
              /// Field a | b, `a | b`.
              Text: String
            }

            pure Join(a: String): String
              check a != "x" rejects Fault.Bad because "check a | b, `a | b`"
            {
              return a

              verify "joins" {
                ("a|b") == "a|b"
                ("x") rejects Fault.Bad
              }
            }

            union Door {
              Closed
              Open

              transitions {
                init Closed
                /// Note a | b, `a | b`.
                Unlock: Closed => Open
                never Open => Closed because "never a | b"

                verify "unlock" { Unlock(Closed) == Open }
              }
            }
            """)[0]);

        // Only the last line is a table row.
        Assert.Equal(
            [
                "- `a != \"x\"` rejects `Fault.Bad` — check a | b, `a | b`",
                @"  - `""a|b""` == ""a\|b""",
                "- **Unlock** — Note a | b, `a | b`.",
                "- `Open` never reaches `Closed` by one arrow — never a | b",
                "Shape a | b, `a | b`.",
                @"| `Text` | `String` | Field a \| b, `a \| b`. |",
            ],
            page.Split('\n').Where(line => Regex.IsMatch(line, @"a ?\\?\| ?b")));
    }

    [Fact]
    public void EmitIndex_ModuleWithAClaimAndNoOutcome_IsNotReportedAsClaimingNothing()
    {
        // Absent from the map means the module declares no claim. Mapped to
        // NoResult means it declares one and verification never answered — an
        // emit failure, say. Rendering the second as `_[no claims]_` states
        // something false about the source, which is #407 one altitude up.
        var md = DocRender.Index(
            ParseModules(IndexAlpha, IndexMid), false, false,
            new Dictionary<string, DocModuleBadge> { ["Mid.Second"] = DocModuleBadge.NoResult });

        Assert.Contains("- [`Mid.Second`](Mid.Second.md) _[no result]_ — The second module.\n", md, StringComparison.Ordinal);
        Assert.Contains("- [`Alpha.First`](Alpha.First.md) _[no claims]_\n", md, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_WithoutStatusMap_RendersNoBadge()
    {
        // #407 at the index altitude: a build that runs no claims has no
        // status to report, so no entry carries a badge.
        var md = DocRender.Index(ParseModules(IndexMid), false, false, moduleBadges: null);

        Assert.DoesNotContain("_[", md, StringComparison.Ordinal);
        Assert.Contains("- [`Mid.Second`](Mid.Second.md) — The second module.\n", md, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_WithStatusMap_RendersTheBadgeAndMarksModulesWithNoClaims()
    {
        var status = new Dictionary<string, DocModuleBadge> { ["Mid.Second"] = DocModuleBadge.Refused };
        var md = DocRender.Index(
            ParseModules(IndexAlpha, IndexMid), false, false, status);

        Assert.Contains("- [`Mid.Second`](Mid.Second.md) _[refused]_ — The second module.\n", md, StringComparison.Ordinal);
        // Absent from the map means no claims — a statement distinct from all
        // four outcomes, and never collapsed into "verified".
        Assert.Contains("- [`Alpha.First`](Alpha.First.md) _[no claims]_\n", md, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EmitIndex_LinksEachDerivedViewExactlyWhenTheRunWritesIt(bool requirements, bool governance)
    {
        var md = DocRender.Index(
            ParseModules(IndexMid), requirements, governance);

        Assert.Equal(requirements, md.Contains("REQUIREMENTS.md", StringComparison.Ordinal));
        Assert.Equal(governance, md.Contains("GOVERNANCE.md", StringComparison.Ordinal));
        // Neither written means no section at all, matching EmitRequirements
        // returning null rather than rendering an empty page.
        Assert.Equal(requirements || governance, md.Contains("## Derived views", StringComparison.Ordinal));
    }

    /// <summary>A repository can commit its pages, so a build between two releases does not write its version there.</summary>
    [Theory]
    [InlineData("0.5.0", "0.5.0")]
    [InlineData("0.5.0-rc.1", "0.5.0-rc.1")]
    [InlineData("0.5.0-alpha.0.12", "development build")]
    public void EmitIndex_NamesARelease(string toolchain, string shown)
    {
        var system = DocSystemBuilder.Build(ParseModules(IndexAlpha)).System;
        var page = DocumentationMarkdownEmitter.EmitIndex(system with { Revision = system.Revision! with { Toolchain = toolchain } }, hasRequirements: false, hasGovernance: false);
        Assert.EndsWith($"· toolchain `{shown}`._", page.Split('\n').Single(line => line.StartsWith("_Revision:", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void EmitIndex_MatchesGolden()
    {
        // What only this golden pins, over the properties above: the blank
        // lines around each heading and list, the badge's place in an entry,
        // and the single trailing newline.
        var md = DocRender.Index(
            ParseModules(IndexAlpha, IndexMid, IndexZed, IndexLowercase),
            hasRequirements: true,
            hasGovernance: true,
            moduleBadges: new Dictionary<string, DocModuleBadge>
            {
                ["Mid.Second"] = DocModuleBadge.Verified,
                ["Zed.Third"] = DocModuleBadge.Refused,
            });

        GoldenFile.AssertMatches(
            Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots", "docs-index.md"),
            md,
            "Index page rendering drift — a heading, marker, banner line, or entry format changed.");
    }
}
