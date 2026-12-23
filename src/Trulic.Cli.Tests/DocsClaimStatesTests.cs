using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Trulic.Cli.Build;
using Trulic.Compiler.Config;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// One claim in each of the nine results a page can show (#1392), written
/// through <see cref="DocsOutput.Write"/> as <c>trulic compile</c> writes
/// them. The committed <c>docs/generated</c> holds only verified and proven
/// claims, because a failed claim stops the build, so this run takes the
/// real modules and analysis and sets each claim's rows to the state it
/// shows. A build that runs no claims writes every claim as not run.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsClaimStatesTests : IDisposable
{
    private const string Module = "Test.Docs.States";

    private const string Source = """
        module Test.Docs.States

        tag Secret propagates redacts

        pure Same(n: Integer): Integer
        {
          return n

          verify "verified rows" { (1) == 1 }
          verify "failed rows" { (2) == 2 }
          verify "refused rows" { (3) == 3 }
          verify "unverified rows" { (4) == 4 }
          verify "rows with no result" { (5) == 5 }
          verify "proven claim" forall (n) { (n) == n }
          verify "sampled claim" forall (n) where n > 1 { (n) == n }
          verify "skipped claim" forall (n) where n > 0 { (n) == n }
        }

        pure Differs(key: @Secret String, label: String): Boolean
        {
          return key != label

          /// Author prose (_[proven]_) is no badge.
          verify "keys" { (key: "sk-live-1", label: "[redacted]") == true }
        }
        """;

    /// <summary>Each claim of <c>Same</c> and the badge its result prints.</summary>
    private static readonly (string Claim, string Badge, string Kind)[] Expected =
    [
        ("verified rows", "verified", "verified"),
        ("failed rows", "failed", "failed"),
        ("refused rows", "refused", "refused"),
        ("unverified rows", "unverified", "unverified"),
        ("rows with no result", "no result", "noResult"),
        ("proven claim", "proven", "proven"),
        ("sampled claim", "sampled(40)", "sampled"),
        ("skipped claim", "skipped: rows failed", "skipped"),
    ];

    /// <summary>The badge class the HTML page gives each result kind.</summary>
    private static readonly Dictionary<string, string> BadgeClasses = new(StringComparer.Ordinal)
    {
        ["verified"] = "verified",
        ["failed"] = "failed",
        ["refused"] = "refused",
        ["unverified"] = "unverified",
        ["noResult"] = "no-result",
        ["proven"] = "proven",
        ["sampled"] = "sampled",
        ["skipped"] = "skipped",
    };

    private readonly string _root;

    public DocsClaimStatesTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-claim-states-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "source":"embedded","formats": ["markdown", "html", "json"] } }""");
        File.WriteAllText(Path.Combine(_root, "States.trulic"), Source);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void EachClaimResult_PrintsItsBadge_InMarkdownHtmlAndJson()
    {
        var (system, run) = Run();
        var written = DocsOutput.Write(system, StatesOf(run), verified: true, evidence: null, CancellationToken.None);
        Assert.True(written.Replaced);
        Assert.Equal(0, written.Errors);

        var markdown = Read(Module + ".md");
        foreach (var (claim, badge, _) in Expected)
            Assert.Equal(1, Count(markdown, $"**{claim}** _[{badge}]_"));
        const int concreteRows = 6;
        Assert.Equal(Expected.Length + 1 + concreteRows, Count(markdown, " _["));
        Assert.Equal(1, Count(markdown, "  - Assumption evidence: assumptions of the proven claim"));

        var html = Read("index.html");
        foreach (var (claim, badge, kind) in Expected)
            Assert.Equal(1, Count(html, $"<strong>{claim}</strong> <span class=\"badge {BadgeClasses[kind]}\">{System.Net.WebUtility.HtmlEncode(badge)}</span>"));
        // The module's badge is its worst claim: a dot in the sidebar and a badge on the index.
        Assert.Equal(1, Count(html, $"<li><a href=\"#m-{Module}\"><span class=\"status failed\" role=\"img\" aria-label=\"failed\" title=\"failed\"></span>{Module}</a></li>"));
        Assert.Equal(1, Count(html, "</a> <span class=\"badge failed\">failed</span>"));
        // Only the result the build recorded is a badge: the one proven claim, not the prose on the rows of `Differs`.
        Assert.Equal(1, Count(html, "class=\"badge proven\""));
        Assert.Equal(1, Count(html, "<em>[proven]</em>"));
        Assert.Equal(Expected.Length + 2 + concreteRows, Count(html, "class=\"badge "));

        // The whole page and the whole HTML section of the module: what the
        // counts above leave out, such as a badge's place on its line.
        GoldenFile.AssertMatches(Snapshot("claim-states.md"), markdown,
            "The page of one claim in each result changed.");
        var section = html[html.IndexOf($"<section id=\"m-{Module}\"", StringComparison.Ordinal)..];
        GoldenFile.AssertMatches(Snapshot("claim-states.html"), section[..(section.IndexOf("</section>\n<section id=", StringComparison.Ordinal) + "</section>".Length)],
            "The HTML section of one claim in each result changed.");

        var json = JsonNode.Parse(Read("docs.json"))!;
        var same = Function(json, "Same");
        var results = same["verifications"]!.AsArray().Concat(same["forallClaims"]!.AsArray())
            .ToDictionary(claim => claim!["name"]!.GetValue<string>(), claim => claim!["result"]!);
        Assert.Equal(Expected.Length, results.Count);
        foreach (var (claim, _, kind) in Expected)
            Assert.Equal(kind, results[claim]["kind"]!.GetValue<string>());
        Assert.Equal(Expected.Take(5).Select(e => e.Kind), same["verifications"]!.AsArray()
            .Select(block => block!["assertions"]![0]!["example"]!["result"]!["kind"]!.GetValue<string>()));
        Assert.Equal(40, results["sampled claim"]["cases"]!.GetValue<int>());
        Assert.Equal("assumptions of the proven claim", results["proven claim"]["assumptions"]!.GetValue<string>());
        // A case that carries no payload holds its kind alone.
        foreach (var (claim, _, kind) in Expected.Where(e => e.Kind is not ("sampled" or "proven")))
            Assert.Equal(["kind"], results[claim].AsObject().Select(p => p.Key));

        AssertConformsToSchema(json);
    }

    [Fact]
    public void ABuildThatRunsNoClaims_PrintsEachClaimAsNotRun()
    {
        var (system, run) = Run();
        var written = DocsOutput.Write(system, run, verified: false, evidence: null, CancellationToken.None);
        Assert.True(written.Replaced);

        var markdown = Read(Module + ".md");
        foreach (var (claim, _, _) in Expected)
            Assert.Equal(1, Count(markdown, $"- **{claim}** _[not run]_"));
        Assert.Equal(1, Count(markdown, "- **keys** — Author prose (_[proven]_) is no badge. _[not run]_"));
        Assert.Equal(Expected.Length + 1, Count(markdown, " _["));

        var json = JsonNode.Parse(Read("docs.json"))!;
        var claims = json["modules"]!.AsArray().SelectMany(m => m!["functions"]!.AsArray())
            .SelectMany(f => f!["verifications"]!.AsArray().Concat(f["forallClaims"]?.AsArray() ?? []))
            .ToList();
        Assert.Equal(Expected.Length + 1, claims.Count);
        Assert.All(claims, claim => Assert.Equal("""{"kind":"notRun"}""", claim!["result"]!.ToJsonString()));
        AssertConformsToSchema(json);
    }

    [Fact]
    public void AValue_IsShownOrRedacted_AndTheAuthoredMarkerIsShown()
    {
        var (system, run) = Run();
        DocsOutput.Write(system, StatesOf(run), verified: true, evidence: null, CancellationToken.None);

        var json = JsonNode.Parse(Read("docs.json"))!;
        var inputs = Function(json, "Differs")["verifications"]![0]!["assertions"]![0]!["inputs"]!.AsArray();
        Assert.Equal(
            """[{"path":"key","value":{"kind":"redacted"}},{"path":"label","value":{"kind":"shown","text":"\"[redacted]\"","type":"String"}}]""",
            inputs.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        var markdown = Read(Module + ".md");
        Assert.Equal(1, Count(markdown, "`(key: [redacted], label: \"[redacted]\")` == [redacted]"));
        foreach (var page in new[] { markdown, Read("docs.json"), Read("index.html") })
            Assert.DoesNotContain("sk-live-1", page, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoWritesOfOneTree_GiveTheSameBytes()
    {
        var (system, run) = Run();
        var states = StatesOf(run);
        DocsOutput.Write(system, states, verified: true, evidence: null, CancellationToken.None);
        var first = Snapshot();
        DocsOutput.Write(system, states, verified: true, evidence: null, CancellationToken.None);
        Assert.Equal(first, Snapshot());
    }

    private (TrulicRoot System, VerifyRun Run) Run()
    {
        var system = TrulicRoot.Find(_root) ?? throw new InvalidOperationException("no trulic.json");
        var run = VerifyRunner.RunFiles(system.Sources, config: system.Config, configDirectory: system.Directory);
        Assert.False(run.HasFailures, string.Join("\n",
            run.Diagnostics.Select(d => $"{d.Code} {d.Severity}: {d.Message}")
                .Concat(run.Results.Where(r => r.State != VerificationState.Verified).Select(r => $"{r.EntryName} {r.State}: {r.Message}"))));
        return (system, run);
    }

    /// <summary>
    /// The run with each claim of <c>Same</c> in the state its name says.
    /// The no-result block and the skipped claim keep no row; the skipped
    /// claim is filed as the run files one after a failed row.
    /// </summary>
    private static VerifyRun StatesOf(VerifyRun run)
    {
        var target = Module + ".Same";
        var module = run.Modules.Single();
        var function = module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single(f => f.Name == "Same");
        var verify = function.VerifyBlocks.ToDictionary(
            block => block.Name!, block => block.Assertions.Select(a => (a.Location.Line, a.Location.Column)).ToHashSet());
        var forall = function.ForallBlocks.ToDictionary(block => block.Name!, block => (block.Location.Line, block.Location.Column));

        bool In(VerificationResult row, string block) =>
            verify.TryGetValue(block, out var rows) ? rows.Contains((row.Line, row.Column)) : forall[block] == (row.Line, row.Column);

        var results = new List<VerificationResult>();
        foreach (var row in run.Results)
        {
            if (row.TargetFunction != target) { results.Add(row); continue; }
            if (In(row, "rows with no result") || In(row, "skipped claim")) continue;
            results.Add(
                In(row, "failed rows") ? row with { State = VerificationState.Failed }
                : In(row, "refused rows") ? row with { State = VerificationState.Refused }
                : In(row, "unverified rows") ? row with { State = VerificationState.Unverified }
                : In(row, "proven claim") ? row with
                {
                    State = VerificationState.Verified,
                    SampledCases = null,
                    Message = "assumptions of the proven claim",
                    ProofEvidence = new ProofEvidenceReport(ProofEvidenceAvailability.Unavailable, []),
                }
                : In(row, "sampled claim") ? new VerificationResult(row.EntryName, row.SourceFile, row.Line, row.Column,
                    VerificationState.Verified, TargetFunction: target, SampledCases: 40, ClaimKind: ClaimKind.Forall)
                : row with { State = VerificationState.Verified });
        }
        var skipped = forall["skipped claim"];
        return run with
        {
            Results = results,
            SkippedClaims = [new SkippedClaim("forall_skipped", target, ClaimKind.Forall, "States.trulic", skipped.Line, skipped.Column)],
        };
    }

    private static string Snapshot(string name) =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Cli.Tests", "Snapshots", name);

    private string Read(string name) => File.ReadAllText(Path.Combine(_root, "docs", "generated", name));

    private Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(Path.Combine(_root, "docs", "generated"))
            .ToDictionary(path => Path.GetFileName(path), path => File.ReadAllText(path), StringComparer.Ordinal);

    private static JsonNode Function(JsonNode json, string name) =>
        json["modules"]!.AsArray().Single()!["functions"]!.AsArray().Single(f => f!["name"]!.GetValue<string>() == name)!;

    private static void AssertConformsToSchema(JsonNode json)
    {
        var schema = Json.Schema.JsonSchema.FromFile(Path.Combine(GoldenFile.RepoRoot(), "docs/spec/doc-artifact.schema.json"));
        var result = schema.Evaluate(json, new Json.Schema.EvaluationOptions { OutputFormat = Json.Schema.OutputFormat.List });
        Assert.True(result.IsValid, string.Join("\n", (result.Details ?? []).Where(d => d.Errors is not null)
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))));
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
