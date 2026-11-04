using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class TransitionOutcomeReachabilityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-owner-domain-").FullName;

    public void Dispose() { Directory.Delete(_dir, recursive: true); GC.SuppressFinalize(this); }

    private VerifyRun Run(string source)
    {
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var path = Path.Combine(_dir, "Owner.trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles([path]);
    }

    [Theory]
    [InlineData(false, "true", true, false)]
    [InlineData(true, "true", true, false)]
    [InlineData(false, "n > 0", false, false)]
    [InlineData(true, "n > 0", false, false)]
    [InlineData(false, "if (n > 0) { true } else { true }", true, true)]
    [InlineData(true, "if (n > 0) { true } else { true }", true, true)]
    public void Checks_AskTheirExecutionDomain_WithoutAssumingTheirCondition(bool fact, string condition, bool dead, bool nested)
    {
        var entry = fact ? "Ev { A evt: _ => Paid\n check " + condition.Replace("n", "evt.N", StringComparison.Ordinal) + " rejects Fault.Bad }"
            : "Go(n: Integer): Open => Paid\n check " + condition + " rejects Fault.Bad";
        var row = fact ? "[Ev.A(1)] from Open == Paid" : "Go(Open, 1) == Paid";
        var run = Run($$"""
            module Test.OwnerDomain
            error Fault { Bad }
            union Ev { A(N: Integer) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                {{entry}}
                verify "row" { {{row}} }
              }
            }
            """);
        Assert.Equal(VerificationState.Verified, Assert.Single(run.Results, RowOutcomes.Ran).State);
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(fact ? "Test.OwnerDomain.Status.handles:Ev" : "Test.OwnerDomain.Status.Go", owner.Target);
        Assert.Equal(nested ? 5 : 3, owner.Outcomes.Count());
        Assert.Equal(dead ? new[] { "Check/0" } : [], owner.Outcomes.Where(o => o.Evidence == CoverageEvidence.Dead).Select(o => o.Key.Kind + "/" + o.Key.OutcomeId));
        Assert.Equal(nested ? new[] { "If/0" } : dead ? [] : new[] { "Check/0" },
            owner.UnmetObligations().Select(o => o.Key.Kind + "/" + o.Key.OutcomeId));
        Assert.Equal(dead ? new[] { DiagnosticCodes.UnreachableOutcome } : [],
            run.Diagnostics.Where(d => d.Code == DiagnosticCodes.UnreachableOutcome).Select(d => d.Code));
        Assert.Equal(nested ? 1 : dead ? 0 : 1, run.Diagnostics.Count(d => d.Code == DiagnosticCodes.UntakenOutcome));
    }

    [Theory]
    [InlineData("A(1)", true, false)]
    [InlineData("A(1)", false, true)]
    [InlineData("Ev.A(1)", true, true)]
    public void FactIdentity_UsesTheExecutedVariant(string head, bool shadowed, bool takesA)
    {
        var function = shadowed ? "pure A(n: Integer): Ev verify \"B\" { (1) is Ev.B { N: 1 } } { return Ev.B { N: n }; }" : "";
        var run = Run($$"""
            module Test.FactIdentity
            union Ev { A(N: Integer)
              B(N: Integer) }
            shape Ledger {
              Total: Integer
              transitions {
                init { Total: 0 }
                Ev {
                  A evt: _ => with { Total: Total + evt.N }
                  B evt: _ => with { Total: Total - evt.N }
                }
                verify "row" { [{{head}}] is { Total: {{(takesA ? 1 : -1)}} } }
              }
            }
            {{function}}
            """);
        Assert.All(run.Results.Where(RowOutcomes.Ran), result => Assert.Equal(VerificationState.Verified, result.State));
        Assert.Equal(shadowed ? 2 : 1, run.Results.Count(RowOutcomes.Ran));
        var owner = Assert.Single(TrulicCoverage.Compute(run), o => o.Target == "Test.FactIdentity.Ledger.handles:Ev");
        Assert.Equal(new[] { takesA, !takesA }, owner.Outcomes.Select(o => o.MeetsObligation));
        Assert.All(owner.Outcomes, o => Assert.NotEqual(CoverageEvidence.Dead, o.Evidence));
        Assert.Equal(new[] { takesA ? 10 : 9 }, owner.UnmetObligations().Select(o => o.Key.Line));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void GuardAndArrowReachability_KeepLiveUntakenSides(bool fact, bool impossible)
    {
        var value = fact ? "evt.N" : "n";
        var state = fact ? "_" : "Open";
        var arrows = state + " => Paid when " + value + " > 0 && " + value + (impossible ? " < 0" : " < 10") + "\n " + state + " => Paid";
        var entry = fact ? "Ev { A evt { " + arrows + " } }" : "Go(n: Integer) { " + arrows + " }";
        var run = Run($$"""
            module Test.ArrowDomain
            union Ev { A(N: Integer) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                {{entry}}
                verify "row" { {{(fact ? "[Ev.A(0)] from Open" : "Go(Open, 0)")}} == Paid }
              }
            }
            """);
        Assert.Equal(VerificationState.Verified, Assert.Single(run.Results, RowOutcomes.Ran).State);
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(6, owner.Outcomes.Count());
        Assert.Equal(impossible ? new[] { "Arrow/0", "Guard/3" } : [],
            owner.Outcomes.Where(o => o.Evidence == CoverageEvidence.Dead).Select(o => o.Key.Kind + "/" + o.Key.OutcomeId).OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(impossible ? 2 : 4, owner.UnmetObligations().Count());
        var findings = run.Diagnostics.Where(d => d.Code == DiagnosticCodes.UnreachableOutcome).ToArray();
        Assert.Equal(impossible ? 1 : 0, findings.Length);
        if (impossible) Assert.Equal((fact ? "Status.handles:Ev" : "Status.Go")
            + ": arrow (line 8) is unreachable: the condition on line 8 leaves no input for it. Remove it.", findings[0].Message);
    }

    [Fact]
    public void AnOtherwiseNoLegalInputTakes_IsDead()
    {
        var run = Run("""
            module Test.OtherwiseDomain
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Go(n: Integer) {
                  Open => Paid when n >= 0
                  Open => Paid when n < 0
                  otherwise rejects Fault.Bad
                }
                verify "both" { Go(Open, 1) == Paid
                  Go(Open, -1) == Paid }
              }
            }
            """);
        var owner = Assert.Single(TrulicCoverage.Compute(run));
        Assert.Equal(7, owner.Outcomes.Count());
        Assert.Equal(new[] { "Guard/0", "Otherwise/0" }, owner.Outcomes.Where(o => o.Evidence == CoverageEvidence.Dead)
            .Select(o => o.Key.Kind + "/" + o.Key.OutcomeId).OrderBy(key => key, StringComparer.Ordinal));
        Assert.Empty(owner.UnmetObligations());
        Assert.Equal(new[] { "TRULIC3022", "TRULIC3022" }, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
    }

    [Theory]
    [InlineData("shape", false)]
    [InlineData("shape", true)]
    [InlineData("entity", false)]
    [InlineData("entity", true)]
    [InlineData("creation", false)]
    [InlineData("creation", true)]
    [InlineData("inherited", false)]
    [InlineData("inherited", true)]
    public void CommandRoutes_ShareDeadAndLiveCheckSemantics(string route, bool constant)
    {
        var condition = constant ? "true" : "n > 0";
        var arrow = route == "inherited" ? "" : ": " + (route == "creation" ? "init" : "Open") + " => Paid";
        var item = route == "entity" ? "Item { Id: 1, State: Status.Open }" : "Item { State: Status.Open }";
        var row = route == "creation" ? "Go(1) == Paid" : "Go(" + item + ", 1) is { State: Status.Paid }";
        var block = "transitions " + (route == "creation" ? "" : "on State ") + "{\n Go(n: Integer)" + arrow
            + "\n check " + condition + " rejects Fault.Bad\n verify \"row\" { " + row + " }\n}";
        var declaration = route == "creation" ? "union Status { Open\n Paid\n" + block + "}"
            : "union Status { Open\n Paid\n" + (route == "inherited" ? "transitions { Go: Open => Paid }" : "") + "}\n"
                + (route == "entity" ? "entity" : "shape") + " Item {\n" + (route == "entity" ? "Id: Integer\n" : "")
                + "State: Status\n" + block + "}";
        var run = Run("module Test.Routes\nerror Fault { Bad }\n" + declaration);
        Assert.Equal(VerificationState.Verified, Assert.Single(run.Results, RowOutcomes.Ran).State);
        var owner = Assert.Single(TrulicCoverage.Compute(run), o => o.Target == "Test.Routes." + (route == "creation" ? "Status" : "Item") + ".Go");
        Assert.Equal(3, owner.Outcomes.Count());
        Assert.Equal(constant ? new[] { "Check/0" } : [], owner.Outcomes.Where(o => o.Evidence == CoverageEvidence.Dead)
            .Select(o => o.Key.Kind + "/" + o.Key.OutcomeId));
        Assert.Equal(constant ? 0 : 1, owner.UnmetObligations().Count());
        Assert.Equal(constant ? new[] { "TRULIC3022" } : new[] { "TRULIC3005" },
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
    }

    public static TheoryData<bool, string, bool> EntryDomains
    {
        get
        {
            var cases = new TheoryData<bool, string, bool>();
            foreach (var fact in new[] { false, true })
                foreach (var domain in new[] { "alias", "guard", "earlier-check", "record" })
                    foreach (var nested in new[] { false, true }) cases.Add(fact, domain, nested);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(EntryDomains))]
    public void CheckEntryDomain_ComesFromActualInputsAndEarlierDecisions(bool fact, string domain, bool nested)
    {
        var value = domain == "record" ? "Count" : fact ? "evt.N" : "n";
        var alias = domain == "alias" ? "type Positive: Integer check value > 0 rejects Fault.Bad verify \"both\" { (1) == 1\n (0) rejects Fault.Bad }" : "";
        var inputType = domain == "alias" ? "Positive" : "Integer";
        var guard = domain == "guard" ? " when " + value + " > 0" : "";
        var earlier = domain == "earlier-check" ? "check " + value + " > 0 rejects Fault.Bad\n" : "";
        var condition = nested ? "if (" + value + " > 0) { true } else { false }" : value + " > 0";
        var arrow = "_ => with { Count: Count }" + guard + "\n " + earlier + "check " + condition + " rejects Fault.Bad";
        var entry = fact ? "Ev { A evt { " + arrow + (domain == "guard" ? "\n _ => unchanged" : "") + " } }"
            : "Go(n: " + inputType + ") { " + arrow + (domain == "guard" ? "\n _ => unchanged" : "") + " }";
        var row = fact ? "[Ev.A(1)] is { Count: 1 }" : "Go(Item { Count: 1 }, 1) is { Count: 1 }";
        var run = Run($$"""
            module Test.EntryDomain
            error Fault { Bad }
            {{alias}}
            union Ev { A(N: {{inputType}}) }
            shape Item {
              Count: Integer
              {{(domain == "record" ? "check Count > 0 rejects Fault.Bad" : "")}}
              transitions {
                init { Count: 1 }
                {{entry}}
                verify "row" { {{row}} }
              }
            }
            """);
        var owner = Assert.Single(TrulicCoverage.Compute(run), o => o.Target == "Test.EntryDomain.Item." + (fact ? "handles:Ev" : "Go"));
        Assert.Equal((domain == "guard" ? 6 : domain == "earlier-check" ? 5 : 3) + (nested ? 2 : 0), owner.Outcomes.Count());
        Assert.Equal(nested ? new[] { "Check/0", "If/0" } : new[] { "Check/0" },
            owner.Outcomes.Where(o => o.Evidence == CoverageEvidence.Dead).Select(o => o.Key.Kind + "/" + o.Key.OutcomeId).OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(domain is "guard" or "earlier-check" ? 1 : 0, owner.UnmetObligations().Count());
        Assert.Equal(nested ? 2 : 1, run.Diagnostics.Count(d => d.Code == DiagnosticCodes.UnreachableOutcome));
        if (domain is "alias" or "record")
        {
            var input = Assert.Single(TrulicCoverage.Compute(run), o => o.Target.StartsWith("check:", StringComparison.Ordinal));
            Assert.Equal(2, input.Outcomes.Count());
            Assert.DoesNotContain(input.Outcomes, o => o.Evidence == CoverageEvidence.Dead);
        }
    }
}
