using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class DocEvidenceIdentityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "trulic-evidence-identity-" + Guid.NewGuid().ToString("N"));

    public DocEvidenceIdentityTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("alias", false)]
    [InlineData("alias", true)]
    [InlineData("shape", false)]
    [InlineData("shape", true)]
    [InlineData("entity", false)]
    [InlineData("entity", true)]
    public void FreshCheckAndSameNamedFunction_KeepDistinctMutationOwners(string kind, bool sameEdit)
    {
        var declaration = kind == "alias" ? "type Pick: Integer\n check value > 0 rejects Fault.Bad"
            : kind + " Pick { Id: Integer\n Value: Integer\n check Value > 0 rejects Fault.Bad }";
        var body = sameEdit ? "return if (n > 0) { 1 } else { 0 };" : "return n + 1;";
        var module = TrulicParser.Parse("module Probe.OwnerIdentity\nerror Fault { Bad }\n" + declaration
            + $"\npure Pick(n: Integer): Integer verify \"one\" {{ (n: 1) == {(sameEdit ? 1 : 2)} }} {{ {body} }}");
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        module = analysis.Modules[0];
        var generated = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module));
        Assert.Equal(3, generated.Count);
        var identities = MutationRatchet.Identities(generated);
        var variants = generated.Select(variant => MutationEvidence.Of(new MutationVariantResult(variant,
            MutationVariantOutcome.DistinguishedByRowFailure, 1, 0, 1, true, true, null), identities[variant], module)).ToArray();
        Assert.Equal(new[] { "check:Probe.OwnerIdentity.Pick", "check:Probe.OwnerIdentity.Pick", "Probe.OwnerIdentity.Pick" },
            variants.Select(v => Assert.Single(v.Owners)));
        var measured = MutationRatchet.Current([module]).ToDictionary(p => p.Key,
            p => p.Value with { Variants = variants.Where(v => v.Subject == p.Key).ToArray(),
                Verdicts = DocMutationCounts.Of(variants.Where(v => v.Subject == p.Key)) });
        var text = MutationRatchet.Write(measured);
        var (stored, problem) = MutationRatchet.Read(text);
        Assert.Null(problem);
        Assert.NotNull(stored);
        Assert.Equal(text, MutationRatchet.Write(stored.Entries));
        var run = new VerifyRun([], []) { Modules = [module], ModulePaths = ["Owner.trulic"], Analysis = analysis };
        var evidence = DocEvidenceEntries.From(run, stored.Entries);
        Assert.Equal(2, evidence.Owners.Count);
        Assert.Equal(new[] { 1, 2 }, evidence.Owners.Values.Select(owner => owner.Mutation!.Variants));
        Assert.Equal(3, evidence.Modules[module.Name].Mutation!.Variants);
        Assert.Equal(3, evidence.Total().Mutation!.Variants);
        Assert.Equal(variants.Select(v => v.Op).Order(), evidence.Owners.Values.SelectMany(owner => owner.Variants!).Select(v => v.Op).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CommandOverloadsAndFacts_RetainTheirOwnMutationLists(bool overloaded)
    {
        var second = overloaded ? "Pay(n: Integer, flag: Boolean) { Open => Paid when n < 0\n Open => Open }" : "";
        var module = TrulicParser.Parse($$"""
            module Probe.TransitionMutationOwners
            union Event { Set(Value: Integer) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                Pay(n: Integer) { Open => Paid when n > 0
                  Open => Open }
                {{second}}
                Event { Set e { _ => Paid when e.Value > 0
                  _ => Open } }
              }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        module = analysis.Modules[0];
        var generated = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module))
            .Where(v => v.Op == MutationOp.RelationalSwap).ToArray();
        Assert.Equal(overloaded ? 3 : 2, generated.Length);
        var identities = MutationRatchet.Identities(generated);
        var projected = generated.Select(v => MutationEvidence.Of(new MutationVariantResult(v,
            MutationVariantOutcome.DistinguishedByRowFailure, 1, 0, 1, true, true, null), identities[v], module)).ToArray();
        const string host = "Probe.TransitionMutationOwners.Status";
        Assert.Equal(overloaded ? new[] { host + ".Pay_0", host + ".Pay_1", host + ".handles:Event" }
            : new[] { host + ".Pay", host + ".handles:Event" }, projected.Select(v => Assert.Single(v.Owners)));
        var entries = MutationRatchet.Current([module]).ToDictionary(p => p.Key, p => p.Value with
        {
            Variants = projected.Where(v => v.Subject == p.Key).ToArray(),
            Verdicts = DocMutationCounts.Of(projected.Where(v => v.Subject == p.Key)),
        });
        var report = DocEvidenceEntries.From(new VerifyRun([], []) { Modules = [module], ModulePaths = ["Owners.trulic"] }, entries);
        Assert.Equal(projected.Length, report.Total().Mutation!.Variants);
        Assert.Equal(projected.Length, report.Owners.Values.Sum(owner => owner.Mutation!.Variants));
        Assert.Equal(projected.Select(v => v.Edit).Order(), report.Owners.Values.SelectMany(owner => owner.Variants!).Select(v => v.Edit).Order());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void TransitionClaimReferences_IdentifyTheRecordedHost(bool sampled, bool warm, bool overloaded)
    {
        // The domain is wide: the sampler draws at random, and a narrow one
        // is missed by every draw under some seeds, which the logic hash sets.
        var condition = sampled ? "n / 2.0 > 0.0" : "n > 0.0";
        var other = overloaded ? "Pay(other: Decimal) { Open => Paid when other > 0.0\n Open => Open }" : "";
        var parameters = overloaded ? "n: Decimal, confirm: Boolean" : "n: Decimal";
        var arguments = overloaded ? "Open, n, true" : "Open, n";
        var source = $$"""
            module Probe.ClaimIdentity
            union Event { Set(Value: Integer) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                {{other}}
                Pay({{parameters}}) {
                  Open => Paid when if ({{condition}}) { true } else { false }
                  Open => Open
                }
                verify "positive" forall (n{{(sampled ? ", scope: SampleScope" : "")}}) where n > 0.0 {{(sampled ? "&& scope.Values == scope.Values" : "")}} {
                  Pay({{arguments}}) == Paid
                }
                Event { Set e { _ => Paid when if (e.Value > 0) { true } else { false }
                  _ => Open } }
                verify "events" { [Event.Set(1)] == Paid
                  [Event.Set(0)] == Open }
              }
            }
            {{(sampled ? "shape SampleScope { Values: List<Integer> }" : "")}}
            """;
        var path = Path.Combine(_directory, "Claim.trulic");
        File.WriteAllText(path, source);
        if (warm) VerifyRunner.RunFiles([path], cacheRoot: _directory);
        var run = VerifyRunner.RunFiles([path], cacheRoot: _directory);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var result = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(!sampled, VerificationStatePolicy.IsProven(result));
        Assert.Equal("Probe.ClaimIdentity.Status", result.TargetFunction);
        Assert.True(run.ClaimOutcomes.ContainsKey(VerifyRun.ClaimKey(result.TargetFunction, result.EntryName)));
        var target = "Probe.ClaimIdentity.Status." + (overloaded ? "Pay_1" : "Pay");
        var coverage = Assert.Single(TrulicCoverage.Compute(run), owner => owner.Target == target);
        var report = DocEvidenceEntries.From(run, null);
        var owner = report.Owners[coverage.Target];
        Assert.Equal(6, owner.Outcomes.Count);
        Assert.Equal(sampled ? new DocCoverageCounts(0, 0, 3, 0, 0, 3) : new DocCoverageCounts(0, 3, 0, 0, 0, 3), owner.Coverage);
        Assert.Equal(coverage.Outcomes.Count(), owner.Outcomes.Count);
        Assert.Equal(coverage.Outcomes.Select(o => o.Evidence.ToString()), owner.Outcomes.Select(o => o.Evidence.ToString()));
        var references = owner.Outcomes.SelectMany(o => o.References).Distinct().ToArray();
        Assert.Equal(new[] { new DocEvidenceReference(result.TargetFunction, result.EntryName, sampled ? DocEvidenceReferenceKind.Sampled : DocEvidenceReferenceKind.Proof) }, references);
        using var json = JsonDocument.Parse(DocRender.Json(run.Modules, run.Analysis!, evidence: report));
        var rendered = Assert.Single(json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray(),
            owner => owner.GetProperty("target").GetString() == target).GetProperty("evidence");
        Assert.Equal(owner.Outcomes.Count, rendered.GetProperty("outcomes").GetArrayLength());
        Assert.All(rendered.GetProperty("outcomes").EnumerateArray().SelectMany(o => o.GetProperty("references").EnumerateArray()),
            reference => Assert.Equal(result.TargetFunction, reference.GetProperty("target").GetString()));
        var factOwner = report.Owners["Probe.ClaimIdentity.Status.handles:Event"];
        Assert.Equal(new DocCoverageCounts(6, 0, 0, 0, 0, 0), factOwner.Coverage);
        var recordedRows = run.Results.Where(RowOutcomes.Ran).Select(row => (row.TargetFunction, row.EntryName)).ToHashSet();
        Assert.All(factOwner.Outcomes.SelectMany(outcome => outcome.References), reference =>
        {
            Assert.Equal(DocEvidenceReferenceKind.Row, reference.Kind);
            Assert.Contains((reference.Target, reference.Entry), recordedRows);
        });
        Assert.All(report.Owners.Where(pair => pair.Key != target).SelectMany(pair => pair.Value.Outcomes)
            .SelectMany(outcome => outcome.References), reference => Assert.Equal(DocEvidenceReferenceKind.Row, reference.Kind));
        var states = Enum.GetValues<VerificationState>();
        Assert.Equal(4, states.Length);
        foreach (var state in states)
        {
            var changed = run with { Results = run.Results.Select(row => row == result ? row with { State = state } : row).ToArray() };
            var changedOwner = DocEvidenceEntries.From(changed, null).Owners[coverage.Target];
            Assert.Equal(state == VerificationState.Verified ? owner.Coverage : new DocCoverageCounts(0, 0, 0, 0, 0, 6), changedOwner.Coverage);
            Assert.Equal(state == VerificationState.Verified ? 3 : 0, changedOwner.Outcomes.Sum(o => o.References.Count));
        }
    }

    [Theory]
    [InlineData("facts")]
    [InlineData("named")]
    [InlineData("unionSample")]
    public void UnsupportedTransitionClaims_DoNotInventProofOrSampleReferences(string route)
    {
        var assertion = route == "facts" ? "[Event.Set(n)] == Paid" : route == "named" ? "Pay(state: Open, n: n) == Paid" : "Pay(state, n) == Paid";
        var bindings = route == "unionSample" ? "state, n, scope: SampleScope" : "n: Decimal";
        var path = Path.Combine(_directory, "Refused.trulic");
        File.WriteAllText(path, $$"""
            module Probe.RefusedClaimIdentity
            union Event { Set(Value: Decimal) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                Pay(n: Decimal) { Open => Paid when n / 2.0 > 0.0
                  Open => Open }
                Event { Set e { _ => Paid when if (e.Value > 0.0) { true } else { false }
                  _ => Open } }
                verify "positive" forall ({{bindings}}) where n >= 2.0 && n < 10.0 {{(route == "unionSample" ? "&& scope.Values == scope.Values" : "")}} { {{assertion}} }
              }
            }
            shape SampleScope { Values: List<Integer> }
            """);
        var run = VerifyRunner.RunFiles([path]);
        if (route is "facts" or "named")
        {
            Assert.Equal(new[] { route == "facts" ? "TRULIC1001" : "TRULIC2128" }, run.Diagnostics
                .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
            Assert.Empty(run.Results);
            Assert.Empty(TrulicCoverage.ClaimCredits(run));
            return;
        }
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Refused, claim.State);
        Assert.Empty(TrulicCoverage.ClaimCredits(run));
        var report = DocEvidenceEntries.From(run, null);
        Assert.Equal(2, report.Owners.Count);
        Assert.All(report.Owners.Values.SelectMany(owner => owner.Outcomes), outcome => Assert.Empty(outcome.References));
        Assert.Equal(new DocCoverageCounts(0, 0, 0, 0, 0, 10), report.Total().Coverage);
    }

    [Fact]
    public void ClaimCredit_DefaultHostAndRecordedHost_AreSeparateFromTheCreditedTarget()
    {
        var original = new ClaimCredit("M.Function", null, false) { Name = "forall_Function_claim" };
        Assert.Equal(original.Target, original.ClaimTarget);
        var forwarded = original with { Target = "M.Command" };
        Assert.Equal("M.Function", forwarded.ClaimTarget);
        Assert.Equal("M.Command", forwarded.Target);
        Assert.Equal("forall_Function_claim", forwarded.Name);
    }

    [Theory]
    [InlineData("shape", false)]
    [InlineData("shape", true)]
    [InlineData("entity", false)]
    [InlineData("entity", true)]
    [InlineData("whole", false)]
    [InlineData("whole", true)]
    [InlineData("creation", false)]
    [InlineData("creation", true)]
    public void ClaimHostKinds_PreserveSupportedCreditAndExplicitRefusals(string kind, bool sampled)
    {
        var record = kind != "creation";
        var host = record ? "Item" : "Status";
        // The domain is wide: the sampler draws at random, and a narrow one
        // is missed by every draw under some seeds, which the logic hash sets.
        var condition = sampled ? "n / 2.0 > 0.0" : "n > 0.0";
        var sourceState = kind == "creation" ? "init" : kind == "whole" ? "_" : "Open";
        var target = kind == "whole" ? "with { State: Status.Paid }" : "Paid";
        var fallback = kind == "creation" ? "init => Open" : kind == "whole" ? "_ => unchanged" : "Open => Open";
        var input = kind == "entity" ? "Item { Id: 1, State: Status.Open }, n" : record ? "Item { State: Status.Open }, n" : "n";
        var expected = record ? "is { State: Status.Paid }" : "== Paid";
        var transitions = $$"""
            transitions {{(record && kind != "whole" ? "on State" : "")}} {
              Pay(n: Decimal) { {{sourceState}} => {{target}} when if ({{condition}}) { true } else { false }
                {{fallback}} }
              verify "positive" forall (n: Decimal{{(sampled ? ", scope: SampleScope" : "")}}) where n >= 2.0 && n < 10.0 {{(sampled ? "&& scope.Values == scope.Values" : "")}} { Pay({{input}}) {{expected}} }
            }
            """;
        var declaration = record ? "union Status { Open\n Paid }\n" + (kind == "entity" ? "entity" : "shape")
            + " Item { " + (kind == "entity" ? "Id: Integer\n" : "") + "State: Status\n" + transitions + "}"
            : "union Status { Open\n Paid\n" + transitions + "}";
        var path = Path.Combine(_directory, "Hosts.trulic");
        File.WriteAllText(path, "module Probe.ClaimHosts\n" + declaration + (sampled ? "\nshape SampleScope { Values: List<Integer> }\n" : ""));
        var run = VerifyRunner.RunFiles([path]);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        if (sampled && record)
        {
            Assert.Equal(VerificationState.Refused, claim.State);
            Assert.Empty(TrulicCoverage.ClaimCredits(run));
            var refused = Assert.Single(DocEvidenceEntries.From(run, null).Owners).Value;
            Assert.Equal(new DocCoverageCounts(0, 0, 0, 0, 0, 6), refused.Coverage);
            Assert.All(refused.Outcomes, outcome => Assert.Empty(outcome.References));
            return;
        }
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Equal(!sampled, VerificationStatePolicy.IsProven(claim));
        Assert.Equal("Probe.ClaimHosts." + host, claim.TargetFunction);
        var credits = Assert.Single(TrulicCoverage.ClaimCredits(run));
        Assert.Equal(claim.TargetFunction + ".Pay", credits.Target);
        Assert.Equal(claim.TargetFunction, credits.ClaimTarget);
        var owner = DocEvidenceEntries.From(run, null).Owners[credits.Target];
        Assert.Equal(6, owner.Outcomes.Count);
        Assert.Equal(sampled ? new DocCoverageCounts(0, 0, 3, 0, 0, 3) : new DocCoverageCounts(0, 3, 0, 0, 0, 3), owner.Coverage);
        Assert.Equal(new[] { new DocEvidenceReference(claim.TargetFunction, claim.EntryName, sampled ? DocEvidenceReferenceKind.Sampled : DocEvidenceReferenceKind.Proof) },
            owner.Outcomes.SelectMany(outcome => outcome.References).Distinct());
    }

    [Fact]
    public void MutationOwnerGrid_BoundsTheExistingSubjectPopulation()
    {
        Assert.Equal(new[] { "Unknown", "Function", "TypeAlias", "Shape", "Entity", "Union" }, Enum.GetNames<MutationSubjectKind>());
        var module = TrulicParser.Parse("module Probe.UnknownOwner pure F(n: Integer): Integer verify \"one\" { (1) == 2 } { return n + 1; }");
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
        var variant = Assert.Single(MutationVariantGenerator.Generate(module));
        Assert.Equal(new[] { "Probe.UnknownOwner.F" }, MutationEvidence.Owners(module, variant with { SubjectKind = MutationSubjectKind.Unknown }));
    }

    [Theory]
    [InlineData("alias")]
    [InlineData("shape")]
    [InlineData("entity")]
    public void CheckRejectionPayloads_UseTheSameCanonicalOwnerAsTheirCondition(string kind)
    {
        var declaration = kind == "alias" ? "type Pick: Integer\n check value > 0 rejects Fault.Bad(value + 1)"
            : kind + " Pick { Id: Integer\n Value: Integer\n check Value > 0 rejects Fault.Bad(Value + 1) }";
        var module = TrulicParser.Parse("module Probe.RejectionOwner\nerror Fault { Bad(Value: Integer)\n Other(Value: Integer) }\n"
            + declaration + "\npure Pick(n: Integer): Integer verify \"one\" { (n: 1) == 2 } { return n + 1; }");
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
        var generated = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module));
        var identities = MutationRatchet.Identities(generated);
        var entries = generated.Select(v => MutationEvidence.Of(new MutationVariantResult(v,
            MutationVariantOutcome.DistinguishedByRowFailure, 1, 0, 1, true, true, null), identities[v], module)).ToArray();
        Assert.Equal(5, entries.Length);
        Assert.Equal(new[] { "ArithmeticSwap", "CheckOperandDrop", "RejectionKindSwap", "RelationalSwap" }, entries
            .Where(v => v.Owners.Contains("check:Probe.RejectionOwner.Pick")).Select(v => v.Op).Order());
        Assert.Single(entries, v => v.Owners.SequenceEqual(new[] { "Probe.RejectionOwner.Pick" }));
    }
}
