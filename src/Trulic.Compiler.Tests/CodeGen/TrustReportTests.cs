using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The trust report (#1047) and the extern justification it quotes (#1046):
/// what a module's claims rest on, in the Markdown page and in docs.json.
/// </summary>
public class TrustReportTests
{
    private const string Host = """
        extern module Test.Host impl "Host.impl.cs"

        public extern Stamp(text: String): String
          because "the host appends a fixed | suffix"

        public extern Raw(text: String): String
        """;

    private const string Domain = """
        module Test.Domain

        import Test.Host

        pure Signed(text: String): String
          rejects ExternFault
          verify "signs" {
            ("a") == "a!"
          }
        {
          return Stamp(text);
        }

        pure Unsigned(text: String): String
          rejects ExternFault
          verify "passes through" {
            ("a") == "a"
          }
        {
          return Raw(text);
        }

        pure Both(text: String): String
          rejects ExternFault
          verify "signs the raw text" {
            ("a") == "a!"
          }
        {
          return Signed(Raw(text));
        }

        pure Plain(n: Integer): Integer
          verify "identity" {
            (1) == 1
          }
        {
          return n;
        }

        contextual IsLate(deadline: Instant): Boolean
          using [Moment]
          verify "against the run's clock" {
            ("2000-01-01T00:00:00Z") == true
          }
          verify "named moment" {
            ("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z") == false
          }
          verify "positional moment" {
            ("2026-03-01T00:00:00Z", "2026-03-01T00:00:00Z") == false
          }
          verify "one row of two defaults" {
            ("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z") == false
            ("2000-01-01T00:00:00Z") == true
          }
        {
          return Moment > deadline;
        }
        """;

    private static readonly IReadOnlyList<ModuleTrustEntry> BuildEntries =
    [
        new("Test.Domain", new TrustEntry(TrustKind.SampledEquivalence, "Plain", "ReturnValue n→0 #1", "equivalent here")),
        new("Test.Domain", new TrustEntry(TrustKind.Sampled, "Plain", "never negative", "held on 200 sampled case(s)")),
        new("Test.Domain", new TrustEntry(TrustKind.Refused, "IsLate", "monotone", "Z3 refused")),
        new("Test.Other", new TrustEntry(TrustKind.Refused, "Elsewhere", "not this module", null)),
    ];

    private static List<ModuleDecl> Modules() => [TrulicParser.Parse(Host), TrulicParser.Parse(Domain)];

    [Fact]
    public void For_ListsEachKind_InReportOrder_ThenByDeclarationAndSubject()
    {
        var modules = Modules();

        var entries = TrustReport.For(modules[1], modules, ExternTaintAnalyzer.Analyze(modules), BuildEntries);

        Assert.Equal(
            [
                // One entry per extern reached, through a helper too.
                new TrustEntry(TrustKind.ExternReached, "Both", "Test.Host.Raw", null),
                new TrustEntry(TrustKind.ExternReached, "Both", "Test.Host.Stamp", "the host appends a fixed | suffix"),
                new TrustEntry(TrustKind.ExternReached, "Signed", "Test.Host.Stamp", "the host appends a fixed | suffix"),
                new TrustEntry(TrustKind.ExternReached, "Unsigned", "Test.Host.Raw", null),
                new TrustEntry(TrustKind.Refused, "IsLate", "monotone", "Z3 refused"),
                new TrustEntry(TrustKind.Sampled, "Plain", "never negative", "held on 200 sampled case(s)"),
                new TrustEntry(TrustKind.ContextualDefault, "IsLate", "against the run's clock", "a row observes the canonical Moment default"),
                new TrustEntry(TrustKind.ContextualDefault, "IsLate", "one row of two defaults", "a row observes the canonical Moment default"),
                new TrustEntry(TrustKind.SampledEquivalence, "Plain", "ReturnValue n→0 #1", "equivalent here"),
            ],
            entries);
    }

    [Fact]
    public void AModuleThatReachesNoExtern_AndHasNoBuildEntries_HasNone()
    {
        var modules = Modules();

        Assert.Empty(TrustReport.For(modules[0], modules, ExternTaintAnalyzer.Analyze(modules), buildEntries: null));
    }

    [Fact]
    public void ContextualDefaults_UseExactTypedCapabilitySlots_NotParameterLabelSpelling()
    {
        var module = TrulicParser.Parse("""
            module Test.ContextualDefaults

            contextual At(moment: Integer): Instant using [Moment]
              verify "positional default" {
                (1) == "2026-01-01T00:00:00Z"
              }
              verify "label collision defaults" {
                (moment: 1) == "2026-01-01T00:00:00Z"
              }
              verify "explicit capability" {
                (moment: 1, Moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              verify "explicit reordered" {
                (Moment: "2026-01-01T00:00:00Z", moment: 1) == "2026-01-01T00:00:00Z"
              }
            { return Moment; }
            """);

        var entries = TrustReport.For(module, [module], ExternTaintAnalyzer.Analyze([module]), buildEntries: null);

        Assert.Equal(
            [
                new TrustEntry(TrustKind.ContextualDefault, "At", "label collision defaults",
                    "a row observes the canonical Moment default"),
                new TrustEntry(TrustKind.ContextualDefault, "At", "positional default",
                    "a row observes the canonical Moment default"),
            ],
            entries);
    }

    /// <summary>
    /// A subject application past a row's leading inputs observes the
    /// canonical default of each capability it leaves out, as the leading
    /// inputs do; the capability it passes is no default. A zero-parameter
    /// function's <c>it()</c> is one application, not also a bare <c>it</c>.
    /// </summary>
    [Fact]
    public void ContextualDefaults_CountTheCapabilitiesASubjectApplicationLeavesOut()
    {
        var module = TrulicParser.Parse("""
            module Test.SubjectDefaults

            contextual Two(n: Integer): Instant using [Moment, CauseId]
              verify "leaves both out" {
                (1, "2026-01-01T00:00:00Z", "00000000-0000-0000-0000-000000000001") == it(1)
              }
              verify "leaves one out" {
                (1, "2026-01-01T00:00:00Z", "00000000-0000-0000-0000-000000000001") == it(1, "2026-01-01T00:00:00Z")
              }
              verify "passes both" {
                (1, "2026-01-01T00:00:00Z", "00000000-0000-0000-0000-000000000001") == it(1, "2026-01-01T00:00:00Z", "00000000-0000-0000-0000-000000000001")
              }
            { return Moment; }

            contextual Now(): Instant using [Moment]
              verify "passes it" {
                ("2026-01-01T00:00:00Z") == it("2026-01-01T00:00:00Z")
              }
              verify "bare" {
                ("2026-01-01T00:00:00Z") == it
              }
            { return Moment; }
            """);

        var entries = TrustReport.For(module, [module], ExternTaintAnalyzer.Analyze([module]), buildEntries: null);

        Assert.Equal(
            [
                new TrustEntry(TrustKind.ContextualDefault, "Now", "bare", "a row observes the canonical Moment default"),
                new TrustEntry(TrustKind.ContextualDefault, "Two", "leaves both out",
                    "a row observes the canonical CauseId, Moment default"),
                new TrustEntry(TrustKind.ContextualDefault, "Two", "leaves one out",
                    "a row observes the canonical CauseId default"),
            ],
            entries);
    }

    [Fact]
    public void TheMarkdownPage_EndsWithTheTrustSection()
    {
        var modules = Modules();

        var markdown = DocRender.Markdown(
            modules[1], config: null, out _, allModules: modules, buildTrust: BuildEntries);

        var section = markdown[markdown.IndexOf("## Trust\n", StringComparison.Ordinal)..];
        Assert.Equal(
            """
            ## Trust

            | Kind | Declaration | Rests on | Reason |
            |------|-------------|----------|--------|
            | extern reached | `Both` | `Test.Host.Raw` | _none stated_ |
            | extern reached | `Both` | `Test.Host.Stamp` | the host appends a fixed \| suffix |
            | extern reached | `Signed` | `Test.Host.Stamp` | the host appends a fixed \| suffix |
            | extern reached | `Unsigned` | `Test.Host.Raw` | _none stated_ |
            | refused | `IsLate` | `monotone` | Z3 refused |
            | sampled | `Plain` | `never negative` | held on 200 sampled case(s) |
            | contextual default | `IsLate` | `against the run's clock` | a row observes the canonical Moment default |
            | contextual default | `IsLate` | `one row of two defaults` | a row observes the canonical Moment default |
            | sampled equivalence | `Plain` | `ReturnValue n→0 #1` | equivalent here |


            """.ReplaceLineEndings("\n"),
            section);
    }

    [Fact]
    public void AnExternPage_QuotesItsJustification_AndSaysItHasNoTrustEntries()
    {
        var modules = Modules();

        var markdown = DocRender.Markdown(
            modules[0], config: null, out _, allModules: modules);

        Assert.Equal(
            """
            # Extern module: Test.Host

            _Implemented by: `Host.impl.cs`_

            **Used by (imports):** [Test.Domain](Test.Domain.md)

            ## Functions

            <a id="/declarations/function/5374616d70"></a>

            ### `public extern Stamp`(text: `String`): `String`

            **Trusted because:** the host appends a fixed | suffix

            **Rejects:** `ExternFault`

            **Used by:** [Test.Domain](Test.Domain.md)

            **Called by Trulic functions:** [Test.Domain.Signed](Test.Domain.md#/declarations/function/5369676e6564)

            <a id="/declarations/function/526177"></a>

            ### `public extern Raw`(text: `String`): `String`

            **Rejects:** `ExternFault`

            **Used by:** [Test.Domain](Test.Domain.md)

            **Called by Trulic functions:** [Test.Domain.Both](Test.Domain.md#/declarations/function/426f7468), [Test.Domain.Unsigned](Test.Domain.md#/declarations/function/556e7369676e6564)

            ## Trust

            No trust entries.


            """.ReplaceLineEndings("\n"),
            markdown);
    }

    [Fact]
    public void AnExternPage_WithABlankBecause_QuotesNoJustification()
    {
        List<ModuleDecl> modules =
        [
            TrulicParser.Parse("""
                extern module Test.Blank impl "Blank.impl.cs"
                public extern Raw(text: String): String
                  because "   "
                """),
        ];

        var markdown = DocRender.Markdown(
            modules[0], config: null, out _, allModules: modules);

        Assert.Equal(
            """
            # Extern module: Test.Blank

            _Implemented by: `Blank.impl.cs`_

            ## Functions

            <a id="/declarations/function/526177"></a>

            ### `public extern Raw`(text: `String`): `String`

            **Rejects:** `ExternFault`

            ## Trust

            No trust entries.


            """.ReplaceLineEndings("\n"),
            markdown);
    }

    [Fact]
    public void DocsJson_LeavesOutABlankBecause()
    {
        List<ModuleDecl> modules =
        [
            TrulicParser.Parse("""
                extern module Test.Blank impl "Blank.impl.cs"
                public extern Raw(text: String): String
                  because "   "
                """),
        ];

        var json = DocRender.Json(modules, SemanticAnalyzer.Analyze(modules), buildTrust: null);

        using var doc = JsonDocument.Parse(json);
        var function = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.False(function.TryGetProperty("because", out _));
    }

    [Fact]
    public void DocsJson_CarriesTheTrustList_TheBecause_AndTheObligations()
    {
        var modules = Modules();

        var json = DocRender.Json(modules, SemanticAnalyzer.Analyze(modules), buildTrust: BuildEntries);

        using var doc = JsonDocument.Parse(json);
        var host = doc.RootElement.GetProperty("modules")[0];
        var domain = doc.RootElement.GetProperty("modules")[1];
        Assert.Equal("[]", host.GetProperty("trust").GetRawText());
        Assert.Equal(
            "\"the host appends a fixed | suffix\"",
            host.GetProperty("functions")[0].GetProperty("because").GetRawText());
        Assert.False(host.GetProperty("functions")[1].TryGetProperty("because", out _));
        Assert.False(host.GetProperty("functions")[0].TryGetProperty("obligations", out _));
        Assert.Equal(
            """
            {
                        "summary": "",
                        "happyPaths": 1,
                        "requiredHappyPaths": 1,
                        "rejections": [],
                        "missing": []
                      }
            """.ReplaceLineEndings("\n"),
            domain.GetProperty("functions")[3].GetProperty("obligations").GetRawText().ReplaceLineEndings("\n"));
        Assert.Equal(
            """
            [
                    {
                      "kind": "externReached",
                      "declaration": "Both",
                      "subject": "Test.Host.Raw"
                    },
                    {
                      "kind": "externReached",
                      "declaration": "Both",
                      "subject": "Test.Host.Stamp",
                      "reason": "the host appends a fixed | suffix"
                    },
                    {
                      "kind": "externReached",
                      "declaration": "Signed",
                      "subject": "Test.Host.Stamp",
                      "reason": "the host appends a fixed | suffix"
                    },
                    {
                      "kind": "externReached",
                      "declaration": "Unsigned",
                      "subject": "Test.Host.Raw"
                    },
                    {
                      "kind": "refused",
                      "declaration": "IsLate",
                      "subject": "monotone",
                      "reason": "Z3 refused"
                    },
                    {
                      "kind": "sampled",
                      "declaration": "Plain",
                      "subject": "never negative",
                      "reason": "held on 200 sampled case(s)"
                    },
                    {
                      "kind": "contextualDefault",
                      "declaration": "IsLate",
                      "subject": "against the run's clock",
                      "reason": "a row observes the canonical Moment default"
                    },
                    {
                      "kind": "contextualDefault",
                      "declaration": "IsLate",
                      "subject": "one row of two defaults",
                      "reason": "a row observes the canonical Moment default"
                    },
                    {
                      "kind": "sampledEquivalence",
                      "declaration": "Plain",
                      "subject": "ReturnValue n→0 #1",
                      "reason": "equivalent here"
                    }
                  ]
            """.ReplaceLineEndings("\n"),
            domain.GetProperty("trust").GetRawText().ReplaceLineEndings("\n"));
    }
}
