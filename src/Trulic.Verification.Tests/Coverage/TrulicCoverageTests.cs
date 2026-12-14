using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Testing;
using Trulic.Verification.Coverage;
using Xunit;
using CallExit = Trulic.Runtime.Internal.Verification.CallExit;

namespace Trulic.Verification.Tests.Coverage;

/// <summary>
/// Source-level coverage: pins the join between the runtime branch path
/// (recorded per verify row) and the emission-time branch table. The
/// partial-coverage fixture is the alignment test — if the emitter's branch
/// ids and the table ever drifted, hits would land on the wrong arms and the
/// exact per-line assertions here would fail.
/// </summary>
public class TrulicCoverageTests : IDisposable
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
    public void FallbackPayloadComplexity_IsCountedOnceAndReported(bool facts, bool nested, bool secondArrow)
    {
        var value = nested ? "if (other) { 1 } else { 0 }" : "0";
        var header = facts ? "Event { Set e {" : "Go(flag: Boolean, other: Boolean) {";
        var guard = facts ? "e.Flag" : "flag";
        value = facts ? value.Replace("other", "true", StringComparison.Ordinal) : value;
        var source = $$"""
            module Test.FallbackMetrics
            error E { Bad(Amount: Integer) }
            union Event { Set(Flag: Boolean, Other: Boolean) }
            union State {
              Idle
              Ready
              transitions {
                init Idle
                {{header}}
                  {{(facts ? "_" : "Idle")}} => Ready when {{guard}}
                  {{(secondArrow ? (facts ? "_ => Ready when e.Other" : "Idle => Ready when other") : "")}}
                  {{(facts ? "_ => Idle" : "otherwise rejects E.Bad(" + value + ")")}}
                {{(facts ? "} }" : "}")}}
              }
            }
            """;
        var (config, errors) = Compiler.Config.TrulicProjectConfigLoader.Parse("{\"complexity\":{\"max\":2}}", "trulic.json");
        Assert.Empty(errors);
        var module = Compiler.Syntax.TrulicParser.Parse(source);
        if (facts)
        {
            // Fact fallback syntax is refused; exercise the shared AST field without inventing language syntax.
            var state = module.Declarations.OfType<Compiler.Ast.UnionDecl>().Single(u => u.Name == "State");
            var block = state.Transitions!;
            var group = block.Handles.Single();
            var fact = group.Facts.Single() with { OtherwiseRejects = Compiler.Syntax.TrulicParser.ParseExpression("E.Bad(" + value + ")") };
            module = module with { Declarations = module.Declarations.Select(d => ReferenceEquals(d, state)
                ? state with { Transitions = block with { Handles = [group with { Facts = [fact] }] } } : d).ToArray() };
        }
        var baseline = facts ? secondArrow ? 5 : 3 : secondArrow ? 4 : 2;
        config = config with { Complexity = new Compiler.Config.ComplexityConfig(baseline) };
        var analysis = Compiler.Analysis.SemanticAnalyzer.Analyze([module], config);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var expected = baseline + (nested ? 1 : 0);
        var target = "Test.FallbackMetrics.State." + (facts ? "handles:Event" : "Go");
        Assert.Equal(new[] { (target, expected) }, analysis.Modules.SelectMany(m => Compiler.Analysis.DocOutcomeOwners.Of(m, Compiler.Analysis.ModuleAnalysis.Build(m, analysis.Modules))).Select(o => (o.Target, o.Cc)));
        var findings = analysis.Diagnostics.Where(d => d.Code == "TRULIC3023").ToArray();
        Assert.Equal(nested ? 1 : 0, findings.Length);
        if (nested)
            Assert.Equal($"{(facts ? "Fact group" : "Transition")} '{target}' has cyclomatic complexity {expected}, above the configured maximum of {baseline}.", findings[0].Message);
        var coverage = TrulicCoverage.Compute(analysis.Modules, [Path.Combine(_dir, "Fallback.trulic")],
            Array.Empty<VerificationResult>(), new Dictionary<string, IReadOnlyList<Compiler.Lowering.EmittedBranchSite>>(), semantic: analysis);
        Assert.Equal(new int?[] { expected }, coverage.Select(o => o.CyclomaticComplexity));
        var rendered = CoberturaExporter.ToCoberturaXml(coverage, _dir);
        var expectedLines = (facts ? new[] { 10, 12 } : new[] { 10 }).Concat(secondArrow ? new[] { 11 } : []).Order().ToArray();
        var expectedXml = $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="0" branch-rate="1" lines-covered="0" lines-valid="{{expectedLines.Length}}" branches-covered="0" branches-valid="0" complexity="{{expected}}" version="trulic" timestamp="0">
              <sources>
                <source>{{new System.Xml.Linq.XText(_dir)}}</source>
              </sources>
              <packages>
                <package name="Test.FallbackMetrics" line-rate="0" branch-rate="1" complexity="{{expected}}">
                  <classes>
                    <class name="{{target}}" filename="Fallback.trulic" line-rate="0" branch-rate="1" complexity="{{expected}}">
                      <methods />
                      <lines>
            {{string.Join("\n", expectedLines.Select(line => $"            <line number=\"{line}\" hits=\"0\" branch=\"false\" />"))}}
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """;
        Assert.Equal(expectedXml.ReplaceLineEndings("\n"), rendered.ReplaceLineEndings("\n"));
        var xml = System.Xml.Linq.XDocument.Parse(rendered);
        Assert.Equal(new[] { expected, expected, expected }, xml.Root!.DescendantsAndSelf().Where(e => e.Attribute("complexity") is not null).Select(e => (int)e.Attribute("complexity")!));
        using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json(analysis.Modules, analysis));
        Assert.Equal(new[] { expected }, json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray().Select(o => o.GetProperty("cc").GetInt32()));
    }

    [Fact]
    public void CoberturaDeclinesUnavailableSourceComplexity()
    {
        var owner = new FunctionCoverage("Test.Unknown", "Test", "unknown.trulic", []);
        var error = Assert.Throws<InvalidOperationException>(() => CoberturaExporter.ToCoberturaXml([owner], _dir));
        Assert.Equal("Source complexity is unavailable for 'Test.Unknown'.", error.Message);
        var empty = System.Xml.Linq.XDocument.Parse(CoberturaExporter.ToCoberturaXml([], _dir));
        Assert.Equal("0", empty.Root!.Attribute("complexity")!.Value);
        Assert.Empty(empty.Descendants("class"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DecoratedArrow_UsesItsLocalOwnerLocation(bool imported, bool ownClauses)
    {
        const string state = "union Status { Open\n Closed\n transitions { Go: Open => Closed } }\n";
        var clauses = ownClauses ? "Go(n: Integer)\n check n > 0 rejects Fault.Bad" : "";
        var rows = ownClauses
            ? "Go(Item { State: Status.Open }, 1) is { State: Status.Closed }\nGo(Item { State: Status.Open }, 0) rejects Fault.Bad"
            : "Go(Item { State: Status.Open }) is { State: Status.Closed }";
        var ownerSource = "module Test.DecoratedOwner\n" + (imported ? "import Test.DecoratedState { Status }\n" : state) + $$"""
            error Fault { Bad }
            shape Item {
              State: Status
              transitions on State {
                {{clauses}}
                verify "rows" { {{rows}} }
              }
            }
            """;
        var ownerPath = Path.Combine(_dir, "DecoratedOwner.trulic");
        File.WriteAllText(ownerPath, ownerSource);
        var paths = new List<string> { ownerPath };
        if (imported)
        {
            var statePath = Path.Combine(_dir, "DecoratedState.trulic");
            File.WriteAllText(statePath, "module Test.DecoratedState\n" + state);
            paths.Add(statePath);
        }
        var run = VerifyRunner.RunFiles(paths);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var owner = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == "Test.DecoratedOwner.Item.Go");
        var declaration = run.Modules.Single(module => module.Name == "Test.DecoratedOwner").Declarations.OfType<Compiler.Ast.ShapeDecl>().Single();
        // The run holds the module as written: the block names `Go` only where it adds clauses to it.
        var entry = declaration.Transitions!.Entries.SingleOrDefault(entry => entry.Name == "Go");
        Assert.Equal(ownClauses, entry is not null);
        var site = Assert.Single(run.BranchTables[owner.Target], site => site.Kind == Compiler.Lowering.BranchSiteKind.Arrow);
        Assert.Equal(ownClauses ? entry!.Location : declaration.Transitions.Location, site.Location);
        Assert.All(site.Outcomes, outcome => Assert.True(outcome.End is not { } end || end.Line > outcome.Location.Line
            || end.Line == outcome.Location.Line && end.Column >= outcome.Location.Column));
        Assert.Equal(ownerPath, owner.SourceFile);
        Assert.All(owner.Lines, line => Assert.True(line.Line >= declaration.Transitions.Location.Line));
        Assert.Equal(ownClauses ? 3 : 1, owner.Outcomes.Count());
        Assert.Equal(ownClauses ? 3 : 1, owner.Outcomes.Count(outcome => outcome.MeetsObligation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransitionProof_KeepsNestedDecisionAndLeafTruthSeparate(bool check)
    {
        const string condition = "if (n > 0) { false } else { true }";
        var arrow = check ? "Open => Paid\n check " + condition + " rejects Fault.Bad"
            : "Open => Paid when " + condition + "\n Open => Open";
        var run = RunSource("NestedTransition.trulic", $$"""
            module Test.NestedTransition
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Pay(n: Integer) { {{arrow}} }
                verify "nonpositive" forall (state, n) where n <= 0 {
                  Pay(state, n) == Paid
                }
              }
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(check ? 5 : 6, owner.Outcomes.Count());
        Assert.All(owner.Outcomes, outcome => Assert.True(outcome.Key.Column > 0));
        Assert.Equal(new[] { "Arrow/0", check ? "Check/1" : "Guard/1", "If/0" },
            owner.Outcomes.Where(o => o.Evidence == CoverageEvidence.ByProofOnly)
                .Select(o => o.Key.Kind + "/" + o.Key.OutcomeId).OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(2, owner.UnmetObligations().Count());
    }

    [Fact]
    public void AValueEnteringATypeCase_OwesItsArrow()
    {
        var run = RunSource("PayloadOwner.trulic", """
            module Test.PayloadOwner
            shape Card { Amount: Integer }
            union State(Card) {
              Empty
              transitions {
                Put(c: Card): Empty => c
              }
            }
            pure Seed(): Integer verify "row" { () == 0 } { return 0; }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var owner = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == "Test.PayloadOwner.State.Put");
        Assert.True(Assert.Single(owner.Outcomes).RequiresEvidence);
        Assert.Single(OutcomeObligationRule.Check(run.Modules, [owner]));
    }

    [Theory]
    [InlineData(VerificationState.Verified, 1, "Paid", CoverageEvidence.ByExample, 2, CallExit.Returned)]
    [InlineData(VerificationState.Failed, 1, "Open", CoverageEvidence.ByExample, 0, CallExit.Returned)]
    [InlineData(VerificationState.Unverified, long.MaxValue, "Paid", CoverageEvidence.None, 0, CallExit.Threw)]
    [InlineData(VerificationState.Verified, 0, "Fault.Bad", CoverageEvidence.ByExample, 2, CallExit.Rejected)]
    public void TransitionEvidence_MapsEveryExecutedState(VerificationState state, long input, string expected,
        CoverageEvidence evidence, int obliged, CallExit exit)
    {
        var run = RunSource("TransitionEvidence.trulic", $$"""
            module Test.TransitionEvidence
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Pay(n: Integer) {
                  Open => Paid when n * n > 0
                  otherwise rejects Fault.Bad
                }
                verify "row" { Pay(Open, {{input}}) {{(input == 0 ? "rejects " : "== ")}}{{expected}} }
              }
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(state, Assert.Single(run.Results, RowOutcomes.Ran).State);
        var call = Assert.Single(Assert.Single(run.Results, RowOutcomes.Ran).Calls!, call => call.Function == "Test.TransitionEvidence.Status.Pay");
        Assert.Equal(exit, call.Exit);
        Assert.Equal(2, call.Arguments.Count);
        Assert.True(call.BodyEntered);
        Assert.True(call.LastLine > 0);
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(4, owner.Outcomes.Count());
        Assert.Equal(state == VerificationState.Unverified ? 4 : 2, owner.Outcomes.Count(o => o.Evidence == evidence));
        Assert.Equal(obliged, owner.Outcomes.Count(o => o.MeetsObligation));
        Assert.Equal(1, owner.RowsThatRanBody);
        if (state == VerificationState.Unverified)
            Assert.Equal(1, Assert.Single(owner.Lines, l => l.UnverifiedHits > 0).UnverifiedHits);
    }

    public static IEnumerable<object[]> TransitionOwnerCases =>
        from kind in new[] { "union", "shape", "entity", "whole", "creation" }
        from op in new[] { "&&", "||" }
        from full in new[] { false, true }
        select new object[] { kind, op, full };

    [Theory]
    [MemberData(nameof(TransitionOwnerCases))]
    public void TransitionOwnerGrid_ObligesEachEvaluatedOutcome(string kind, string op, bool full)
    {
        var record = kind is "shape" or "entity" or "whole";
        var state = record ? "Item { State: Status.Open }" : "Open";
        var arrow = kind == "creation" ? "init" : kind == "whole" ? "_" : "Open";
        var target = kind == "whole" ? "with { State: Status.Paid }" : "Paid";
        var call = kind == "creation" ? "" : state + ", ";
        var expected = record ? "is { State: Status.Paid }" : "== Paid";
        var rows = $"Pay({call}false, false) rejects Fault.Bad\nPay({call}true, true) {expected}\n"
            + (full ? $"Pay({call}true, false) {(op == "&&" ? "rejects Fault.Bad" : expected)}\nPay({call}false, true) {(op == "&&" ? "rejects Fault.Bad" : expected)}\n" : "");
        var transition = $$"""
            transitions {{(record && kind != "whole" ? "on State" : "")}} {
              Pay(a: Boolean, b: Boolean) {
                {{arrow}} => {{target}} when a {{op}} b
                otherwise rejects Fault.Bad
              }
              verify "rows" { {{rows}} }
            }
            """;
        var declaration = record
            ? "union Status { Open\n Paid }\n" + (kind == "entity" ? "entity" : "shape") + " Item { "
                + (kind == "entity" ? "Id: Integer\n" : "") + "State: Status\n" + transition + "}"
            : "union Status { Open\n Paid\n" + transition + "}";
        if (kind == "entity") declaration = declaration.Replace("Item { State:", "Item { Id: 1, State:", StringComparison.Ordinal);
        var source = "module Test.OwnerGrid\nerror Fault { Bad }\n" + declaration;
        var run = RunSource("OwnerGrid.trulic", source);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(full ? 4 : 2, run.Results.Count(r => RowOutcomes.Ran(r) && r.State == VerificationState.Verified));
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(6, owner.Outcomes.Count());
        Assert.Equal(full ? 6 : 5, owner.Outcomes.Count(o => o.MeetsObligation));
        var missing = OutcomeObligationRule.Check(run.Modules, [owner]);
        Assert.Equal(full ? 0 : 1, missing.Count);
        Assert.All(missing, finding => Assert.Equal(Compiler.Lowering.BranchSiteKind.Guard, finding.Key!.Value.Kind));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransitionProof_CreditsOnlyItsWhereDomain(bool warm)
    {
        const string source = """
            module Test.TransitionProof
            union Status {
              Open
              Paid
              transitions {
                Pay(amount: Integer) {
                  Open => Paid when amount >= 10
                  Open => Paid when amount > 0
                  Open => Open
                }
                verify "high" forall (state, amount) where amount >= 10 {
                  Pay(state, amount) == Paid
                }
              }
            }
            """;
        var path = Path.Combine(_dir, "TransitionProof.trulic");
        File.WriteAllText(path, source);
        if (warm) VerifyRunner.RunFiles([path], cacheRoot: _dir);
        var run = VerifyRunner.RunFiles([path], cacheRoot: _dir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(7, owner.Outcomes.Count());
        Assert.Equal(2, owner.Outcomes.Count(o => o.Evidence == CoverageEvidence.ByProofOnly));
        Assert.Equal(5, owner.Outcomes.Count(o => o.Evidence == CoverageEvidence.None));
        Assert.Equal(1, owner.Outcomes.Count(o => !o.RequiresEvidence));
        Assert.Equal(4, owner.UnmetObligations().Count());
    }

    [Fact]
    public void FactGroup_ReportsEveryArm_AndProjectIdsStayUnique()
    {
        var run = RunSource("FactOwners.trulic", """
            module Test.FactOwners
            error Fault { Bad }
            union Event { Set(Value: Integer) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                Toggle: Open => Paid
                Event {
                  Set e {
                    _ => Paid when e.Value > 0 && e.Value < 10
                    _ => Open
                  }
                }
                verify "facts" {
                  [Event.Set(1)] == Paid
                  [Event.Set(0)] == Open
                  [Event.Set(10)] == Open
                }
              }
            }
            pure Pick(b: Boolean): Integer
              verify "both" { (true) == 1
                (false) == 0 }
            { return if (b) { 1 } else { 0 }; }
            type Positive: Integer
              check value > 0 rejects Fault.Bad
              verify "alias" { (1) == 1
                (0) rejects Fault.Bad }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var owners = TrulicCoverage.Compute(run);
        Assert.Equal(new[] { "Test.FactOwners.Pick", "check:Test.FactOwners.Positive", "Test.FactOwners.Status.Toggle", "Test.FactOwners.Status.handles:Event" }, owners.Select(o => o.Target));
        Assert.Equal(new[] { 2, 2, 1, 6 }, owners.Select(o => o.Outcomes.Count()));
        Assert.Equal(new[] { 2, 2, 0, 6 }, owners.Select(o => o.Outcomes.Count(x => x.MeetsObligation)));
        var ids = run.BranchTables.Values.SelectMany(s => s).Select(s => s.BranchId).ToList();
        Assert.Equal(6, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json(run.Modules, run.Analysis!,
            ownerFigures: owners.ToDictionary(owner => owner.Target,
                owner => new Compiler.Docs.DocOwnerFigures(owner.Lines.Count, owner.Outcomes.Count()))));
        var figures = json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners");
        Assert.Equal(new[] { 2, 2, 1, 4 }, figures.EnumerateArray().Select(o => o.GetProperty("cc").GetInt32()));
        Assert.Equal(new int?[] { 2, 2, 1, 4 }, owners.Select(owner => owner.CyclomaticComplexity));
        var xml = System.Xml.Linq.XDocument.Parse(CoberturaExporter.ToCoberturaXml(owners, _dir));
        Assert.Equal(9, (int)xml.Root!.Attribute("complexity")!);
        Assert.Equal(new[] { 9 }, xml.Descendants("package").Select(package => (int)package.Attribute("complexity")!));
        Assert.Equal(new[] { 2, 1, 4, 2 }, xml.Descendants("class").Select(owner => (int)owner.Attribute("complexity")!));
        var evidence = DocEvidenceEntries.From(run, null);
        Assert.Equal(9, evidence.Modules["Test.FactOwners"].Cc);
        Assert.Equal(9, evidence.Total().Cc);
        Assert.Equal(owners.Select(owner => owner.CyclomaticComplexity), owners.Select(owner => (int?)evidence.Owners[owner.Target].Cc));

        Assert.Equal(new[] { 2, 2, 1, 6 }, figures.EnumerateArray().Select(o => o.GetProperty("outcomes").GetInt32()));
        Assert.Equal(new[] { 1, 1, 1, 2 }, figures.EnumerateArray().Select(o => o.GetProperty("lines").GetInt32()));
    }

    public static IEnumerable<object[]> ScalarHeadComplexityCells()
    {
        foreach (var head in new[] { "String", "Name" })
        foreach (var position in new[] { "imported", "with", "guard", "check", "otherwise" })
            yield return [head, position];
    }

    /// <summary>
    /// A match closed by an all-binding scalar head adds no decision, wherever the
    /// match sits: the docs, the evidence and coverage count the closed match as the
    /// plain read it replaces, and the branch table keeps only the closing arm.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalarHeadComplexityCells))]
    public void ScalarHeadClosedMatch_AddsNoComplexityInAnyOwner(string head, string position)
    {
        int Owned(string value, out VerifyRun run, out string target)
        {
            var dir = Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).FullName;
            var files = new List<string>();
            void Write(string name, string text)
            {
                files.Add(Path.Combine(dir, name));
                File.WriteAllText(files[^1], text.ReplaceLineEndings("\n"));
            }
            if (position == "imported")
            {
                Write("Names.trulic", "module Lib.Names\n\ntype Name: String\n");
                Write("Use.trulic", $$"""
                    module Test.Use
                    import Lib.Names { Name }

                    pure F(s: Name): Integer verify "length" { ("abc") == 3 } { return {{value}}; }
                    """);
                target = "Test.Use.F";
            }
            else
            {
                var arrow = position switch
                {
                    "with" => $"Draft => Done with {{ Ready: {value} }}",
                    "guard" => $"Draft => Done when {value} > 0\n      otherwise rejects Fault.Bad(0)",
                    "check" => $"Draft => Done\n      check {value} > 0 rejects Fault.Bad(0)",
                    _ => $"Draft => Done when s.Length > 0\n      otherwise rejects Fault.Bad({value})",
                };
                Write("Job.trulic", $$"""
                    module Test.Job
                    error Fault { Bad(Code: Integer) }
                    type Name: String
                    union St {
                      Draft
                      Done
                    }
                    shape Job {
                      Status: St
                      Ready: Integer
                      transitions on Status {
                        Finish(s: Name) {
                          {{arrow}}
                        }
                      }
                    }
                    """);
                target = "Test.Job.Job.Finish";
            }
            run = VerifyRunner.RunFiles(files);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code is not ("TRULIC3001" or "TRULIC3005"));
            var owned = target;
            var coverage = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == owned);
            using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json(run.Modules, run.Analysis!));
            var documented = json.RootElement.GetProperty("modules").EnumerateArray()
                .SelectMany(module => module.GetProperty("outcomeOwners").EnumerateArray())
                .Single(owner => owner.GetProperty("target").GetString() == owned).GetProperty("cc").GetInt32();
            var evidence = DocEvidenceEntries.From(run, null).Owners[owned].Cc;
            Assert.Equal((coverage.CyclomaticComplexity, coverage.CyclomaticComplexity), ((int?)documented, (int?)evidence));
            return coverage.CyclomaticComplexity!.Value;
        }

        var plain = Owned("s.Length", out _, out _);
        var closed = Owned($"match s {{ {head} {{ Length: n }} => n, _ => 0 }}", out var run, out var target);
        Assert.Single(run.Diagnostics, d => d.Code == Compiler.Diagnostics.DiagnosticCodes.UnreachableMatchArm);
        Assert.Equal(plain, closed);
        Assert.Equal([0], run.BranchTables[target].Where(site => site.Kind == Compiler.Lowering.BranchSiteKind.Match)
            .SelectMany(site => site.Outcomes).Select(outcome => outcome.OutcomeId));
    }

    /// <summary>
    /// A table row after the closing row is no outcome in any owner that reads
    /// the source tree: the complexity ceiling (TRULIC3023 at a maximum of 2),
    /// the docs, the evidence and coverage count the dead `(_)` table as the
    /// two-row table it runs as, and Cobertura leaves no line uncovered.
    /// </summary>
    [Theory]
    [InlineData("\n    (_) => 99")]
    [InlineData("")]
    public void DeadTableRow_AddsNoComplexityInAnyOwner(string deadRow)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).FullName;
        var file = Path.Combine(dir, "Table.trulic");
        File.WriteAllText(file, $$"""
            module Test.DeadRow

            pure Pick(b: Boolean): Integer
              verify "both" {
                (true) == 7
                (false) == 8
              }
            {
              return table (b) {
                (true) => 7
                (false) => 8{{deadRow}}
              };
            }
            """.ReplaceLineEndings("\n"));
        var config = Compiler.Config.TrulicProjectConfig.Empty with { Complexity = new Compiler.Config.ComplexityConfig(2) };

        var run = VerifyRunner.RunFiles([file], config: config);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == Compiler.Diagnostics.DiagnosticCodes.ComplexityCeilingExceeded);
        Assert.Equal(deadRow.Length == 0 ? 0 : 1,
            run.Diagnostics.Count(d => d.Code == Compiler.Diagnostics.DiagnosticCodes.UnreachableTableRow));
        var coverage = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == "Test.DeadRow.Pick");
        using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json(run.Modules, run.Analysis!));
        var documented = json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray()
            .Single(owner => owner.GetProperty("target").GetString() == "Test.DeadRow.Pick").GetProperty("cc").GetInt32();
        var evidence = DocEvidenceEntries.From(run, null).Owners["Test.DeadRow.Pick"].Cc;
        Assert.Equal((2, 2, 2), (coverage.CyclomaticComplexity, (int?)documented, (int?)evidence));
        var xml = System.Xml.Linq.XDocument.Parse(CoberturaExporter.ToCoberturaXml([coverage], dir));
        Assert.All(xml.Descendants("line"), line => Assert.True((int)line.Attribute("hits")! > 0, line.ToString()));
    }

    /// <summary>
    /// A match arm the emitter drops after a Boolean pair or a numeric cover is
    /// no outcome, no line and no complexity: no TRULIC3022, Cobertura leaves
    /// no line uncovered, and the ceiling (TRULIC3023 at a maximum of 2), the
    /// docs, the evidence and coverage count the match as the two arms it runs.
    /// The typing of each subject, not its written arms alone, closes these matches.
    /// </summary>
    [Theory]
    [InlineData("Boolean", "true => 7\n    false => 8", "(true) == 7\n    (false) == 8", "\n    _ => 99")]
    [InlineData("Boolean", "true => 7\n    false => 8", "(true) == 7\n    (false) == 8", "")]
    [InlineData("Integer", ">= 0 => 7\n    < 0 => 8", "(1) == 7\n    (-1) == 8", "\n    _ => 99")]
    [InlineData("Integer", ">= 0 => 7\n    < 0 => 8", "(1) == 7\n    (-1) == 8", "")]
    public void DeadMatchArm_IsNoOutcomeNoLineAndNoComplexity(string subject, string arms, string rows, string deadArm)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).FullName;
        var file = Path.Combine(dir, "Match.trulic");
        File.WriteAllText(file, $$"""
            module Test.DeadArm

            pure Pick(b: {{subject}}): Integer
              verify "both" {
                {{rows}}
              }
            {
              return match b {
                {{arms}}{{deadArm}}
              };
            }
            """.ReplaceLineEndings("\n"));
        var config = Compiler.Config.TrulicProjectConfig.Empty with { Complexity = new Compiler.Config.ComplexityConfig(2) };

        var run = VerifyRunner.RunFiles([file], config: config);

        Assert.Equal(deadArm.Length == 0 ? 0 : 1,
            run.Diagnostics.Count(d => d.Code == Compiler.Diagnostics.DiagnosticCodes.UnreachableMatchArm));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == Compiler.Diagnostics.DiagnosticCodes.UnreachableOutcome);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == Compiler.Diagnostics.DiagnosticCodes.ComplexityCeilingExceeded);
        var coverage = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == "Test.DeadArm.Pick");
        using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json(run.Modules, run.Analysis!));
        var documented = json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray()
            .Single(owner => owner.GetProperty("target").GetString() == "Test.DeadArm.Pick").GetProperty("cc").GetInt32();
        var evidence = DocEvidenceEntries.From(run, null).Owners["Test.DeadArm.Pick"].Cc;
        Assert.Equal((2, 2, 2), (coverage.CyclomaticComplexity, (int?)documented, (int?)evidence));
        var xml = System.Xml.Linq.XDocument.Parse(CoberturaExporter.ToCoberturaXml([coverage], dir));
        Assert.Equal(2, (int)xml.Root!.Attribute("complexity")!);
        Assert.All(xml.Descendants("line"), line => Assert.True((int)line.Attribute("hits")! > 0, line.ToString()));
    }

    /// <summary>
    /// A guarded arm the emitter drops after a Boolean pair leaves no guard
    /// side that falls off the match: the emitted site records no such arm.
    /// Asked of the written tree with no site, the typing reads the subject as
    /// a Boolean too, so the arm is dropped there as well.
    /// </summary>
    [Fact]
    public void FallOffOutcomes_ReadTheArmsTheEmittedSiteRecords()
    {
        var source = """
            module Test.FallOff

            pure Pick(b: Boolean, n: Integer): Integer
              verify "rows" {
                (true, 0) == 1
                (false, 0) == 2
              }
            {
              return match b {
                true => 1
                false => 2
                _ when n > 0 => 99
              };
            }
            """.ReplaceLineEndings("\n");
        var run = RunSource("FallOff.trulic", source);
        var module = Assert.Single(run.Modules);
        var fn = module.Declarations.OfType<Compiler.Ast.FunctionDecl>().Single();
        var hir = Trulic.Verification.Smt.EngineModules.Bind(module, run.Modules);
        var body = hir.BindFunction(fn).Body;

        Assert.Empty(FallOffOutcomes.Of(body, hir, run.BranchTables["Test.FallOff.Pick"]));
        Assert.Empty(FallOffOutcomes.Of(body, hir, []));
    }

    /// <summary>
    /// A sampled claim whose samples take the `if` and both Boolean arms, all
    /// of which return, never runs the `return 0` after the `if`. An arm the
    /// emitter drops after the pair never runs either, so whether it returns
    /// cannot make coverage credit that line to the samples. A kept arm that
    /// does not return can.
    /// </summary>
    [Theory]
    [InlineData("{ return 1; }", "\n      _ => { let unused = 99; }", CoverageEvidence.None, 0)]
    [InlineData("{ return 1; }", "\n      _ => { return 7; }", CoverageEvidence.None, 0)]
    [InlineData("{ return 1; }", "", CoverageEvidence.None, 0)]
    [InlineData("{ let unused = 1; }", "", CoverageEvidence.SampledOnly, 1)]
    public void DeadMatchArm_DoesNotDecideWhetherTheMatchExits(
        string falseArm, string deadArm, CoverageEvidence evidence, int sampledHits)
    {
        var source = $$"""
            module Test.ExitArm

            pure Pick(n: Integer, b: Boolean): Integer
              verify "row" { (1, true) == 1 }
            {
              if (n > 0) {
                match b {
                  true => { return 1; }
                  false => {{falseArm}}{{deadArm}}
                };
              }
              return 0;
            }
            """.ReplaceLineEndings("\n");
        var run = RunSource("ExitArm.trulic", source);
        var sites = run.BranchTables["Test.ExitArm.Pick"];
        var reached = sites.Where(site => site.Kind == Compiler.Lowering.BranchSiteKind.If)
            .Select(site => OutcomeKey.At(site.Location, site.Kind, 1))
            .Concat(sites.Where(site => site.Kind == Compiler.Lowering.BranchSiteKind.Match)
                .SelectMany(site => site.Outcomes.Select(outcome => OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId))))
            .ToHashSet();
        var sampled = new ClaimCredit("Test.ExitArm.Pick", reached, Sampled: true) { Name = "positive" };

        var coverage = Assert.Single(TrulicCoverage.Compute(
            run.Modules, run.ModulePaths, run.Results, run.BranchTables, [sampled], run.DeadOutcomes));

        var line = Array.FindIndex(source.Split('\n'), l => l.Trim() == "return 0;") + 1;
        var entry = Assert.Single(coverage.Lines, l => l.Line == line);
        Assert.Equal((0, evidence, sampledHits), (entry.Hits, entry.Evidence, entry.SampledHits));
    }

    /// <summary>
    /// A branching value an update sets at an item of a list, or at an entry
    /// of a map, is one branch site: rows that take both its outcomes leave
    /// no outcome untaken.
    /// </summary>
    [Theory]
    [InlineData("Items[0]", "List<Integer>", "[{0}]")]
    [InlineData("ByKey[\"a\"]", "Map<String, Integer>", "Map<String, Integer> {{ \"a\": {0} }}")]
    public void BranchingValueAnUpdateSets_IsOneSite_WhoseOutcomesRowsTake(string target, string type, string holding)
    {
        string Holding(int value) => string.Format(System.Globalization.CultureInfo.InvariantCulture, holding, value);
        var field = target.Substring(0, target.IndexOf('['));
        var source = $$"""
            module Test.UpdateBranch

            shape Holder {
              {{field}}: {{type}}
            }

            pure Set(h: Holder, flag: Boolean): Holder
              verify "one" { (Holder { {{field}}: {{Holding(0)}} }, true) == Holder { {{field}}: {{Holding(1)}} } }
              verify "two" { (Holder { {{field}}: {{Holding(0)}} }, false) == Holder { {{field}}: {{Holding(2)}} } }
            {
              return h with { {{target}}: if (flag) { 1 } else { 2 } };
            }
            """;
        var run = RunSource("UpdateBranch.trulic", source);

        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}"));
        var site = Assert.Single(run.BranchTables["Test.UpdateBranch.Set"]);
        Assert.Equal(Compiler.Lowering.BranchSiteKind.If, site.Kind);
        Assert.Equal([1, 0], site.Outcomes.Select(outcome => outcome.OutcomeId));
    }

    /// <summary>
    /// The if chain's lift reads the same exits: an arm the emitter drops
    /// after a Boolean pair cannot make the `return 99` Z3 proves dead a live,
    /// uncovered line. With or without it, that line is dead and every other
    /// line is covered.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("\n          _ => { let unused = 9; }")]
    public void DroppedArm_DoesNotDecideWhetherTheIfChainExits(string dropped)
    {
        var source = $$"""
            module Test.ChainArm

            pure Pick(n: Integer, b: Boolean): Integer
              verify "rows" {
                (-1, true) == 1
                (1, true) == 2
                (1, false) == 3
              }
            {
              if (n < 0) { return 1; } else {
                if (n >= 0) {
                  match b {
                    true => return 2
                    false => return 3{{dropped}}
                  };
                }
              }
              return 99;
            }
            """.ReplaceLineEndings("\n");
        var run = RunSource("ChainArm.trulic", source);

        var coverage = Assert.Single(TrulicCoverage.Compute(run));

        var line = Array.FindIndex(source.Split('\n'), l => l.Trim() == "return 99;") + 1;
        var entry = Assert.Single(coverage.Lines, l => l.Line == line);
        Assert.Equal((0, CoverageEvidence.Dead), (entry.Hits, entry.Evidence));
        Assert.All(coverage.Lines.Where(l => l.Line != line), l => Assert.True(l.Hits > 0, $"line {l.Line} has no hits"));
    }

    /// <summary>
    /// A then block exits through a statement `match` whose arms all return,
    /// as the emitter lowers it, whichever form the arms take and whatever
    /// dead statement follows the `match`. So a sampled claim whose samples
    /// take the `if` and every arm never runs the `return 99` after it, and
    /// coverage does not credit that line to it.
    /// </summary>
    [Theory]
    [InlineData("return 2", "return 3", "")]
    [InlineData("{ return 2; }", "{ return 3; }", "")]
    [InlineData("return 2", "return 3", "\n    let unused = 1;")]
    public void ThenBlockExitingThroughAStatementMatch_GatesTheCodeAfterTheIf(string trueArm, string falseArm, string after)
    {
        var source = $$"""
            module Test.MatchExit

            pure Pick(n: Integer, b: Boolean): Integer
              verify "rows" {
                (1, true) == 2
                (1, false) == 3
              }
            {
              if (n >= 0) {
                match b {
                  true => {{trueArm}}
                  false => {{falseArm}}
                };{{after}}
              }
              return 99;
            }
            """.ReplaceLineEndings("\n");
        var run = RunSource("MatchExit.trulic", source);
        var sites = run.BranchTables["Test.MatchExit.Pick"];
        var reached = sites.Where(site => site.Kind == Compiler.Lowering.BranchSiteKind.If)
            .Select(site => OutcomeKey.At(site.Location, site.Kind, 1))
            .Concat(sites.Where(site => site.Kind == Compiler.Lowering.BranchSiteKind.Match)
                .SelectMany(site => site.Outcomes.Select(outcome => OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId))))
            .ToHashSet();
        var sampled = new ClaimCredit("Test.MatchExit.Pick", reached, Sampled: true) { Name = "positive" };

        var coverage = Assert.Single(TrulicCoverage.Compute(
            run.Modules, run.ModulePaths, run.Results, run.BranchTables, [sampled], run.DeadOutcomes));

        var line = Array.FindIndex(source.Split('\n'), l => l.Trim() == "return 99;") + 1;
        var entry = Assert.Single(coverage.Lines, l => l.Line == line);
        Assert.Equal((0, CoverageEvidence.None, 0), (entry.Hits, entry.Evidence, entry.SampledHits));
    }

    [Fact]
    public void TransitionArrows_WithSameTarget_RemainDistinctOutcomes()
    {
        var run = RunSource("TransitionOwners.trulic", """
            module Test.TransitionOwners
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Pay(amount: Integer) {
                  Open => Paid when amount >= 10
                  Open => Paid when amount > 0
                  otherwise rejects Fault.Bad
                }
                verify "one path" { Pay(Open, 10) == Paid
                  Pay(Open, -1) rejects Fault.Bad }
              }
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal("Test.TransitionOwners.Status.Pay", owner.Target);
        Assert.Equal(7, owner.Outcomes.Count());
        Assert.Equal(5, owner.Outcomes.Count(o => o.MeetsObligation));
        Assert.Equal(2, OutcomeObligationRule.Check(run.Modules, [owner]).Count);
    }

    public static IEnumerable<object[]> SameNameOwnerCases =>
        from kind in new[] { "alias", "shape", "entity" }
        from collision in new[] { false, true }
        from full in new[] { false, true }
        from reverse in new[] { false, true }
        from op in new[] { "&&", "||" }
        from functionCheck in new[] { false, true }
        select new object[] { kind, collision, full, reverse, op, functionCheck };

    [Theory]
    [MemberData(nameof(SameNameOwnerCases))]
    public void SameNamedCheckedDeclarationAndFunction_KeepSeparateOwners(string kind, bool collision, bool full, bool reverse, string op, bool functionCheck)
    {
        var type = kind switch {
            "alias" => "type Item: Integer check value > 0 && value < 10 rejects Fault.Bad\n verify \"type rows\" { (1) == 1\n(0) rejects Fault.Bad\n" + (full ? "(10) rejects Fault.Bad\n" : "") + "}\n",
            "shape" => "shape Item { N: Integer\n check N > 0 && N < 10 rejects Fault.Bad }\n",
            _ => "entity Item { Id: Integer\n check Id > 0 && Id < 10 rejects Fault.Bad }\n",
        };
        var function = "pure " + (collision ? "Item" : "Choose") + "(flag: Boolean" + (functionCheck ? ", gate: Integer" : "") + "): Integer\n"
            + (functionCheck ? " rejects Fault\n check gate > 0 rejects Fault.Bad\n" : "")
            + " verify \"function rows\" { (false" + (functionCheck ? ", 1" : "") + ") == 0\n"
            + (full ? "(true" + (functionCheck ? ", 1" : "") + ") == 1\n" : "")
            + (functionCheck ? "(false, 0) rejects Fault.Bad\n" : "") + "}\n{ if (flag) { return 1; } return 0; }\n";
        var caller = kind == "alias" ? "" : "pure Build(n: Integer): Integer rejects Fault\n verify \"type rows\" { (1) == 1\n(0) rejects Fault.Bad\n"
            + (full ? "(10) rejects Fault.Bad\n" : "") + "}\n{ let item = Item { " + (kind == "shape" ? "N" : "Id") + ": n }; return n; }\n";
        if (op == "||")
        {
            type = type.Replace(" > 0 && ", " == 1 || ", StringComparison.Ordinal).Replace(" < 10", " == 10", StringComparison.Ordinal)
                .Replace("(10) rejects Fault.Bad", "(10) == 10", StringComparison.Ordinal);
            caller = caller.Replace("(10) rejects Fault.Bad", "(10) == 10", StringComparison.Ordinal);
        }
        var source = "module Test.OwnerIdentity\nerror Fault { Bad }\n" + (reverse ? function + type : type + function) + caller;
        var path = Path.Combine(_dir, "OwnerIdentity.trulic");
        File.WriteAllText(path, source);
        for (var pass = 0; pass < 2; pass++)
        {
            var run = VerifyRunner.RunFiles([path], cacheRoot: Path.Combine(_dir, "owner-cache"));
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
            var coverage = TrulicCoverage.Compute(run);
            var findings = OutcomeObligationRule.Check(run.Modules, coverage);
            Assert.Equal(full ? 0 : 2, findings.Count);
            Assert.Equal(full ? [] : new[] { Compiler.Lowering.BranchSiteKind.If, Compiler.Lowering.BranchSiteKind.Check }.OrderBy(k => k),
                findings.Select(f => f.Key!.Value.Kind).OrderBy(k => k));
            var checkedOwner = Assert.Single(coverage, f => f.Target == "check:Test.OwnerIdentity.Item");
            var functionOwner = Assert.Single(coverage, f => f.Outcomes.Any(o => o.Key.Kind == Compiler.Lowering.BranchSiteKind.If));
            Assert.Equal(new[] { "check:Test.OwnerIdentity.Item", "Test.OwnerIdentity." + (collision ? "Item" : "Choose") },
                new[] { checkedOwner.Target, functionOwner.Target });
            Assert.Equal(new[] { 4, functionCheck ? 4 : 2 }, new[] { checkedOwner.Outcomes.Count(), functionOwner.Outcomes.Count() });
            Assert.Equal(functionCheck ? 2 : 0, functionOwner.Outcomes.Count(outcome => outcome.Key.Kind == Compiler.Lowering.BranchSiteKind.Check));
            Assert.Equal(new[] { full ? 4 : 3, (full ? 2 : 1) + (functionCheck ? 2 : 0) }, new[] { checkedOwner.Outcomes.Count(o => o.MeetsObligation), functionOwner.Outcomes.Count(o => o.MeetsObligation) });
            Assert.Equal(new[] { 0, full ? 2 : 1 }, new[] { checkedOwner.RowsThatRanBody, functionOwner.RowsThatRanBody });
            Assert.Equal((full ? 5 : 3) + (functionCheck ? 1 : 0), run.Results.Count(r => RowOutcomes.Ran(r) && r.State == VerificationState.Verified));
            if (kind == "alias")
            {
                var module = run.Modules.Single();
                var aliasBlock = module.Declarations.OfType<Compiler.Ast.TypeAliasDecl>().Single().VerifyBlocks.Single();
                var functionBlock = module.Declarations.OfType<Compiler.Ast.FunctionDecl>().Single().VerifyBlocks.Single();
                var measured = DocClaimStatusMap.Build(run.Modules, run.Results);
                Assert.Equal(new Compiler.Docs.ClaimResult.Verified(), measured.Results[Compiler.Docs.DocVerificationStatus.KeyFor(checkedOwner.Target, "verify", aliasBlock.Location.Line, aliasBlock.Location.Column)]);
                var statuses = DocRender.Claims(new Dictionary<string, Compiler.Docs.ClaimResult> {
                    [Compiler.Docs.DocVerificationStatus.KeyFor(checkedOwner.Target, "verify", aliasBlock.Location.Line, aliasBlock.Location.Column)] = new Compiler.Docs.ClaimResult.Verified(),
                    [Compiler.Docs.DocVerificationStatus.KeyFor(functionOwner.Target, "verify", functionBlock.Location.Line, functionBlock.Location.Column)] = new Compiler.Docs.ClaimResult.Failed(),
                });
                using var document = System.Text.Json.JsonDocument.Parse(DocRender.Json(run.Modules, run.Analysis!, claims: statuses));
                var jsonModule = document.RootElement.GetProperty("modules")[0];
                Assert.Equal("verified", jsonModule.GetProperty("types")[0].GetProperty("verifications")[0].GetProperty("result").GetProperty("kind").GetString());
                Assert.Equal("failed", jsonModule.GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("result").GetProperty("kind").GetString());
                // #1384: the page lists the public function before the type of its name.
                var markdown = DocRender.Markdown(module, null, out _, claims: statuses, allModules: run.Modules);
                Assert.Equal(new[] { "- **function rows** _[failed]_", "- **type rows** _[verified]_ — listed examples checked" },
                    markdown.Split('\n').Where(line => line.Contains(" _[", StringComparison.Ordinal)));
            }
        }
    }

    [Theory]
    [InlineData("&&", false)]
    [InlineData("||", false)]
    [InlineData("&&", true)]
    [InlineData("||", true)]
    public void IfCondition_RecordsEveryEvaluatedLeaf(string op, bool expression)
    {
        var body = expression
            ? $"return if (a {op} b) {{ 1 }} else {{ 0 }};"
            : $"if (a {op} b) {{ return 1; }} else {{ return 0; }}";
        var run = RunSource("Leaves.trulic", $$"""
            module Test.Leaves
            pure Pick(a: Boolean, b: Boolean): Integer
              verify "truth table" {
                (false, false) == 0
                (false, true) == {{(op == "||" ? 1 : 0)}}
                (true, false) == {{(op == "||" ? 1 : 0)}}
                (true, true) == 1
              }
            { {{body}} }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(4, run.Results.Count(r => r.State == VerificationState.Verified));
        var sites = run.BranchTables["Test.Leaves.Pick"];
        Assert.Equal(new[] { "If", "Condition" }, sites.Select(s => s.Kind.ToString()));
        Assert.Equal(new[] { 2, 4 }, sites.Select(s => s.Outcomes.Count));
        var fn = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(6, fn.Lines.Sum(l => l.TotalOutcomes));
        Assert.Equal(6, fn.Lines.Sum(l => l.ExampleOutcomes));
        var paths = run.Results.Select(r => string.Join(",", r.BranchPath!.Where(step => step.BranchId == sites[1].BranchId).Select(step => step.OutcomeId)));
        Assert.Equal(op == "&&" ? new[] { "0", "0", "1,2", "1,3" } : new[] { "0,2", "0,3", "1", "1" }, paths);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IfCondition_ProofCreditsLeafSides_OnColdAndWarmBuild(bool expression)
    {
        var body = expression ? "return if (n > 0 && n < 10) { 1 } else { 0 };"
            : "if (n > 0 && n < 10) { return 1; } return 0;";
        var path = Path.Combine(_dir, "ProofLeaves.trulic");
        File.WriteAllText(path, $$"""
            module Test.ProofLeaves
            pure Pick(n: Integer): Integer
              verify "inside" { (5) == 1 }
              verify "never negative" forall (n) { (n) >= 0 }
            { {{body}} }
            """);
        var cache = Path.Combine(_dir, "cache");
        for (var pass = 0; pass < 2; pass++)
        {
            var run = VerifyRunner.RunFiles([path], cacheRoot: cache);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
            var fn = Assert.Single(TrulicCoverage.Compute(run));
            Assert.Equal(6, fn.Outcomes.Count());
            Assert.Equal(3, fn.Outcomes.Count(o => o.Evidence == CoverageEvidence.ByExample));
            Assert.Equal(3, fn.Outcomes.Count(o => o.Evidence == CoverageEvidence.ByProofOnly));
            Assert.All(fn.Outcomes, o => Assert.True(o.MeetsObligation));
        }
    }

    [Fact]
    public void IfCondition_SamplesCreditLeafSides_OnColdAndWarmBuild()
    {
        var path = Path.Combine(_dir, "SampleLeaves.trulic");
        File.WriteAllText(path, SampledHalfSource.Replace("if (x > 100.0)", "if (x > 100.0 && x < 10000.0)", StringComparison.Ordinal));
        var cache = Path.Combine(_dir, "cache");
        for (var pass = 0; pass < 2; pass++)
        {
            var run = VerifyRunner.RunFiles([path], cacheRoot: cache);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
            var fn = Assert.Single(TrulicCoverage.Compute(run));
            Assert.Equal(6, fn.Outcomes.Count());
            Assert.Equal(2, fn.Outcomes.Count(o => o.Evidence == CoverageEvidence.ByExample));
            Assert.Equal(4, fn.Outcomes.Count(o => o.Evidence == CoverageEvidence.SampledOnly));
            Assert.All(fn.Outcomes, o => Assert.True(o.MeetsObligation));
        }
    }

    [Theory]
    [MemberData(nameof(CheckOwnerCases))]
    public void CheckOwners_RecordEveryLeaf_ThroughSubjectRows(string kind, string op, bool full)
    {
        var declaration = kind switch
        {
            "alias" => "type Item: Integer check value > 0 && value < 10 rejects Fault.Bad",
            "shape" => "shape Item {\n N: Integer\n check N > 0 && N < 10 rejects Fault.Bad\n}",
            "entity" => "entity Item {\n Id: Integer\n check Id > 0 && Id < 10 rejects Fault.Bad\n}",
            _ => "",
        };
        var check = kind == "function" ? "check n > 0 && n < 10 rejects Fault.Bad" : "";
        var body = kind switch
        {
            "alias" => "let item = Item(n); return n;",
            "shape" => "let item = Item { N: n }; return n;",
            "entity" => "let item = Item { Id: n }; return n;",
            _ => "return n;",
        };
        if (op == "||")
        {
            declaration = declaration.Replace(" > 0 && ", " == 1 || ", StringComparison.Ordinal).Replace(" < 10", " == 2", StringComparison.Ordinal);
            check = check.Replace(" > 0 && ", " == 1 || ", StringComparison.Ordinal).Replace(" < 10", " == 2", StringComparison.Ordinal);
        }
        var last = full ? (op == "&&" ? "(10) rejects Fault.Bad" : "(2) == 2") : "";
        var run = RunSource("CheckLeaves.trulic", $$"""
            module Test.CheckLeaves
            error Fault { Bad }
            {{declaration}}
            pure Caller(n: Integer): Integer
              rejects Fault
              {{check}}
              verify "all leaves" {
                (1) == 1
                (0) rejects Fault.Bad
                {{last}}
              }
            { {{body}} }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(full ? 3 : 2, run.Results.Count(r => r.State == VerificationState.Verified && RowOutcomes.Ran(r)));
        var target = kind == "function" ? "Test.CheckLeaves.Caller" : "check:Test.CheckLeaves.Item";
        var site = Assert.Single(run.BranchTables[target]);
        Assert.Equal("Check", site.Kind.ToString());
        Assert.Equal(new[] { 0, 1, 2, 3 }, site.Outcomes.Select(o => o.OutcomeId));
        var covered = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == target);
        Assert.Equal(4, covered.Outcomes.Count());
        var missing = op == "&&" ? 2 : 3;
        Assert.Equal(Enumerable.Range(0, 4).Select(i => !full && i == missing ? CoverageEvidence.None : CoverageEvidence.ByExample),
            covered.Outcomes.OrderBy(o => o.Key.OutcomeId).Select(o => o.ObligationEvidence));
        Assert.Equal(full ? Array.Empty<(string, int)>() : new[] { ("TRULIC3005", missing) },
            OutcomeObligationRule.Check(run.Modules, TrulicCoverage.Compute(run)).Select(f => (f.Diagnostic.Code, f.Key!.Value.OutcomeId)));
    }

    public static System.Collections.Generic.IEnumerable<object[]> CheckOwnerCases =>
        from kind in new[] { "function", "alias", "shape", "entity" }
        from op in new[] { "&&", "||" }
        from full in new[] { false, true }
        select new object[] { kind, op, full };

    [Fact]
    public void CheckOwners_ShareOneProjectBranchIdSession()
    {
        var run = RunSource("AllCheckOwners.trulic", """
            module Test.AllCheckOwners
            error Fault { Bad }
            type Alias: Integer check value > 0 rejects Fault.Bad
            shape Shape {
              N: Integer
              check N > 0 rejects Fault.Bad
            }
            entity Entity {
              Id: Integer
              check Id > 0 rejects Fault.Bad
            }
            pure Pick(n: Integer): Integer rejects Fault
              check n > 0 rejects Fault.Bad
              verify "boundaries" {
                (0) rejects Fault.Bad
                (1) == 1
              }
            {
              let alias = Alias(n);
              let shapeValue = Shape { N: n };
              let entityValue = Entity { Id: n };
              return if (n > 1 && n < 3) { 2 } else { 1 };
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var sites = run.BranchTables.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Test.AllCheckOwners.Pick", "check:Test.AllCheckOwners.Alias", "check:Test.AllCheckOwners.Entity", "check:Test.AllCheckOwners.Shape" }, sites.Select(pair => pair.Key));
        Assert.Equal(new[] { "Check,If,Condition", "Check", "Check", "Check" }, sites.Select(pair => string.Join(",", pair.Value.Select(site => site.Kind))));
        var ids = sites.SelectMany(pair => pair.Value).Select(site => site.BranchId).ToArray();
        Assert.Equal(6, ids.Length);
        Assert.Equal(6, ids.Distinct().Count());
        Assert.Equal(14, sites.SelectMany(pair => pair.Value).Sum(site => site.Outcomes.Count));
        var coverage = TrulicCoverage.Compute(run).OrderBy(owner => owner.Target, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { 4, 1, 1, 1 }, coverage.Select(owner => owner.Outcomes.Count(outcome => outcome.ObligationEvidence == CoverageEvidence.ByExample)));
        Assert.Equal(new[] { 8, 2, 2, 2 }, coverage.Select(owner => owner.Outcomes.Count()));
    }

    [Theory]
    [InlineData("shape", "N")]
    [InlineData("entity", "Id")]
    public void RecordChecks_UseTheIndependentValidateDomain(string kind, string field)
    {
        var run = RunSource("IndependentChecks.trulic", $$"""
            module Test.IndependentChecks
            error Fault { Bad }
            {{kind}} Item {
              {{field}}: Integer
              check {{field}} > 0 rejects Fault.Bad
              check {{field}} >= 0 rejects Fault.Bad
            }
            pure Caller(n: Integer): Integer rejects Fault
              verify "construction" {
                (0) rejects Fault.Bad
                (1) == 1
              }
            {
              let item = Item { {{field}}: n };
              return n;
            }
            """);
        Assert.Equal(new[] { "TRULIC3005" }, run.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Empty(DeadOutcomeRule.Run(run.Modules).Findings);
        var owner = Assert.Single(TrulicCoverage.Compute(run), fn => fn.Target == "check:Test.IndependentChecks.Item");
        Assert.Equal(new[] { CoverageEvidence.ByExample, CoverageEvidence.ByExample, CoverageEvidence.None, CoverageEvidence.ByExample }, owner.Outcomes.Select(outcome => outcome.ObligationEvidence));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckLeaves_AreJudged_WhenNoInputReachesTheBody(bool alias)
    {
        var source = alias ? """
            module Test.ImpossibleCheck
            type Item: Integer
              check value > 0 && value < 0 rejects Bad("impossible")
              verify "rejections" {
                (0) rejects Bad
                (1) rejects Bad
              }
            """ : """
            module Test.ImpossibleCheck
            error Fault { Bad }
            private pure Item(value: Integer): Integer rejects Fault
              check value > 0 && value < 0 rejects Fault.Bad
              verify "rejections" {
                (0) rejects Fault.Bad
                (1) rejects Fault.Bad
              }
            { return value; }
            """;
        var run = RunSource("ImpossibleCheck.trulic", source);
        Assert.Equal(new[] { "TRULIC3022" }, run.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(new[] { CoverageEvidence.ByExample, CoverageEvidence.ByExample, CoverageEvidence.ByExample, CoverageEvidence.Dead }, owner.Outcomes.Select(outcome => outcome.Evidence));
    }

    [Fact]
    public void AliasOwnRows_RecordEveryClause_InOneSubject()
    {
        var run = RunSource("AliasOwnLeaves.trulic", """
            module Test.AliasOwnLeaves
            type Item: Integer
              check value > 0 rejects Bad("positive")
              check value < 10 rejects Bad("small")
              verify "both clauses" {
                (0) rejects Bad
                (1) == 1
                (10) rejects Bad
              }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var covered = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(4, covered.Outcomes.Count());
        Assert.All(covered.Outcomes, o => Assert.Equal(CoverageEvidence.ByExample, o.ObligationEvidence));
        Assert.Equal(2, run.BranchTables["check:Test.AliasOwnLeaves.Item"].Count);
    }

    public static IEnumerable<object[]> DeadOwnerCases =>
        from kind in new[] { "function", "alias", "shape", "entity" }
        from collision in kind == "function" ? new[] { false } : new[] { false, true }
        select new object[] { kind, collision };

    [Theory]
    [MemberData(nameof(DeadOwnerCases))]
    public void CheckLeaf_DeadSideUsesEarlierChecksOnly_AndCanBeRemoved(string kind, bool collision)
    {
        var record = kind is "shape" or "entity";
        var value = record ? "Id" : "value";
        var check = "check " + value + " > 0 && " + value + " >= 0 rejects Fault.Bad\n";
        const string rows = "verify \"boundaries\" { (0) rejects Fault.Bad\n (1) == 1 }\n";
        var declaration = kind switch {
            "alias" => "type Item: Integer\n" + check + rows,
            "function" => "pure Item(value: Integer): Integer rejects Fault\n" + check + rows + "{ return value; }\n",
            _ => kind + " Item { Id: Integer\n" + check + "}\n"
                + "pure Caller(n: Integer): Integer rejects Fault\n" + rows + "{ let item = Item { Id: n }; return n; }\n",
        };
        var source = "module Test.DeadCheckLeaf\nerror Fault { Bad }\n" + declaration
            + (collision ? "pure Item(flag: Boolean): Integer verify \"function\" { (false) == 0\n (true) == 1 } { if (flag) { return 1; } return 0; }\n" : "");
        var run = RunSource("DeadCheck.trulic", source);
        Assert.Equal(new[] { "TRULIC3022" }, run.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
        var target = (kind == "function" ? "" : "check:") + "Test.DeadCheckLeaf.Item";
        var covered = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == target);
        Assert.Equal(new[] { CoverageEvidence.ByExample, CoverageEvidence.ByExample, CoverageEvidence.Dead, CoverageEvidence.ByExample },
            covered.Outcomes.OrderBy(o => o.Key.OutcomeId).Select(o => o.Evidence));
        Assert.Equal(new[] { target }, run.DeadOutcomes.Where(pair => pair.Value.Count > 0).Select(pair => pair.Key));
        var finding = Assert.Single(DeadOutcomeRule.Run(run.Modules).Findings);
        var removal = Assert.IsType<DeadOutcomeRemoval.Removal>(DeadOutcomeRemoval.Plan(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), finding));
        var rewritten = DeadOutcomeRemoval.Apply(source, removal);
        var fixedRun = RunSource("DeadCheck.trulic", rewritten);
        Assert.DoesNotContain(fixedRun.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(2, Assert.Single(TrulicCoverage.Compute(fixedRun), owner => owner.Target == target).Outcomes.Count());
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-coverage-").FullName;
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun RunSource(string fileName, string source, TrulicProjectConfig? config = null)
    {
        var path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles(new[] { path }, config: config);
    }

    // Line numbers are load-bearing: assertions below reference them.
    private const string PartialSource = """
        module Test.CoveragePartial

        pure Classify(n: Integer): String
          verify "one arm" {
            (10) == "big"
          }
        {
          return match n {
            >= 10 => "big"
            >= 0 => "small"
            _ => "negative"
          };
        }
        """;

    /// <summary>
    /// The run's errors are exactly the untaken outcomes listed (TRULIC3005,
    /// #302): the fixture leaves them untaken on purpose.
    /// </summary>
    private static void AssertErrorsAreTheUntakenOutcomes(VerifyRun run, params string[] untaken)
    {
        var actual = run.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}").ToArray();
        Assert.True(untaken.SequenceEqual(actual), "Expected:\n" + string.Join("\n", untaken)
            + "\nActual:\n" + string.Join("\n", actual));
    }

    private static void AssertErrorsMatchUntakenOutcomes(VerifyRun run, params Action<string>[] assertions)
    {
        var actual = run.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}").ToArray();
        Assert.Equal(assertions.Length, actual.Length);
        for (var i = 0; i < assertions.Length; i++)
            assertions[i](actual[i]);
    }

    private static Action<string> IntWitnessOutcome(string prefix, string paramName, Func<long, bool> predicate) =>
        actual =>
        {
            var escapedPrefix = System.Text.RegularExpressions.Regex.Escape(prefix);
            var escapedParam = System.Text.RegularExpressions.Regex.Escape(paramName);
            var match = System.Text.RegularExpressions.Regex.Match(
                actual,
                $@"^{escapedPrefix}The inputs \({escapedParam} = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
            Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
            var value = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(predicate(value), $"Witness {paramName} = {value} did not satisfy expected domain in:\n{actual}");
        };

    [Fact]
    public void PartiallyVerifiedMatch_ReportsExactlyTheTakenArm()
    {
        var run = RunSource("Partial.trulic", PartialSource);
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (10,5): Classify: arm `>= 0 => \"small\"` (line 10) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
            "TRULIC3005 (11,5): Classify: arm `_ => \"negative\"` (line 11) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested");

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        Assert.Equal("Test.CoveragePartial.Classify", fn.Target);

        // Full line map — every executable line, not a sample. Line 8 is the
        // match decision (1 of 3 outcomes taken), line 9 the taken arm,
        // lines 10-11 the untaken arms.
        var byLine = fn.Lines.ToDictionary(l => l.Line);
        Assert.Equal(new[] { 8, 9, 10, 11 }, fn.Lines.Select(l => l.Line));

        Assert.True(byLine[8].IsBranchLine);
        Assert.Equal(1, byLine[8].Hits);
        Assert.Equal(1, byLine[8].ExampleOutcomes);
        Assert.Equal(3, byLine[8].TotalOutcomes);

        Assert.Equal(1, byLine[9].Hits);
        Assert.Equal(0, byLine[10].Hits);
        Assert.Equal(0, byLine[11].Hits);
        Assert.All(new[] { 9, 10, 11 }, l => Assert.False(byLine[l].IsBranchLine));
    }

    // Line numbers are load-bearing: assertions below reference them.
    private const string IfExpressionSource = """
        module Test.CoverageIfExpr

        pure Pick(c: Boolean): Integer
          verify "only true" {
            (true) == 1
          }
        {
          return if (c) { 1 } else { 2 };
        }
        """;

    [Fact]
    public void IfExpression_WithOneOutcome_ReportsHalfConditionCoverage()
    {
        // If-expressions are decision points (#42): an untaken side must
        // show up as an uncovered outcome, not silently rate 100%.
        var run = RunSource("IfExpr.trulic", IfExpressionSource);
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (8,30): Pick: else branch of `if (c)` (line 8) is reached by no verify row. The inputs (c = false) reach it: `trulic compile fix` adds the row `(false) == ___`, and the expected value is yours to state");

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);

        var line = Assert.Single(fn.Lines);
        Assert.Equal(8, line.Line);
        Assert.True(line.IsBranchLine);
        Assert.Equal(1, line.Hits);
        Assert.Equal(1, line.ExampleOutcomes);
        Assert.Equal(2, line.TotalOutcomes);
    }

    [Fact]
    public void IfExpression_WithBothOutcomes_ReportsFullConditionCoverage()
    {
        var source = IfExpressionSource.Replace(
            "(true) == 1", "(true) == 1\n    (false) == 2", StringComparison.Ordinal);
        var run = RunSource("IfExprFull.trulic", source);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);

        var line = Assert.Single(fn.Lines);
        Assert.True(line.IsBranchLine);
        Assert.Equal(2, line.Hits);
        Assert.Equal(2, line.ExampleOutcomes);
        Assert.Equal(2, line.TotalOutcomes);
    }

    [Fact]
    public void IfExpression_MultiLine_ReportsUntakenBranchLineAsUnhit()
    {
        // Branch value lines report like match arms: the untaken side of a
        // multi-line if-expression must appear with 0 hits, not vanish from
        // the line denominator.
        const string source = """
            module Test.CoverageIfExprMulti

            pure Pick(c: Boolean): Integer
              verify "only true" {
                (true) == 10
              }
            {
              return if (c) {
                10
              } else {
                20
              };
            }
            """;
        var run = RunSource("IfExprMulti.trulic", source);
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (11,5): Pick: else branch of `if (c)` (line 11) is reached by no verify row. The inputs (c = false) reach it: `trulic compile fix` adds the row `(false) == ___`, and the expected value is yours to state");

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var byLine = fn.Lines.ToDictionary(l => l.Line);

        // Line 8 is the decision (1 of 2 outcomes), line 9 the taken then
        // value, line 11 the untaken else value.
        Assert.True(byLine[8].IsBranchLine);
        Assert.Equal(1, byLine[8].ExampleOutcomes);
        Assert.Equal(2, byLine[8].TotalOutcomes);
        Assert.Equal(1, byLine[9].Hits);
        Assert.Equal(0, byLine[11].Hits);
    }

    // Line numbers are load-bearing: assertions below reference them.
    private const string NoneArmSource = """
        module Test.CoverageNoneArm

        pure MaybeDouble(n: Integer): Option<Integer>
          verify "both arms" {
            (0) == None
            (2) == Some(4)
          }
        {
          return match n {
            0 => None
            _ => Some(n * 2)
          };
        }
        """;

    [Fact]
    public void IfExpression_WithNoneBranch_VerifiesAndCoversBothOutcomes()
    {
        // The typeless-None lowering through the bool-returning recorder must
        // also work on the if-expression path (not just match arms), and both
        // outcomes must be recorded.
        const string source = """
            module Test.CoverageIfExprNone

            pure MaybeKeep(c: Boolean, n: Integer): Option<Integer>
              verify "both sides" {
                (true, 5) == Some(5)
                (false, 5) == None
              }
            {
              return if (c) { Some(n) } else { None };
            }
            """;
        var run = RunSource("IfExprNone.trulic", source);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count(r => r.State == VerificationState.Verified));
        Assert.Equal(2, run.Results.Count);

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var line = Assert.Single(fn.Lines);
        Assert.Equal(2, line.ExampleOutcomes);
        Assert.Equal(2, line.TotalOutcomes);
    }

    [Fact]
    public void CheckRejectionRow_WithDecisionInCheckCondition_DoesNotCreditBodyLines()
    {
        // A decision expression inside a `check` condition must not be
        // branch-instrumented: it evaluates before the guard trips, and a
        // recorded outcome would give a check-rejected row branch evidence,
        // counting it as a body row and crediting body lines that never ran.
        const string source = """
            module Test.CoverageCheckDecision

            error GateError {
              TooSmall
            }

            pure Scale(n: Integer): Integer rejects GateError
              check (if (n > 0) { true } else { false }) rejects GateError.TooSmall
              verify "happy and rejected" {
                (5) == 10
                (-1) rejects GateError.TooSmall
              }
            {
              return n * 2;
            }
            """;
        var run = RunSource("CheckDecision.trulic", source);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        // Verify rows only — the error declaration also produces module-VC rows.
        var verifyRows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(2, verifyRows.Count(r => r.State == VerificationState.Verified));
        Assert.Equal(2, verifyRows.Count);

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var byLine = fn.Lines.ToDictionary(l => l.Line);

        // Line 8 is the check (both rows evaluate it), line 12/13-ish the
        // body return — hit only by the happy row, never by the rejected one.
        var checkLine = byLine[8];
        Assert.Equal(2, checkLine.Hits);
        var bodyLine = fn.Lines.Single(l => l.Line > 8 && l.Hits > 0 && l != checkLine);
        Assert.Equal(1, bodyLine.Hits);
    }

    [Fact]
    public void NoneArmBody_UnderInstrumentation_ExecutesAndCoversBothArms()
    {
        // A `None` arm body emits the untyped `default` literal, which the
        // generic WithBranch wrapper cannot infer a type from — it lowers
        // through the bool-returning recorder instead. Both the emitted code
        // and the `== None` / `== Some(4)` manifest expectations must
        // compile, verify, and record their outcomes.
        var run = RunSource("NoneArm.trulic", NoneArmSource);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count(r => r.State == VerificationState.Verified));
        Assert.Equal(2, run.Results.Count);

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var byLine = fn.Lines.ToDictionary(l => l.Line);

        // Line 9 is the match decision (both arms taken), lines 10-11 the
        // arms — one row each.
        Assert.Equal(2, byLine[9].ExampleOutcomes);
        Assert.Equal(2, byLine[9].TotalOutcomes);
        Assert.Equal(1, byLine[10].Hits);
        Assert.Equal(1, byLine[11].Hits);
    }

    [Fact]
    public void ExecutedRows_CarryTheRawBranchPath()
    {
        var run = RunSource("Partial.trulic", PartialSource);

        var row = Assert.Single(run.Results, r => r.State == VerificationState.Verified);
        var step = Assert.Single(row.BranchPath!);
        // One match decision (branch id 0), first arm (outcome 0).
        Assert.Equal(new BranchStep(0, 0), step);
    }

    [Fact]
    public void FailedRow_CountsAsExecuted()
    {
        // The `(true)` row runs the then side and fails its assertion; its
        // path still ran, so it credits the line and the outcome.
        var source = IfExpressionSource.Replace(
            "(true) == 1", "(true) == 99\n    (false) == 2", StringComparison.Ordinal);
        var run = RunSource("IfExprFailed.trulic", source);
        Assert.Equal(
            new[] { VerificationState.Verified, VerificationState.Failed },
            run.Results.Where(r => r.TargetFunction == "Test.CoverageIfExpr.Pick")
                .Select(r => r.State).OrderBy(s => s));

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);

        Assert.Equal(
            new[] { (9, 2, 2, 2) },
            fn.Lines.Select(l => (l.Line, l.Hits, l.ExampleOutcomes, l.TotalOutcomes)));
    }

    [Fact]
    public void CoberturaReport_PinsTheWholeDocument()
    {
        var run = RunSource("Partial.trulic", PartialSource);
        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables, semantic: run.Analysis);

        var xml = CoberturaExporter.ToCoberturaXml(coverage, _dir);

        // Whole-output pin (with the machine-specific sources root
        // normalized): any change to structure, attributes, rates, or line
        // rows is an intentional, reviewed diff — not a silent mutation.
        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="0.5" branch-rate="0.3333" lines-covered="2" lines-valid="4" branches-covered="1" branches-valid="3" complexity="3" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoveragePartial" line-rate="0.5" branch-rate="0.3333" complexity="3">
                  <classes>
                    <class name="Test.CoveragePartial.Classify" filename="Partial.trulic" line-rate="0.5" branch-rate="0.3333" complexity="3">
                      <methods />
                      <lines>
                        <line number="8" hits="1" branch="true" condition-coverage="33% (1/3)" />
                        <line number="9" hits="1" branch="false" />
                        <line number="10" hits="0" branch="false" />
                        <line number="11" hits="0" branch="false" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    // Line numbers are load-bearing: assertions below reference them. The
    // else side is stated only by the `forall` claim.
    private const string AbsSource = """
        module Test.CoverageForall

        pure Abs(n: Integer): Integer
          verify "negative input flips sign" {
            (-5) == 5
          }
          verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          if (n < 0) {
            return 0 - n;
          } else {
            return n;
          }
        }
        """;

    private static object[] Pin(FunctionCoverage fn) =>
    [
        .. fn.Lines.Select(l => (object)(
            l.Line, l.Hits, l.ProofHits, l.SampledHits, l.ExampleOutcomes, l.TotalOutcomes, l.Evidence,
            string.Join(" ", l.Outcomes.Select(o => $"{o.Key.Line}:{o.Key.Column}:{o.Key.Kind}:{o.Key.OutcomeId}={o.Evidence}")))),
    ];

    [Fact]
    public void ProvenForallClaim_CreditsTheOutcomeItsWhereReaches_ByProofOnly()
    {
        // The row takes the then side; Z3 finds an input of the claim's
        // domain (n >= 0) that takes the else side, so the else outcome and
        // its line are credited by proof only, and the then side is not.
        var run = RunSource("Abs.trulic", AbsSource);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r) && VerificationStatePolicy.IsProven(r));

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (11, 1, 1, 0, 1, 2, CoverageEvidence.ByExample, "11:3:If:1=ByExample 11:3:If:0=ByProofOnly"),
                (12, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (14, 0, 1, 0, 0, 0, CoverageEvidence.ByProofOnly, ""),
            },
            Pin(fn));
        Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 1, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 0), fn.Mix);
        Assert.Equal(
            new Dictionary<string, EvidenceMix> { ["Test.CoverageForall"] = fn.Mix },
            TrulicCoverage.MixByModule([fn]));
    }

    // Line numbers are load-bearing: assertions below reference them. A
    // function whose only verify block is a claim, beside one with none.
    private const string ClaimOnlySource = """
        module Test.CoverageClaimOnly

        pure Abs(n: Integer): Integer
          verify "non-negative input passes through" forall (n: Integer) where n >= 0 {
            (n) == n
          }
        {
          if (n < 0) {
            return 0 - n;
          } else {
            return n;
          }
        }

        pure Sign(n: Integer): Integer {
          if (n < 0) {
            return -1;
          }
          return 1;
        }
        """;

    /// <summary>
    /// A run of <paramref name="source"/> from disk under a trulic.json that
    /// lowers TRULIC3001: a function verified only by a claim has no
    /// happy-path row, and the runner stops only on an error the project
    /// leaves one (#1276).
    /// </summary>
    private VerifyRun RunClaimOnly(string source)
    {
        var path = Path.Combine(_dir, "ClaimOnly.trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles(
            [path],
            config: new Compiler.Config.TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, Compiler.Config.ConfigSeverityOverride>
                {
                    [Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification] = Compiler.Config.ConfigSeverityOverride.Warning,
                }));
    }

    [Fact]
    public void ClaimOnlyFunction_ProvenClaim_CreditsOnlyTheOutcomeItsWhereReaches()
    {
        // Codex 4430721018: a function whose only verify block is a claim was
        // emitted without branch tracking, so it had no branch table: the
        // claim credited the lines of both sides, and neither outcome reached
        // the mix or the branch denominator. Its decision is tracked as any
        // verified function's, so the claim's domain (n >= 0) credits the
        // else side only and the then side reads as uncovered.
        var run = RunClaimOnly(ClaimOnlySource);
        Assert.Equal(
            ["forall_Abs_non_negative_input_passes_through Verified proven"],
            run.Results.Select(r => $"{r.EntryName} {r.State} {(VerificationStatePolicy.IsProven(r) ? "proven" : "sampled")}"));

        var functions = TrulicCoverage.Compute(run);

        Assert.Equal(["Test.CoverageClaimOnly.Abs", "Test.CoverageClaimOnly.Sign"], functions.Select(f => f.Target));
        var abs = functions[0];
        Assert.Equal(
            new object[]
            {
                // ExampleOutcomes counts the outcomes rows took, so 0 of 2:
                // the else side reads ByProofOnly in the outcome list.
                (8, 0, 1, 0, 0, 2, CoverageEvidence.ByProofOnly, "8:3:If:1=None 8:3:If:0=ByProofOnly"),
                (9, 0, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (11, 0, 1, 0, 0, 0, CoverageEvidence.ByProofOnly, ""),
            },
            Pin(abs));
        Assert.Equal(new EvidenceMix(ByExample: 0, ByProofOnly: 1, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 1), abs.Mix);

        // A function with neither rows nor claims is instrumented too, since
        // a caller's row would credit what it runs (#1278 D): here nothing
        // calls it, so both outcomes of its decision read None.
        var sign = functions[1];
        Assert.Equal(
            new object[]
            {
                (16, 0, 0, 0, 0, 2, CoverageEvidence.None, "16:3:If:1=None 16:3:If:0=None"),
                (17, 0, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (19, 0, 0, 0, 0, 0, CoverageEvidence.None, ""),
            },
            Pin(sign));
        Assert.Equal(new EvidenceMix(ByExample: 0, ByProofOnly: 0, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 2), sign.Mix);

        // The decision is a branch line in the report, so both outcomes are
        // in its denominator and only the else side is credited.
        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="0.6667" branch-rate="0.5" lines-covered="2" lines-valid="3" branches-covered="1" branches-valid="2" complexity="2" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoverageClaimOnly" line-rate="0.6667" branch-rate="0.5" complexity="2">
                  <classes>
                    <class name="Test.CoverageClaimOnly.Abs" filename="ClaimOnly.trulic" line-rate="0.6667" branch-rate="0.5" complexity="2">
                      <methods />
                      <lines>
                        <line number="8" hits="1" branch="true" condition-coverage="50% (1/2)" proven="true" />
                        <line number="9" hits="0" branch="false" />
                        <line number="11" hits="1" branch="false" proven="true" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");
        Assert.Equal(expected, CoberturaExporter.ToCoberturaXml([abs], _dir).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ClaimOnlyFunction_FailedClaim_CreditsNeitherSide()
    {
        // The error path: a claim Z3 refutes credits nothing, so the decision
        // is a branch line with both outcomes uncovered in the denominator.
        var run = RunClaimOnly(ClaimOnlySource.Replace("(n) == n", "(n) == 0 - n", StringComparison.Ordinal));
        Assert.Equal(
            ["forall_Abs_non_negative_input_passes_through Failed"],
            run.Results.Select(r => $"{r.EntryName} {r.State}"));

        var abs = TrulicCoverage.Compute(run)[0];

        Assert.Equal(
            new object[]
            {
                (8, 0, 0, 0, 0, 2, CoverageEvidence.None, "8:3:If:1=None 8:3:If:0=None"),
                (9, 0, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (11, 0, 0, 0, 0, 0, CoverageEvidence.None, ""),
            },
            Pin(abs));
        Assert.Equal(new EvidenceMix(ByExample: 0, ByProofOnly: 0, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 2), abs.Mix);
    }

    [Fact]
    public void ExamplesAbs_ReadsTwoOutcomes_OneByExample_AndOneByProofOnly()
    {
        // The shipped example #1276 names: its else side is stated only by
        // the proven `forall` claim, so it is green without a filler row.
        var run = VerifyRunner.RunFiles([Path.Combine(AppContext.BaseDirectory, "examples", "PropertyVerification.trulic")]);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var abs = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == "Examples.PropertyVerification.Abs");

        Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 1, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 0), abs.Mix);
        Assert.Equal(
            new object[]
            {
                (82, 1, 1, 0, 1, 2, CoverageEvidence.ByExample, "82:3:If:1=ByExample 82:3:If:0=ByProofOnly"),
                (83, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (85, 0, 1, 0, 0, 0, CoverageEvidence.ByProofOnly, ""),
            },
            Pin(abs));
    }

    [Fact]
    public void ProofCredit_IsReadBackFromTheProofCache_OnAWarmBuild()
    {
        // The warm build answers the claim from the cache; the outcomes it
        // credits come back with it, at the body's current lines.
        var path = Path.Combine(_dir, "Abs.trulic");
        File.WriteAllText(path, AbsSource);
        var cache = Path.Combine(_dir, "cache");
        var cold = VerifyRunner.RunFiles([path], cacheRoot: cache);
        // The entry stores the outcome by its decision's place in the body
        // (the first decision, its else side), not by its line. The whole
        // entry is pinned: the claim it caches, the one outcome it credits,
        // and the run's cross-check of the proof (#1049).
        Assert.True(File.Exists(Path.Combine(cache, ".trulic", "caller-context.json")));
        var file = Assert.Single(Directory.GetFiles(Path.Combine(cache, ".trulic", "proof-cache"), "*.json"));
        Assert.Equal("Test.CoverageForall-45eda2ca3f5a4201.json", Path.GetFileName(file));
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)))
        {
            var entry = Assert.Single(doc.RootElement.GetProperty("Entries").EnumerateObject());
            Assert.Equal(16, entry.Name.Length);
            Assert.Equal(
                """
                {
                  "EntryName": "forall_Abs_non_negative_input_passes_through",
                  "SourceFile": "SOURCE_FILE",
                  "Line": 7,
                  "Column": 3,
                  "State": "Verified",
                  "Message": null,
                  "TargetFunction": "Test.CoverageForall.Abs",
                  "BlockName": "non-negative input passes through",
                  "Reason": null,
                  "ProofEvidence": null,
                  "ProofEvidenceLocationFingerprint": null,
                  "SampledCases": null,
                  "ReachedOutcomes": [
                    {
                      "Decision": 0,
                      "Kind": "If",
                      "OutcomeId": 0
                    }
                  ],
                  "CrossCheck": {
                    "Kind": "Confirmed",
                    "Detail": "sampled 98 cases, seed 0x820FCBC5505AC56B, no counter-example",
                    "Cases": 98
                  }
                }
                """.Replace("SOURCE_FILE", System.Text.Json.JsonEncodedText.Encode(path).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n"),
                System.Text.Json.JsonSerializer.Serialize(entry.Value, Indented).ReplaceLineEndings("\n"));
        }

        // Two blank lines above the function move every line by two; the
        // Logic Hash ignores locations, so the claim is still a cache hit.
        File.WriteAllText(path, AbsSource.ReplaceLineEndings("\n").Replace("module Test.CoverageForall\n", "module Test.CoverageForall\n\n\n", StringComparison.Ordinal));
        var warm = VerifyRunner.RunFiles([path], cacheRoot: cache);

        Assert.Equal(
            "Test.CoverageForall.Abs::forall_Abs_non_negative_input_passes_through=11:3:If:0",
            Credits(cold));
        Assert.Equal(
            "Test.CoverageForall.Abs::forall_Abs_non_negative_input_passes_through=13:3:If:0",
            Credits(warm));
        Assert.Equal(fn(cold).Mix, fn(warm).Mix);

        static FunctionCoverage fn(VerifyRun run) => Assert.Single(TrulicCoverage.Compute(run));
        static string Credits(VerifyRun run) => string.Join("; ", run.ClaimOutcomes.Select(kv =>
            $"{kv.Key}={string.Join(",", kv.Value.Select(k => $"{k.Line}:{k.Column}:{k.Kind}:{k.OutcomeId}"))}"));
    }

    // Line numbers are load-bearing. Z3 refuses the claim (a `Decimal` `/`),
    // so the sampler answers it, and only its samples take the then side.
    private const string SampledHalfSource = """
        module Test.CoverageSampled

        pure Halve(x: Decimal): Rational
          verify "a small amount is scaled" {
            (1.0) == 0.5
          }
          verify "a large amount never grows" forall (x: Decimal, scope: SampleScope) where x > 100.0 && scope.Values == scope.Values {
            (x) <= x
          }
        {
          if (x > 100.0) {
            return x / 2.0;
          } else {
            return x * 0.5;
          }
        }
        shape SampleScope { Values: List<Integer> }
        """;

    [Fact]
    public void SampledForallClaim_CreditsTheOutcomeItsSamplesRan_SampledOnly_OnAColdAndAWarmBuild()
    {
        var path = Path.Combine(_dir, "Halve.trulic");
        File.WriteAllText(path, SampledHalfSource);
        var cache = Path.Combine(_dir, "cache");
        var cold = VerifyRunner.RunFiles([path], cacheRoot: cache);
        Assert.DoesNotContain(cold.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Contains(cold.Results, r => VerificationStatePolicy.IsForall(r)
            && r.State == VerificationState.Verified && r.SampledCases is > 0);
        // The sampled claim's entry stores what its samples ran, so the warm
        // build replays the claim without sampling and still credits it.
        var stored = string.Concat(Directory.GetFiles(cache, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("\"SampledCases\": ", stored, StringComparison.Ordinal);
        Assert.Contains("\"Decision\": 0,", stored, StringComparison.Ordinal);
        Assert.Contains("\"OutcomeId\": 1", stored, StringComparison.Ordinal);
        var warm = VerifyRunner.RunFiles([path], cacheRoot: cache);

        object[] expected =
        [
            (11, 1, 0, 1, 1, 2, CoverageEvidence.ByExample, "11:3:If:1=SampledOnly 11:3:If:0=ByExample"),
            (12, 0, 0, 1, 0, 0, CoverageEvidence.SampledOnly, ""),
            (14, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
        ];
        foreach (var run in new[] { cold, warm })
        {
            var fn = Assert.Single(TrulicCoverage.Compute(run));
            Assert.Equal(expected, Pin(fn));
            Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 0, SampledOnly: 1, UnverifiedOnly: 0, Dead: 0, None: 0), fn.Mix);
        }
    }

    [Fact]
    public void SampledOutcomes_AreNamedAsTheEmittedBranchTableNamesThem()
    {
        // The Core-IR evaluator the sampler runs and the emitted body must number every
        // outcome alike: an arm by its index, a guard leaf 2i / 2i+1, an
        // if-expression 1 / 0. Each outcome the samples ran is one the branch
        // table lists, at the same site. Only what ran is credited, and the
        // `where` leaves one side of each two-way decision untaken, so a
        // swapped number names the other: x > 50 never takes the last arm
        // (12:11:Match:2) or the if-expression's else (14:24:If:0).
        // The seeded sample axis crosses the reachable guard sides.
        var run = RunSource("Grade.trulic", """
            module Test.CoverageSampledSites

            pure Grade(x: Decimal): Rational
              verify "a small amount is halved" {
                (1.0) == 0.5
                (20.0) == 10.0
              }
              verify "a positive amount at most doubles" forall (x: Decimal, scope: SampleScope) where (x > 50.0) && scope.Values == scope.Values {
                (x) <= x * 2.0
              }
            {
              let y = match x {
                _ when x > 100.0 && x < 1000.0 => 2.0
                _ when x > 10.0 => if (x > 50.0) { 1.5 } else { 1.0 }
                _ => 1.0
              };
              return x / 2.0 * y;
            }
            shape SampleScope { Values: List<Integer> }
            """);
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r) && r.SampledCases is > 0);

        var module = Assert.Single(run.Modules);
        var hir = Trulic.Verification.Smt.EngineModules.Bind(module);
        var function = Assert.Single(hir.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>());
        var sites = run.BranchTables["Test.CoverageSampledSites.Grade"];
        var taken = new HashSet<OutcomeKey>();
        foreach (var seed in Enumerable.Range(0, 8))
        {
            var sampled = Trulic.Verification.Smt.ConjectureSampler.Sample(
                function.Forall[0], function, hir, (ulong)seed, caseCount: 2000);
            Assert.Equal(Trulic.Verification.Smt.ConjectureSampler.Outcome.Verified, sampled.Outcome);
            Assert.Equal((ulong)seed, sampled.Seed);
            Assert.True(sampled.CasesRun > 0);
            Assert.NotNull(sampled.Taken);
            taken.UnionWith(sampled.Taken);
        }
        foreach (var key in Assert.Single(run.ClaimOutcomes).Value)
            Assert.Contains(key, taken);
        Assert.All(taken, key => Assert.Contains(sites, site =>
            site.Location.Line == key.Line && site.Location.Column == key.Column && site.Kind == key.Kind
            && site.Outcomes.Any(o => o.OutcomeId == key.OutcomeId)));
        Assert.Equal(
            "12:11:Match:0 12:11:Match:1 13:12:Guard:0 13:12:Guard:1 13:12:Guard:2 13:12:Guard:3"
            + " 14:12:Guard:1 14:24:If:1",
            string.Join(" ", taken.OrderBy(k => k.Line).ThenBy(k => k.Column).ThenBy(k => k.Kind).ThenBy(k => k.OutcomeId)
                .Select(k => $"{k.Line}:{k.Column}:{k.Kind}:{k.OutcomeId}")));
    }

    // Line numbers are load-bearing. Opaque list equality keeps this a
    // finite sampling fixture. The if-expression is the sort key, in the
    // body's own lambda, and only the claim's samples take its then side.
    private const string SampledLambdaSource = """
        module Test.CoverageSampledLambda

        contextual Names(x: Decimal): List<String>
          using [Collation]
          verify "a small amount" {
            (1.0, "en") == ["b", "a"]
          }
          verify "a large amount sorts the names" forall (x: Decimal, scope: SampleScope) where (x > 100.0) && scope.Values == scope.Values {
            (x) == ["a", "b"]
          }
        {
          return ["b", "a"].sort(s => if (x / 2.0 > 50.0) { s } else { "z" }, Collation);
        }
        shape SampleScope { Values: List<Integer> }
        """;

    private static string ClaimCredits(VerifyRun run) => string.Join("; ", run.ClaimOutcomes.Select(kv =>
        $"{kv.Key}={string.Join(",", kv.Value.Select(k => $"{k.Line}:{k.Column}:{k.Kind}:{k.OutcomeId}"))}"));

    [Fact]
    public void SampledOutcomeInALambdaTheBodyRuns_IsCredited()
    {
        var run = RunSource("Lambda.trulic", SampledLambdaSource);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r)
            && r.State == VerificationState.Verified && r.SampledCases is > 0);

        Assert.Equal(
            "Test.CoverageSampledLambda.Names::forall_Names_a_large_amount_sorts_the_names=12:31:If:1",
            ClaimCredits(run));
        var fn = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(
            new object[] { (12, 1, 0, 1, 1, 2, CoverageEvidence.ByExample, "12:31:If:1=SampledOnly 12:31:If:0=ByExample") },
            Pin(fn));
    }

    [Fact]
    public void SampledOutcomeInALambdaACalleeRuns_IsNotTheBodys()
    {
        // The callee's lambda is the callee's code: its if-expression is no
        // outcome of `Names`, whose own body has no decision.
        var source = SampledLambdaSource.Replace(
            "  return [\"b\", \"a\"].sort(", "  return Sorted(x);\n}\n\ncontextual Sorted(x: Decimal): List<String>\n  using [Collation]\n  verify \"sorted\" {\n    (1.0, \"en\") == [\"b\", \"a\"]\n  }\n{\n  return [\"b\", \"a\"].sort(",
            StringComparison.Ordinal);
        var run = RunSource("CalleeLambda.trulic", source);
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (21,53): Sorted: then branch of `if (x / 2.0 > 50.0)` (line 21) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested");
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r)
            && r.State == VerificationState.Verified && r.SampledCases is > 0);

        Assert.Equal("Test.CoverageSampledLambda.Names::forall_Names_a_large_amount_sorts_the_names=", ClaimCredits(run));
    }

    [Fact]
    public void SampledCredit_LeavesOutWhatOnlyTheWhereFilterRan()
    {
        // The `where` calls `Halve`, so every draw runs its body; a draw
        // above 100 takes the then side there and the filter drops it. No
        // sample the assertion judges takes the then side.
        var run = RunSource("WhereCalls.trulic", """
            module Test.CoverageSampledWhere

            pure Halve(x: Decimal): Rational
              verify "a small amount is scaled" {
                (1.0) == 0.5
              }
              verify "an amount halving keeps small stays small" forall (x: Decimal, scope: SampleScope) where (Halve(x) < 50.0) && scope.Values == scope.Values {
                (x) < 50.0
              }
            {
              if (x > 100.0) {
                return x / 2.0;
              } else {
                return x * 0.5;
              }
            }
            shape SampleScope { Values: List<Integer> }
            """);
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r)
            && r.State == VerificationState.Verified && r.SampledCases is > 0);

        Assert.Equal(
            "Test.CoverageSampledWhere.Halve::forall_Halve_an_amount_halving_keeps_small_stays_small=11:3:If:0",
            ClaimCredits(run));
    }

    [Fact]
    public void SampledCredit_LeavesOutARunACalleeCheckRejectedPartway()
    {
        // A negative draw takes the then side and is rejected by `Root`'s
        // check there: the row is vacuous for it, so it credits nothing.
        var run = RunSource("Rejected.trulic", """
            module Test.CoverageSampledRejected

            error E { Negative }

            pure Scale(x: Decimal): Rational
              rejects E
              verify "a small amount is halved" {
                (1.0) == 0.5
                (-1.0) rejects E.Negative
              }
              verify "a sample stays within its bounds" forall (x: Decimal, scope: SampleScope) where (x > -1000.0 && x < 1000.0) && scope.Values == scope.Values {
                (x) < 1000.0
              }
            {
              if (x < 0.0) {
                return Root(x);
              }
              return x / 2.0;
            }

            pure Root(x: Decimal): Rational
              rejects E
              check x >= 0.0 rejects E.Negative
              verify "root" {
                (4.0) == 2.0
                (-1.0) rejects E.Negative
              }
            {
              return x / 2.0;
            }
            shape SampleScope { Values: List<Integer> }
            """);
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r)
            && r.State == VerificationState.Verified && r.SampledCases is > 0);

        Assert.Equal(
            "Test.CoverageSampledRejected.Scale::forall_Scale_a_sample_stays_within_its_bounds=15:3:If:0",
            ClaimCredits(run));
    }

    [Fact]
    public void CoberturaReport_CountsASampleInHits_AndMarksTheSampledOnlyLine()
    {
        var run = RunSource("Halve.trulic", SampledHalfSource);

        var xml = CoberturaExporter.ToCoberturaXml(TrulicCoverage.Compute(run), _dir);

        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="1" branch-rate="1" lines-covered="3" lines-valid="3" branches-covered="2" branches-valid="2" complexity="2" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoverageSampled" line-rate="1" branch-rate="1" complexity="2">
                  <classes>
                    <class name="Test.CoverageSampled.Halve" filename="Halve.trulic" line-rate="1" branch-rate="1" complexity="2">
                      <methods />
                      <lines>
                        <line number="11" hits="2" branch="true" condition-coverage="100% (2/2)" />
                        <line number="12" hits="1" branch="false" sampled="true" />
                        <line number="14" hits="1" branch="false" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    // Line numbers are load-bearing. No row takes the then side; a proven
    // claim (x > 0) and a sampled one (x > 100, refused for its `/`) both
    // reach it, so it carries the stronger evidence: by proof only.
    private const string ProofAndSampleSource = """
        module Test.CoverageProofAndSample

        pure Shrink(x: Decimal): Rational
          verify "a negative amount is kept" {
            (-1.0) == -1.0
          }
          verify "a positive amount stays non-negative" forall (x: Decimal) where x > 0.0 {
            (x) >= 0.0
          }
          verify "a large amount shrinks by a third at least" forall (x: Decimal, scope: SampleScope) where (x > 100.0) && scope.Values == scope.Values {
            (x) <= x / 1.5
          }
        {
          if (x > 0.0) {
            return x * 0.5;
          } else {
            return x;
          }
        }
        shape SampleScope { Values: List<Integer> }
        """;

    [Fact]
    public void OutcomeAProofAndASampleReach_IsCreditedByProof_TheStrongerEvidence()
    {
        var run = RunSource("ProofAndSample.trulic", ProofAndSampleSource);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(
            [("forall_Shrink_a_large_amount_shrinks_by_a_third_at_least", false), ("forall_Shrink_a_positive_amount_stays_non_negative", true)],
            run.Results.Where(VerificationStatePolicy.IsForall)
                .Where(r => r.State == VerificationState.Verified)
                .Select(r => (r.EntryName, VerificationStatePolicy.IsProven(r)))
                .OrderBy(r => r.EntryName, StringComparer.Ordinal));

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (14, 1, 1, 1, 1, 2, CoverageEvidence.ByExample, "14:3:If:1=ByProofOnly 14:3:If:0=ByExample"),
                (15, 0, 1, 1, 0, 0, CoverageEvidence.ByProofOnly, ""),
                (17, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            Pin(fn));
        Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 1, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 0), fn.Mix);

        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="1" branch-rate="1" lines-covered="3" lines-valid="3" branches-covered="2" branches-valid="2" complexity="2" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoverageProofAndSample" line-rate="1" branch-rate="1" complexity="2">
                  <classes>
                    <class name="Test.CoverageProofAndSample.Shrink" filename="ProofAndSample.trulic" line-rate="1" branch-rate="1" complexity="2">
                      <methods />
                      <lines>
                        <line number="14" hits="3" branch="true" condition-coverage="100% (2/2)" />
                        <line number="15" hits="2" branch="false" proven="true" />
                        <line number="17" hits="1" branch="false" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");
        Assert.Equal(expected, CoberturaExporter.ToCoberturaXml([fn], _dir).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void FailedForallClaim_CreditsNothing()
    {
        // `0 - n == n` fails for every n > 0: a counterexample is a missing
        // row, not evidence, so the else side stays unestablished.
        var run = RunSource("Abs.trulic", AbsSource.Replace("(n) == n", "(n) == 0 - n", StringComparison.Ordinal));
        Assert.Contains(run.Results, r => VerificationStatePolicy.IsForall(r) && r.State == VerificationState.Failed);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (11, 1, 0, 0, 1, 2, CoverageEvidence.ByExample, "11:3:If:1=ByExample 11:3:If:0=None"),
                (12, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (14, 0, 0, 0, 0, 0, CoverageEvidence.None, ""),
            },
            Pin(fn));
        Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 0, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 1), fn.Mix);
    }

    [Fact]
    public void RowsOnlyCompute_CreditsNoProof()
    {
        // The four-argument form reads rows alone (no claim evidence passed),
        // which is what a caller without a VerifyRun gets.
        var run = RunSource("Abs.trulic", AbsSource);
        var fn = Assert.Single(TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables));

        Assert.Equal(CoverageEvidence.None, fn.Lines.Single(l => l.Line == 14).Evidence);
        Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 0, SampledOnly: 0, UnverifiedOnly: 0, Dead: 0, None: 1), fn.Mix);
    }

    [Fact]
    public void CoberturaReport_CountsAProofInHits_AndMarksTheProofOnlyLine()
    {
        var run = RunSource("Abs.trulic", AbsSource);

        var xml = CoberturaExporter.ToCoberturaXml(TrulicCoverage.Compute(run), _dir);

        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="1" branch-rate="1" lines-covered="3" lines-valid="3" branches-covered="2" branches-valid="2" complexity="2" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoverageForall" line-rate="1" branch-rate="1" complexity="2">
                  <classes>
                    <class name="Test.CoverageForall.Abs" filename="Abs.trulic" line-rate="1" branch-rate="1" complexity="2">
                      <methods />
                      <lines>
                        <line number="11" hits="2" branch="true" condition-coverage="100% (2/2)" />
                        <line number="12" hits="1" branch="false" />
                        <line number="14" hits="1" branch="false" proven="true" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    // Line numbers are load-bearing. The inner else is dead: n < 0 is
    // excluded on the outer else and n >= 0 covers the rest.
    private const string DeadElseSource = """
        module Test.CoverageDead

        pure Sign(n: Integer): Integer
          verify "signs" {
            (-3) == -1
            (4) == 1
          }
        {
          if (n < 0) {
            return -1;
          } else {
            if (n >= 0) {
              return 1;
            } else {
              return 0;
            }
          }
        }
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CodeAfterChain_HasTheSameDeadEvidenceAsTheDiagnostic(bool shortForm, bool reachable)
    {
        var source = "module Test.ChainCoverage\npure Pick(n: Integer): Integer\n"
            + "verify \"rows\" { (-1) == 1\n(1) == 2" + (reachable ? "\n(0) == 99" : "") + " }\n{\n"
            + "if (n < 0) { return 1; } else " + (shortForm ? "" : "{ ")
            + "if (n " + (reachable ? ">" : ">=") + " 0) { return 2; }" + (shortForm ? "" : " }") + "\nreturn 99;\n}";
        var run = RunSource("Chain.trulic", source);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(reachable ? 0 : 1, run.Diagnostics.Count(d => d.Code == "TRULIC3022"));
        var line = Array.FindIndex(source.Split('\n'), l => l == "return 99;") + 1;
        var coverage = Assert.Single(TrulicCoverage.Compute(run));
        var entry = Assert.Single(coverage.Lines, l => l.Line == line);
        Assert.Equal((reachable ? 1 : 0, reachable ? CoverageEvidence.ByExample : CoverageEvidence.Dead,
                reachable, reachable, 0, 0),
            (entry.Hits, entry.Evidence, entry.CountsInReport, entry.MeetsObligation, entry.ExampleOutcomes, entry.TotalOutcomes));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public void CodeAfterChain_ExitingSiblingBranchesCarryDeadEvidence(bool shortForm, int depth)
    {
        var body = "if (n < 0) { return 1; } else " + (shortForm ? "" : "{ ")
            + "if (n >= 0) { return 2; }" + (shortForm ? "" : " }");
        for (var i = depth - 1; i >= 0; i--) body = $"if (flag{i}) {{\n" + body + "\n} else { return 0; }";
        var flags = Enumerable.Range(0, depth).ToArray();
        var allTrue = string.Join(", ", flags.Select(i => $"flag{i}: true"));
        var rows = $"(n: -1, {allTrue}) == 1\n(n: 1, {allTrue}) == 2";
        foreach (var off in flags)
            rows += "\n(n: 0, " + string.Join(", ", flags.Select(i => $"flag{i}: " + (i == off ? "false" : "true"))) + ") == 0";
        var source = "module Test.Outer\npure Pick(n: Integer, "
            + string.Join(", ", flags.Select(i => $"flag{i}: Boolean")) + "): Integer\n"
            + "verify \"rows\" { " + rows + " }\n{\n" + body + "\nreturn 99;\n}";
        var run = RunSource("Outer.trulic", source);
        Assert.Equal(depth + 2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal("TRULIC3022", diagnostic.Code);
        var lines = source.Split('\n');
        var deadLine = Array.FindIndex(lines, l => l == "return 99;") + 1;
        Assert.Equal((deadLine, 1), (diagnostic.Location.Line, diagnostic.Location.Column));
        var ownerLine = Array.FindIndex(lines, l => l.StartsWith("if (flag0)", StringComparison.Ordinal)) + 1;
        Assert.StartsWith($"Pick: code after the `if` on line {ownerLine} ", diagnostic.Message);
        var entry = Assert.Single(Assert.Single(TrulicCoverage.Compute(run)).Lines, l => l.Line == deadLine);
        Assert.Equal((0, CoverageEvidence.Dead, false, false, 0, 0),
            (entry.Hits, entry.Evidence, entry.CountsInReport, entry.MeetsObligation, entry.ExampleOutcomes, entry.TotalOutcomes));
    }

    [Fact]
    public void DeadOutcome_IsCountedOutOfTheTotals_AndItsLineIsDead()
    {
        var run = RunSource("Dead.trulic", DeadElseSource);
        Assert.Contains(run.Diagnostics, d => d.Code == Compiler.Diagnostics.DiagnosticCodes.UnreachableOutcome);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (9, 2, 0, 0, 2, 2, CoverageEvidence.ByExample, "9:3:If:1=ByExample 9:3:If:0=ByExample"),
                (10, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (12, 1, 0, 0, 1, 1, CoverageEvidence.ByExample, "12:5:If:1=ByExample 12:5:If:0=Dead"),
                (13, 1, 0, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (15, 0, 0, 0, 0, 0, CoverageEvidence.Dead, ""),
            },
            Pin(fn));
        Assert.Equal(new EvidenceMix(ByExample: 3, ByProofOnly: 0, SampledOnly: 0, UnverifiedOnly: 0, Dead: 1, None: 0), fn.Mix);
    }

    [Fact]
    public void CoberturaReport_OmitsTheDeadLine_AndTheDeadOutcome()
    {
        var run = RunSource("Dead.trulic", DeadElseSource);

        var xml = CoberturaExporter.ToCoberturaXml(TrulicCoverage.Compute(run), _dir);

        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="1" branch-rate="1" lines-covered="4" lines-valid="4" branches-covered="3" branches-valid="3" complexity="3" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoverageDead" line-rate="1" branch-rate="1" complexity="3">
                  <classes>
                    <class name="Test.CoverageDead.Sign" filename="Dead.trulic" line-rate="1" branch-rate="1" complexity="3">
                      <methods />
                      <lines>
                        <line number="9" hits="2" branch="true" condition-coverage="100% (2/2)" />
                        <line number="10" hits="1" branch="false" />
                        <line number="12" hits="1" branch="true" condition-coverage="100% (1/1)" />
                        <line number="13" hits="1" branch="false" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// The false side of the last arm's guard leaves the match with no arm,
    /// and the match's exhaustiveness proof says no input does (#302,
    /// FallOffOutcomes). It is a dead outcome like one Z3 proves dead: out of
    /// the branch totals, so line 11 counts the one side a row can take, and
    /// the document reads fully covered with two rows. No TRULIC3022 names it,
    /// since there is no written code to remove.
    /// </summary>
    [Fact]
    public void CoberturaReport_LeavesTheSideThatFallsOffTheMatch_OutOfTheTotals()
    {
        var run = RunSource("FallOff.trulic", """
            module Test.FallOff

            pure Keep(n: Integer): Boolean
              verify "rows" {
                (3) == true
                (-1) == false
              }
            {
              return match n {
                _ when n >= 0 => true
                _ when n < 0 => false
              };
            }
            """);
        Assert.Empty(run.Diagnostics);
        // The (3) row returns from the first arm, so it never reaches the
        // second arm's guard: line 11 is hit by the (-1) row only.

        var xml = CoberturaExporter.ToCoberturaXml(TrulicCoverage.Compute(run), _dir);

        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="1" branch-rate="1" lines-covered="3" lines-valid="3" branches-covered="5" branches-valid="5" complexity="4" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.FallOff" line-rate="1" branch-rate="1" complexity="4">
                  <classes>
                    <class name="Test.FallOff.Keep" filename="FallOff.trulic" line-rate="1" branch-rate="1" complexity="4">
                      <methods />
                      <lines>
                        <line number="9" hits="2" branch="true" condition-coverage="100% (2/2)" />
                        <line number="10" hits="2" branch="true" condition-coverage="100% (2/2)" />
                        <line number="11" hits="1" branch="true" condition-coverage="100% (1/1)" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void CheckRejectionRow_DoesNotCreditBodyLines()
    {
        // The rejection row (-1) trips the `check` precondition, so the body
        // never runs for it: the check line is reached by both rows, the body
        // line only by the happy row. Counting the rejection row against the
        // body would fabricate line coverage for every guarded function.
        var run = RunSource("Checks.trulic", """
            module Test.CoverageChecks

            error GuardError {
              Negative
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 0 rejects GuardError.Negative
              verify "happy" {
                (5) == 6
              }
              verify "rejects negative" {
                (-1) rejects GuardError.Negative
              }
            {
              return n + 1;
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        // The check line: both rows evaluate it. The body line: the happy row only.
        Assert.Equal(
            new object[]
            {
                (9, 2, 0, 2, 2, CoverageEvidence.ByExample, "9:9:Check:0=ByExample 9:9:Check:1=ByExample"),
                (17, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void BodyRejectRow_WithBranchEvidence_StillCreditsBodyLines()
    {
        // A rejection raised INSIDE the body (a reject statement in a match
        // arm) executes the body: the recorded branch is the evidence, so the
        // rejection row keeps crediting the lines it actually ran.
        var run = RunSource("BodyReject.trulic", """
            module Test.CoverageBodyReject

            error SizeError {
              TooBig
            }

            pure Clamp(n: Integer): Integer
              rejects SizeError
              verify "happy" {
                (5) == 5
              }
              verify "rejects big" {
                (1000) rejects SizeError.TooBig
              }
            {
              match n {
                >= 100 => {
                  reject SizeError.TooBig;
                }
                _ => {
                  return n;
                }
              };
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        // Both arms taken: the rejecting row drove the `>= 100` arm and runs
        // the reject statement; the happy row runs the return arm.
        Assert.Equal(
            new object[]
            {
                (16, 2, 0, 2, 2, CoverageEvidence.ByExample, "16:3:Match:0=ByExample 16:3:Match:1=ByExample"),
                (17, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (18, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (20, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (21, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void GuardThenBlock_EndingInFallThroughMatch_DoesNotGateFollowingLines()
    {
        // The then-block's trailing expression is a statement-shaped match
        // whose wildcard arm falls through (no return), so `return 42` also
        // runs when the guard fires. Treating any trailing expression as an
        // implicit return would gate line 15 on the never-taken else outcome
        // and under-report it as unhit.
        var run = RunSource("FallThrough.trulic", """
            module Test.CoverageFallThrough

            pure Route(n: Integer): Integer
              verify "guard falls through" {
                (500) == 42
              }
            {
              if (n > 100) {
                match n {
                  >= 1000 => {
                    return 1;
                  }
                  _ => {
                    let ignored = n + 1;
                  }
                };
              }
              return 42;
            }
            """);
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (8,3): Route: the false side of `if (n > 100)` (line 8) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested",
            "TRULIC3005 (10,7): Route: arm `>= 1000 => { \u2026 }` (line 10) is reached by no verify row. The inputs (n = 1000) reach it: `trulic compile fix` adds the row `(1000) == ___`, and the expected value is yours to state");

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var byLine = fn.Lines.ToDictionary(l => l.Line);

        Assert.Equal(1, byLine[8].ExampleOutcomes);  // if: then taken only
        Assert.Equal(2, byLine[8].TotalOutcomes);
        Assert.Equal(1, byLine[14].Hits);            // fall-through arm body
        Assert.Equal(1, byLine[18].Hits);            // return 42 after the guard
    }

    [Fact]
    public void InstrumentedCallee_DoesNotAliasCallerBranches()
    {
        // Outer's single verify row executes Inner's match (arm 0) and then
        // Outer's own match (arm 1). Branch ids are unique across the whole
        // project emission; if they were per-function 0-based, Inner's
        // (0, outcome 0) record would alias Outer's branch 0 and falsely mark
        // Outer's first arm as covered. The fixture is arranged so the two
        // functions take DIFFERENT arm indices, making any aliasing visible.
        var run = RunSource("Nested.trulic", """
            module Test.CoverageNested

            pure Inner(n: Integer): Integer
              verify "inner arms" {
                (2) == 20
                (1) == 10
              }
            {
              return match n {
                2 => 20
                1 => 10
                _ => 0
              };
            }

            pure Outer(n: Integer): Integer
              verify "outer one arm" {
                (2) == 120
              }
            {
              let doubled = Inner(n);
              return match doubled {
                10 => 110
                20 => 120
                _ => 100
              };
            }
            """);
        AssertErrorsMatchUntakenOutcomes(
            run,
            IntWitnessOutcome("TRULIC3005 (12,5): Inner: arm `_ => 0` (line 12) is reached by no verify row. ", "n", v => v != 1 && v != 2),
            actual => Assert.Equal("TRULIC3005 (23,5): Outer: arm `10 => 110` (line 23) is reached by no verify row. The inputs (n = 1) reach it: `trulic compile fix` adds the row `(1) == ___`, and the expected value is yours to state", actual),
            IntWitnessOutcome("TRULIC3005 (25,5): Outer: arm `_ => 100` (line 25) is reached by no verify row. ", "n", v => v != 1 && v != 2));

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);

        var outer = coverage.Single(f => f.Target == "Test.CoverageNested.Outer");
        var outerByLine = outer.Lines.ToDictionary(l => l.Line);
        // Exactly one of Outer's three outcomes is covered — arm `20 => 120`.
        Assert.Equal(1, outerByLine[22].ExampleOutcomes);
        Assert.Equal(3, outerByLine[22].TotalOutcomes);
        Assert.Equal(0, outerByLine[23].Hits); // 10 => 110: never taken by Outer's row
        Assert.Equal(1, outerByLine[24].Hits);
        Assert.Equal(0, outerByLine[25].Hits);

        var inner = coverage.Single(f => f.Target == "Test.CoverageNested.Inner");
        var innerByLine = inner.Lines.ToDictionary(l => l.Line);
        // Inner's own two rows cover its first two arms; the wildcard stays
        // untaken. (Outer's transitive execution of Inner is deliberately not
        // credited — coverage counts a function's own verify rows.)
        Assert.Equal(2, innerByLine[9].ExampleOutcomes);
        Assert.Equal(3, innerByLine[9].TotalOutcomes);
        Assert.Equal(0, innerByLine[12].Hits);
    }

    [Fact]
    public void IfAndTable_ReportPerOutcomeCoverage()
    {
        // An if statement with only the then-branch exercised, and a table
        // with two of three rows exercised: condition coverage must count
        // outcomes per decision, and untaken outcome lines must stay at 0.
        var run = RunSource("Mixed.trulic", """
            module Test.CoverageMixed

            pure Cap(n: Integer): Integer
              verify "then only" {
                (15) == 10
              }
            {
              if (n > 10) {
                return 10;
              }
              return n;
            }

            pure Fee(zone: Integer): Integer
              verify "two rows" {
                (1) == 5
                (2) == 5
              }
            {
              return table (zone) {
                (1) => 5
                (2) => 5
                (_) => 12
              };
            }
            """);
        AssertErrorsMatchUntakenOutcomes(
            run,
            IntWitnessOutcome("TRULIC3005 (8,3): Cap: the false side of `if (n > 10)` (line 8) is reached by no verify row. ", "n", v => v <= 10),
            actual => Assert.Equal("TRULIC3005 (23,5): Fee: table row `(_) => 12` (line 23) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested", actual));

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);

        var cap = coverage.Single(f => f.Target == "Test.CoverageMixed.Cap");
        var capByLine = cap.Lines.ToDictionary(l => l.Line);
        // Line 8: if decision — then taken, implicit else never taken (the
        // lone verify input 15 satisfies n > 10), so 1 of 2 outcomes.
        Assert.Equal(1, capByLine[8].ExampleOutcomes);
        Assert.Equal(2, capByLine[8].TotalOutcomes);
        Assert.Equal(1, capByLine[9].Hits);   // return 10; inside then
        Assert.Equal(0, capByLine[11].Hits);  // return n; only reachable via else

        var fee = coverage.Single(f => f.Target == "Test.CoverageMixed.Fee");
        var feeByLine = fee.Lines.ToDictionary(l => l.Line);
        // Line 20: table decision — rows 1 and 2 taken, wildcard row not.
        Assert.Equal(2, feeByLine[20].ExampleOutcomes);
        Assert.Equal(3, feeByLine[20].TotalOutcomes);
        Assert.Equal(1, feeByLine[21].Hits);
        Assert.Equal(1, feeByLine[22].Hits);

        Assert.Equal(0, feeByLine[23].Hits);
    }

    // Line numbers are load-bearing: assertions below reference them.
    private const string GuardedSource = """
        module Test.CoverageGuard

        pure Pick(a: Boolean, b: Boolean): Integer
          verify "guard vetoed at the first conjunct" {
            (false, true) == 0
          }
        {
          return match a {
            _ when a && b => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void GuardedArm_ReportsGuardOutcomeCoverage_GatedOnTheEnclosingChain()
    {
        // #403: a guard is its own decision with a false/true outcome per
        // short-circuit leaf. The single row vetoes the guard at `a`, so `b`
        // is never evaluated: 1 of 4 guard outcomes covered — and the guard is
        // NOT gated behind the arm it failed to select, otherwise its recorded
        // outcome would be invisible and 100% coverage unreachable.
        var run = RunSource("Guarded.trulic", GuardedSource);
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (9,5): Pick: arm `_ when a && b => 1` (line 9) is reached by no verify row. The inputs (a = true, b = true) reach it: `trulic compile fix` adds the row `(true, true) == ___`, and the expected value is yours to state",
            "TRULIC3005 (9,12): Pick: the true side of guard `a` (line 9) is reached by no verify row. The inputs (a = true, b = false) reach it: `trulic compile fix` adds the row `(true, false) == ___`, and the expected value is yours to state",
            "TRULIC3005 (9,17): Pick: the false side of guard `b` (line 9) is reached by no verify row. The inputs (a = true, b = false) reach it: `trulic compile fix` adds the row `(true, false) == ___`, and the expected value is yours to state",
            "TRULIC3005 (9,17): Pick: the true side of guard `b` (line 9) is reached by no verify row. The inputs (a = true, b = true) reach it: `trulic compile fix` adds the row `(true, true) == ___`, and the expected value is yours to state");

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var byLine = fn.Lines.ToDictionary(l => l.Line);

        // Line 9 carries both the guarded arm and its guard: the match's arm-0
        // outcome (untaken) plus the guard's 4 leaf outcomes, of which only
        // "leaf `a` was false" was recorded.
        Assert.True(byLine[9].IsBranchLine);
        Assert.Equal(1, byLine[9].ExampleOutcomes);
        Assert.Equal(4, byLine[9].TotalOutcomes);

        // Line 8 is the match decision: 1 of 2 arms taken.
        Assert.True(byLine[8].IsBranchLine);
        Assert.Equal(1, byLine[8].ExampleOutcomes);
        Assert.Equal(2, byLine[8].TotalOutcomes);
        Assert.Equal(1, byLine[10].Hits);
    }

    // Line numbers are load-bearing: assertions below reference them.
    private const string GuardWithNestedMatchSource = """
        module Test.CoverageGuardNested

        pure Pick(n: Integer, m: Integer): Integer
          verify "both guard polarities" {
            (1, 0) == 1
            (1, 5) == 0
          }
        {
          return match n {
            _ when (match m { 0 => true, 1 => true, _ => false }) => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void GuardAndNestedMatchOnOneLine_BothReportTheirOwnOutcomes()
    {
        // A guard whose whole condition is a `match` puts two decision sites at
        // the same (line, column). Keying coverage by location alone made one
        // shadow the other, so a guard outcome could sit uncovered while the
        // line reported 100%.
        var run = RunSource("GuardNested.trulic", GuardWithNestedMatchSource);
        AssertErrorsMatchUntakenOutcomes(
            run,
            actual =>
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    actual,
                    @"^TRULIC3005 \(10,34\): Pick: arm `1 => true` \(line 10\) is reached by no verify row\. The inputs \(n = (-?\d+), m = 1\) reach it: `trulic compile fix` adds the row `\(\1, 1\) == ___`, and the expected value is yours to state$");
                Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
            });

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        var byLine = fn.Lines.ToDictionary(l => l.Line);

        // Line 9 is the outer match: 2 arms, both taken.
        Assert.True(byLine[9].IsBranchLine);
        Assert.Equal(2, byLine[9].TotalOutcomes);
        Assert.Equal(2, byLine[9].ExampleOutcomes);

        // Line 10 hosts two sites at the same column: the guard (a true/false
        // pair for its single leaf, both taken) and the nested 3-arm match it
        // evaluates (arms 0 and 2 taken). 2 + 3 outcomes, 2 + 2 covered.
        // Keyed by position alone the match shadowed the guard and was then
        // counted twice — 6 outcomes, with the guard's pair invisible.
        Assert.True(byLine[10].IsBranchLine);
        Assert.Equal(5, byLine[10].TotalOutcomes);
        Assert.Equal(4, byLine[10].ExampleOutcomes);
    }

    // ---- #1281: the body-entry record and the three edge rules ----------

    /// <summary>The whole line map, with the counts an Unverified row adds.</summary>
    private static object[] RowPin(FunctionCoverage fn) =>
    [
        .. fn.Lines.Select(l => (object)(
            l.Line, l.Hits, l.UnverifiedHits, l.ExampleOutcomes, l.TotalOutcomes, l.Evidence,
            string.Join(" ", l.Outcomes.Select(o => $"{o.Key.Line}:{o.Key.Column}:{o.Key.Kind}:{o.Key.OutcomeId}={o.Evidence}")))),
    ];

    /// <summary>Each body-entry record of a row, in call order.</summary>
    private static string[] Calls(VerificationResult row) =>
    [
        .. (row.Calls ?? []).Select(c =>
            $"{c.Function}({string.Join(", ", c.Arguments)}) checks={c.ChecksReached} body={c.BodyEntered} line={c.LastLine} {c.Exit} {c.Result}"),
    ];

    private static VerificationResult Row(VerifyRun run, string target, int line) =>
        Assert.Single(run.Results, r => r.TargetFunction == target && r.Line == line && r.Claim == ModuleVcClaim.None);

    [Fact]
    public void CheckLine_IsCreditedOnlyByTheRowsThatReachedIt()
    {
        // Rule 1: the -1 row is rejected by the first clause, so it reaches
        // the first clause's line and not the second; the 500 row reaches
        // both, and only the 5 row begins the body.
        var run = RunSource("CheckCut.trulic", """
            module Test.CoverageCheckCut

            error GateError {
              Negative
              TooBig
            }

            pure Gate(n: Integer): Integer
              rejects GateError
              check n >= 0 rejects GateError.Negative
              check n <= 100 rejects GateError.TooBig
              verify "each clause stops the rows it rejects" {
                (5) == 5
                (-1) rejects GateError.Negative
                (500) rejects GateError.TooBig
              }
            {
              return n;
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (10, 3, 0, 2, 2, CoverageEvidence.ByExample, "10:9:Check:0=ByExample 10:9:Check:1=ByExample"),
                (11, 2, 0, 2, 2, CoverageEvidence.ByExample, "11:9:Check:0=ByExample 11:9:Check:1=ByExample"),
                (18, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
        // The clause that fired is the record's: the last clause reached by
        // a call whose body did not begin.
        Assert.Equal(["Test.CoverageCheckCut.Gate(5) checks=2 body=True line=18 Returned 5"], Calls(Row(run, fn.Target, 13)));
        Assert.Equal(["Test.CoverageCheckCut.Gate(-1) checks=1 body=False line=0 Rejected Negative"], Calls(Row(run, fn.Target, 14)));
        Assert.Equal(["Test.CoverageCheckCut.Gate(500) checks=2 body=False line=0 Rejected TooBig"], Calls(Row(run, fn.Target, 15)));
    }

    [Fact]
    public void RowWhoseInputFailsItsAliasBeforeTheCall_CreditsNoCheckLine()
    {
        // Rule 1, the boundary: `Plus(100)` is 101, which is no Rate, so the
        // row throws before `Share` is called (TRULIC2173 names the input).
        // The row is Unverified and records no call of `Share`, so it credits
        // neither the check line nor the body, in the report or anywhere.
        var config = TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, ConfigSeverityOverride>
            {
                ["TRULIC3003"] = ConfigSeverityOverride.Warning,
            },
        };
        var run = RunSource("AliasBoundary.trulic", """
            module Test.CoverageAliasBoundary

            error RateError {
              OutOfRange
              Zero
            }

            type Rate: Integer
              check value >= 0 && value <= 100 rejects RateError.OutOfRange
              verify "a rate is a percent" {
                (101) rejects RateError.OutOfRange
                (100) == 100
              }

            pure Plus(n: Integer): Integer
              verify "plus" {
                (100) == 101
              }
            {
              return n + 1;
            }

            pure Share(rate: Rate): Integer
              rejects RateError
              check rate.Value > 0 rejects RateError.Zero
              verify "share" {
                (50) == 50
                (0) rejects RateError.Zero
                (Plus(100)) rejects RateError.OutOfRange
              }
            {
              return rate.Value;
            }

            pure RateBoundary(n: Integer): Integer rejects RateError.OutOfRange
              verify "lower bound" {
                (-1) rejects RateError.OutOfRange
                (0) == 0
              }
            { let rate: Rate = n; return n; }
            """, config);
        Assert.Equal(
            ["TRULIC2173 29"],
            TrulicProjectConfigLoader.ApplyOverrides(run.Diagnostics, config)
                .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}"));
        var boundary = Row(run, "Test.CoverageAliasBoundary.Share", 29);
        Assert.Equal(VerificationState.Unverified, boundary.State);
        Assert.Equal(["Test.CoverageAliasBoundary.Plus(100) checks=0 body=True line=20 Returned 101",
            "check:Test.CoverageAliasBoundary.Rate() checks=1 body=False line=0 Returned False"], Calls(boundary));

        var share = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == "Test.CoverageAliasBoundary.Share");

        Assert.Equal(
            new object[]
            {
                (25, 2, 0, 2, 2, CoverageEvidence.ByExample, "25:9:Check:0=ByExample 25:9:Check:1=ByExample"),
                (32, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(share));
    }

    [Fact]
    public void CheckRejectedRow_WhoseCheckCallsAnInstrumentedFunction_CreditsNoBodyLine()
    {
        // Rule 2, the error path: the -1 row's check calls `Sign`, whose
        // decision records a branch, and the check then rejects it. A
        // recorded branch is no sign that `Guarded`'s body ran; the record
        // says it did not.
        var run = RunSource("CheckCallee.trulic", """
            module Test.CoverageCheckCallee

            error GateError {
              Negative
            }

            pure Sign(n: Integer): Integer
              verify "sign" {
                (5) == 1
                (-5) == -1
              }
            {
              if (n < 0) {
                return -1;
              }
              return 1;
            }

            pure Guarded(n: Integer): Integer
              rejects GateError
              check Sign(n) > 0 rejects GateError.Negative
              verify "guarded" {
                (5) == 6
                (-1) rejects GateError.Negative
              }
            {
              return n + 1;
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.NotNull(Row(run, "Test.CoverageCheckCallee.Guarded", 24).BranchPath);

        var guarded = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == "Test.CoverageCheckCallee.Guarded");

        Assert.Equal(
            new object[]
            {
                (21, 2, 0, 2, 2, CoverageEvidence.ByExample, "21:9:Check:0=ByExample 21:9:Check:1=ByExample"),
                (27, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(guarded));
    }

    [Fact]
    public void RejectsRowThatLandsWithoutADecision_CreditsTheBodyLinesItRan()
    {
        // Rule 2: the 101 row passes no decision; its landing at line 22
        // rejects it. It ran lines 21 and 22, and not the return after them.
        var run = RunSource("Landing.trulic", """
            module Test.CoverageLanding

            error RateError {
              OutOfRange
            }

            type Rate: Integer
              check value >= 0 && value <= 100 rejects RateError.OutOfRange
              verify "a rate is a percent" {
                (101) rejects RateError.OutOfRange
                (100) == 100
              }

            pure Percent(n: Integer): Integer
              rejects RateError
              verify "lands or rejects" {
                (50) == 50
                (101) rejects RateError.OutOfRange
              }
            {
              let percent = n;
              let rate: Rate = percent;
              return rate.Value;
            }

            pure RateBoundary(n: Integer): Integer rejects RateError.OutOfRange
              verify "lower bound" {
                (-1) rejects RateError.OutOfRange
                (0) == 0
              }
            { let rate: Rate = n; return n; }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var percent = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == "Test.CoverageLanding.Percent");

        Assert.Equal(
            new object[]
            {
                (21, 2, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (22, 2, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (23, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(percent));
        Assert.Equal(["Test.CoverageLanding.Percent(101) checks=0 body=True line=22 Rejected OutOfRange",
            "check:Test.CoverageLanding.Rate() checks=1 body=False line=0 Returned False"], Calls(Row(run, percent.Target, 18)));
    }

    // Line numbers are load-bearing. `Cap` rejects through its check, which
    // records no branch, so `Twice`'s 300 row passes no decision.
    private const string ThroughCalleeSource = """
        module Test.CoverageThroughCallee

        error LimitError {
          TooBig
        }

        pure Cap(n: Integer): Integer
          rejects LimitError
          check n <= 100 rejects LimitError.TooBig
          verify "cap" {
            (5) == 5
            (500) rejects LimitError.TooBig
          }
        {
          return n;
        }

        pure Twice(n: Integer): Integer
          rejects LimitError
          verify "twice" {
            (2) == 4
            (300) rejects LimitError.TooBig
          }
        {
          let capped = Cap(n);
          return capped * 2;
        }
        """;

    [Fact]
    public void RejectsRowThatRejectsThroughACallee_CreditsTheBodyLinesItRan()
    {
        // Rule 2: the 300 row rejects at line 25, where `Cap` rejects and the
        // `let` hands the rejection on; it never reaches line 26.
        var run = RunSource("ThroughCallee.trulic", ThroughCalleeSource);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(new[] { new BranchStep(0, 0) }, Row(run, "Test.CoverageThroughCallee.Twice", 22).BranchPath);

        var twice = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == "Test.CoverageThroughCallee.Twice");

        Assert.Equal(
            new object[]
            {
                (25, 2, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (26, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(twice));
    }

    [Fact]
    public void EntryRecord_OfACalleeASiblingsRowRan_CarriesItsArgumentsAndResult()
    {
        // The record #1278 reads: `Twice`'s rows run `Cap`, and each call of
        // `Cap` states what it was given, how far it got, and how it left.
        var run = RunSource("ThroughCallee.trulic", ThroughCalleeSource);

        Assert.Equal(
            [
                "Test.CoverageThroughCallee.Twice(2) checks=0 body=True line=26 Returned 4",
                "Test.CoverageThroughCallee.Cap(2) checks=1 body=True line=15 Returned 2",
            ],
            Calls(Row(run, "Test.CoverageThroughCallee.Twice", 21)));
        Assert.Equal(
            [
                "Test.CoverageThroughCallee.Twice(300) checks=0 body=True line=25 Rejected TooBig",
                "Test.CoverageThroughCallee.Cap(300) checks=1 body=False line=0 Rejected TooBig",
            ],
            Calls(Row(run, "Test.CoverageThroughCallee.Twice", 22)));
        // A row of the callee itself records the callee alone.
        Assert.Equal(
            ["Test.CoverageThroughCallee.Cap(500) checks=1 body=False line=0 Rejected TooBig"],
            Calls(Row(run, "Test.CoverageThroughCallee.Cap", 12)));
    }

    [Fact]
    public void EntryRecord_OfAContextualFunction_CarriesItsCapabilities()
    {
        // Review N6: a contextual call's record holds the capabilities it
        // ran with, in declaration order, beside its arguments, so the call
        // can be replayed from its record. A row that states no moment runs
        // with the run's canonical one.
        var run = RunSource("Contextual.trulic", """
            module Test.CoverageContextual

            contextual IsLate(deadline: Instant): Boolean
              using [Moment, CauseId]
              verify "late" {
                ("2026-03-01T00:00:00Z", Moment: "2026-03-02T00:00:00Z") == true
                ("2026-03-01T00:00:00Z") == false
              }
            {
              let cause = CauseId;
              return Moment > deadline;
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        string Record(int line)
        {
            var call = Assert.Single(Row(run, "Test.CoverageContextual.IsLate", line).Calls!);
            return $"{string.Join(", ", call.Arguments)} | {string.Join(", ", call.Capabilities.Select(c => $"{c.Name}={c.Value}"))}";
        }

        Assert.Equal(
            "03/01/2026 00:00:00 +00:00 | Moment=03/02/2026 00:00:00 +00:00, CauseId=00000000-0000-0000-0000-000000000001",
            Record(6));
        Assert.Equal(
            "03/01/2026 00:00:00 +00:00 | Moment=01/01/2026 00:00:00 +00:00, CauseId=00000000-0000-0000-0000-000000000001",
            Record(7));
    }

    // Line numbers are load-bearing. The -5000000000 row takes the then side
    // and overflows at line 10.
    private const string UnverifiedSource = """
        module Test.CoverageUnverified

        pure Square(n: Integer): Integer
          verify "square" {
            (3) == 9
            (-5000000000) == 0
          }
        {
          if (n < 0) {
            let square = n * n;
            return square;
          }
          return n * n;
        }
        """;

    [Fact]
    public void UnverifiedRow_CreditsTheLinesAndOutcomesItRan_AndMeetsNoObligation()
    {
        // Rule 3: the crashed row keeps its path. It credits the then outcome
        // and line 10, where it threw, in the report, and not line 11, which
        // it never reached. Its outcome meets no obligation.
        var run = RunSource("Unverified.trulic", UnverifiedSource);
        AssertErrorsMatchUntakenOutcomes(
            run,
            IntWitnessOutcome("TRULIC3005 (9,14): Square: then branch of `if (n < 0)` (line 9) is reached by no verify row. ", "n", v => v < 0));
        var crashed = Row(run, "Test.CoverageUnverified.Square", 6);
        Assert.Equal(VerificationState.Unverified, crashed.State);
        Assert.Equal(
            ["Test.CoverageUnverified.Square(-5000000000) checks=0 body=True line=10 Threw Arithmetic operation resulted in an overflow."],
            Calls(crashed));

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (9, 1, 1, 1, 2, CoverageEvidence.ByExample, "9:3:If:1=UnverifiedOnly 9:3:If:0=ByExample"),
                (10, 0, 1, 0, 0, CoverageEvidence.UnverifiedOnly, ""),
                (11, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (13, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
        Assert.Equal(
            ["9:If:1 report=True obligation=False", "9:If:0 report=True obligation=True"],
            fn.Outcomes.Select(o => $"{o.Key.Line}:{o.Key.Kind}:{o.Key.OutcomeId} report={o.CountsInReport} obligation={o.MeetsObligation}"));
        Assert.Equal(new EvidenceMix(ByExample: 1, ByProofOnly: 0, SampledOnly: 0, UnverifiedOnly: 1, Dead: 0, None: 0), fn.Mix);
    }

    [Fact]
    public void ReportAndObligationCounts_AreSeparateMembers_ACrashCountsInTheReportOnly()
    {
        // Review N1: each count names its side. The crashed row's outcome
        // (9:If:1) and its line 10 count in the report and meet no
        // obligation; the obligation side lists the outcome as unmet.
        var run = RunSource("Unverified.trulic", UnverifiedSource);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            ["9 reported=2 obliged=1 report=True obligation=True",
             "10 reported=0 obliged=0 report=True obligation=False",
             "11 reported=0 obliged=0 report=False obligation=False",
             "13 reported=0 obliged=0 report=True obligation=True"],
            fn.Lines.Select(l => $"{l.Line} reported={l.ReportedOutcomes} obliged={l.ObligedOutcomes} report={l.CountsInReport} obligation={l.MeetsObligation}"));
        Assert.Equal(
            ["9:If:1 UnverifiedOnly"],
            fn.UnmetObligations().Select(o => $"{o.Key.Line}:{o.Key.Kind}:{o.Key.OutcomeId} {o.Evidence}"));
    }

    [Fact]
    public void ExampleOutcomes_CountsTheRowsOnly_NotTheReportNorTheObligation()
    {
        // Review N9: the third outcome count is the examples' alone. A proof
        // meets the obligation without being an example (Abs line 11), and a
        // crash counts in the report without being either (Square line 9).
        var proven = Assert.Single(TrulicCoverage.Compute(RunSource("Abs.trulic", AbsSource)));
        var crashed = Assert.Single(TrulicCoverage.Compute(RunSource("Unverified.trulic", UnverifiedSource)));

        Assert.Equal(
            ["Abs 11 example=1 obliged=2 reported=2 total=2",
             "Square 9 example=1 obliged=1 reported=2 total=2"],
            new[] { ("Abs", proven, 11), ("Square", crashed, 9) }.Select(c =>
            {
                var line = Assert.Single(c.Item2.Lines, l => l.Line == c.Item3);
                return $"{c.Item1} {line.Line} example={line.ExampleOutcomes} obliged={line.ObligedOutcomes} reported={line.ReportedOutcomes} total={line.TotalOutcomes}";
            }));
    }

    [Fact]
    public void CoberturaReport_CountsAnUnverifiedRowInHits_AndMarksTheUnverifiedOnlyLine()
    {
        var run = RunSource("Unverified.trulic", UnverifiedSource);

        var xml = CoberturaExporter.ToCoberturaXml(TrulicCoverage.Compute(run), _dir);

        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="0.75" branch-rate="1" lines-covered="3" lines-valid="4" branches-covered="2" branches-valid="2" complexity="2" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoverageUnverified" line-rate="0.75" branch-rate="1" complexity="2">
                  <classes>
                    <class name="Test.CoverageUnverified.Square" filename="Unverified.trulic" line-rate="0.75" branch-rate="1" complexity="2">
                      <methods />
                      <lines>
                        <line number="9" hits="2" branch="true" condition-coverage="100% (2/2)" />
                        <line number="10" hits="1" branch="false" unverified="true" />
                        <line number="11" hits="0" branch="false" />
                        <line number="13" hits="1" branch="false" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", new System.Xml.Linq.XText(_dir).ToString(), StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void RowThatReturnsFromAnArm_DoesNotCreditTheLinesAfterTheMatch()
    {
        // The 0 row returns at line 10, inside the first arm; `return 2` is on
        // its decision path but after the statement it left from.
        var run = RunSource("EarlyReturn.trulic", """
            module Test.CoverageEarlyReturn

            pure Route(n: Integer): Integer
              verify "route" {
                (0) == 1
                (7) == 2
              }
            {
              match n {
                0 => {
                  return 1;
                }
                _ => {
                  let other = n;
                }
              };
              return 2;
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (9, 2, 0, 2, 2, CoverageEvidence.ByExample, "9:3:Match:0=ByExample 9:3:Match:1=ByExample"),
                (10, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (11, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (13, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (14, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (17, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void RowThatCallsItsTargetTwice_CreditsOnlyTheLinesOneCallRan()
    {
        // Review B1: the third row runs Route(1), which returns from the arm
        // on line 14, and Route(7), which takes the else side and returns on
        // line 22. Line 20 (`return 2`) is on Route(1)'s side of the `if`,
        // after the statement it returned from, and Route(7) never took
        // that side, so no call ran it. Route(7) is the row's expected side,
        // which credits nothing (review B6): line 22 counts the second row
        // only.
        var run = RunSource("TwoCalls.trulic", """
            module Test.CoverageTwoCalls

            pure Route(n: Integer): Integer
              verify "route" {
                (1) == 1
                (7) == 3
                (1) == it(7) - 2
              }
            {
              if (n < 5) {
                match n {
                  1 => {
                    let one = n;
                    return 1;
                  }
                  _ => {
                    let other = n;
                  }
                };
                return 2;
              }
              return 3;
            }
            """);
        // The `_` arm is left untaken on purpose.
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (16,7): Route: arm `_ => { \u2026 }` (line 16) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested");
        Assert.All(run.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (10, 3, 0, 2, 2, CoverageEvidence.ByExample, "10:3:If:1=ByExample 10:3:If:0=ByExample"),
                (11, 2, 0, 1, 2, CoverageEvidence.ByExample, "11:5:Match:0=ByExample 11:5:Match:1=None"),
                (12, 2, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (13, 2, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (14, 2, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (16, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (17, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (20, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (22, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void RowThatThrowsBeforeADecisionLaterInItsStatement_CreditsNeitherTheDecisionNorItsOutcomes()
    {
        // Review thread 4429899697: the -5000000000 row overflows in `n * n`
        // on line 15, inside the `let` that begins on line 14, before the
        // `match` on line 16 of the same statement runs. The row began the
        // statement, so line 14 counts it; it never reached the match, so
        // neither line 16 nor an arm does.
        var run = RunSource("ThrowMidStatement.trulic", """
            module Test.CoverageThrowMidStatement

            shape Pair {
              Square: Integer
              Sign: Integer
            }

            pure Measure(n: Integer): Integer
              verify "measure" {
                (3) == 10
                (-5000000000) == 0
              }
            {
              let pair = Pair {
                Square: n * n,
                Sign: match n {
                  < 0 => 0 - 1
                  _ => 1
                }
              };
              return pair.Square + pair.Sign;
            }
            """);
        // The `< 0` arm is left untaken on purpose: the row that would take it
        // overflows first.
        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (17,7): Measure: arm `< 0 => 0 - 1` (line 17) is reached by no verify row. The inputs (n = -1) reach it: `trulic compile fix` adds the row `(-1) == ___`, and the expected value is yours to state");
        Assert.Equal(VerificationState.Unverified, Row(run, "Test.CoverageThrowMidStatement.Measure", 11).State);

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (14, 1, 1, 0, 0, CoverageEvidence.ByExample, ""),
                (16, 1, 0, 1, 2, CoverageEvidence.ByExample, "16:11:Match:0=None 16:11:Match:1=ByExample"),
                (17, 0, 0, 0, 0, CoverageEvidence.None, ""),
                (18, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (21, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void RowThatReturnsFromAStatementArm_CreditsTheWholeArmStatement()
    {
        // Review B2: the arm on line 11 is a `return` statement, not a block.
        // The (1, 1) and (1, 2) rows run it through line 16, both outcomes of
        // the inner `match m` on line 12 among it. The arm body is the
        // statement the call left from, so its end is the statement's last
        // line, not its first.
        var run = RunSource("ArmStatement.trulic", """
            module Test.CoverageArmStatement

            pure Pick(n: Integer, m: Integer): Integer
              verify "pick" {
                (1, 1) == 10
                (1, 2) == 20
                (2, 1) == 0
              }
            {
              match n {
                1 => return 0 + match n {
                  _ => match m {
                    1 => 10
                    _ => 20
                  }
                }
                _ => return 0
              };
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.All(run.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));

        var fn = Assert.Single(TrulicCoverage.Compute(run));

        Assert.Equal(
            new object[]
            {
                (10, 3, 0, 2, 2, CoverageEvidence.ByExample, "10:3:Match:0=ByExample 10:3:Match:1=ByExample"),
                (11, 2, 0, 1, 1, CoverageEvidence.ByExample, "11:21:Match:0=ByExample"),
                (12, 2, 0, 2, 2, CoverageEvidence.ByExample, "12:12:Match:0=ByExample 12:12:Match:1=ByExample"),
                (13, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (14, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (17, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void RowThatLeavesFromAMultiLineExpressionArm_CreditsTheWholeArmStatement()
    {
        // Review B2: the `_` arm of the statement match on line 24 is an
        // expression statement over lines 26 to 29, a rejecting call the
        // statement rule propagates. Only the (2, -5) row takes the `_` arm
        // of the `match m` on line 26, on line 28; it then rejects in the
        // call, so the call leaves from the statement that begins on line 26
        // and runs it through line 29.
        var run = RunSource("ArmExpression.trulic", """
            module Test.CoverageArmExpression

            error E { Negative }

            pure Check(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "check" {
                (1) == 1
                (-1) rejects E.Negative
              }
            {
              return n;
            }

            pure Route(n: Integer, m: Integer): Integer
              rejects E
              verify "route" {
                (1, 1) == 1
                (2, 1) == 2
                (2, -5) rejects E.Negative
              }
            {
              match n {
                1 => return 1
                _ => Check(m + match m {
                  1 => 0
                  _ => 1
                })
              };
              return n;
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.All(run.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));

        var fn = Assert.Single(TrulicCoverage.Compute(run), f => f.Target == "Test.CoverageArmExpression.Route");

        Assert.Equal(
            new object[]
            {
                (24, 3, 0, 2, 2, CoverageEvidence.ByExample, "24:3:Match:0=ByExample 24:3:Match:1=ByExample"),
                (25, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (26, 2, 0, 2, 2, CoverageEvidence.ByExample, "26:20:Match:0=ByExample 26:20:Match:1=ByExample"),
                (27, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (28, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
                (31, 1, 0, 0, 0, CoverageEvidence.ByExample, ""),
            },
            RowPin(fn));
    }

    [Fact]
    public void EveryStatementLineTheEmitterStores_HasAStatementEnd()
    {
        // Review B2 sweep: a call's LastLine is a line the emitter stored in
        // `__line`, and the cut reads that statement's end from the map. Each
        // statement position the emitter stores (a block's statements and
        // trailing expression, and each arm body of a match it lowers to a
        // switch statement, nested in an arm or not, of each kind) must be a
        // key, or the cut falls back to the statement's first line.
        var module = Compiler.Syntax.TrulicParser.Parse("""
            module Test.CoverageStatementSweep

            error E { Negative }

            pure Walk(n: Integer, m: Integer): Integer
              rejects E
              verify "walk" {
                (1, 1) == 1
              }
            {
              let a = n + match m {
                _ => 1
              };
              if (n > 0) {
                let b = n;
              }
              match m {
                1 => let c = m + match n {
                  _ => 1
                }
                2 => reject E.Negative
                3 => if (n > 1) {
                  return 3;
                }
                4 => match n {
                  1 => return 4 + match m {
                    _ => 1
                  }
                  _ => n + match m {
                    4 => 1
                    _ => 2
                  }
                }
                _ => {
                  let d = m;
                }
              };
              match n {
                1 => return 1 + match m {
                  _ => 1
                }
                2 => {
                  return 2;
                }
                _ => return match m {
                  1 => 0
                  _ => 1
                }
              };
            }
            """);
        var emitted = string.Join("\n", Compiler.CodeGen.CSharpEmitter.Emit(module, sourceFile: "Sweep.trulic").Select(e => e.SourceText));
        var stored = System.Text.RegularExpressions.Regex.Matches(emitted, @"^\s*__line = (\d+);", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToHashSet();
        // The arm bodies that are not blocks, on lines 18, 21, 22, 25, 26,
        // 29, 39 and 45, are statements the emitter stores.
        Assert.Superset(new HashSet<int> { 18, 21, 22, 25, 26, 29, 39, 45 }, stored);

        var hir = Trulic.Compiler.Hir.HirBinder.Bind([module])[0];
        var body = hir.DeclarationsOf<Trulic.Compiler.Hir.BoundFunctionDecl>().Single().Body!;
        var ends = TrulicCoverage.StatementEnds(body);

        Assert.Empty(stored.Where(line => !ends.ContainsKey(line)).Order());
        Assert.Equal(
            new[] { (11, 12), (17, 35), (18, 19), (25, 31), (26, 27), (29, 31), (38, 47), (39, 40), (45, 47) },
            new[] { 11, 17, 18, 25, 26, 29, 38, 39, 45 }.Select(line => (line, ends[line])));
    }
}
