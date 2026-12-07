using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class ListBuilderProofTests
{
    public static IEnumerable<object[]> Cells =>
        from route in ListLandingFixture.Routes
        from form in ListLandingFixture.Forms
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks };

    private static VerifyRun Run(string source, params string[] analysisCodes)
    {
        var module = TrulicParser.Parse(source);
        Assert.Equal(analysisCodes, SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        var dir = Path.Combine(Path.GetTempPath(), "trulic-q1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "Main.trulic"), source);
            return VerifyRunner.Run(dir);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void UncarriedChecks_KeepExactOuterAndElementObligations(string route, string form, string checks)
    {
        var run = Run(ListLandingFixture.Source(route, form, checks));
        var outer = checks is "outer" or "both" ? (form == "branch" ? 2 : 1) : 0;
        var stored = checks is "element" or "both" && form is "stored" or "parameter-add" or "mixed-receiver" ? 1 : 0;
        var parts = checks is "element" or "both" ? ListLandingFixture.Parts(form) : 0;
        var proven = checks is "element" or "both" && form == "chain" ? 1 : 0;
        var claims = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.AliasLanding).ToArray();
        Assert.Equal(outer + stored + parts, claims.Length);
        Assert.Equal(outer + stored, claims.Count(r => r.State == VerificationState.Refused));
        Assert.Equal(parts - proven, claims.Count(r => r.State == VerificationState.Failed));
        Assert.Equal(proven, claims.Count(r => r.State == VerificationState.Verified));
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(Enumerable.Repeat("TRULIC3020", claims.Length - proven), errors.Select(d => d.Code));
        Assert.Equal(claims.Where(r => r.State != VerificationState.Verified).Select(r => (r.Line, r.Column)).Order(), errors.Select(d => (d.Location.Line, d.Location.Column)).Order());
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("add")]
    [InlineData("repeat")]
    [InlineData("chain")]
    [InlineData("branch-receiver")]
    [InlineData("branch")]
    [InlineData("mixed-receiver")]
    [InlineData("stored")]
    [InlineData("parameter-add")]
    public void CarriedChecks_ExecuteBothChannels_AndStillNeedTheirRows(string form)
    {
        foreach (var route in new[] { "context", "named", "holder" })
        {
            var source = ListLandingFixture.Source(route, form, "outer", "carried");
            var run = Run(source);
            var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.Empty(errors);
            Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3003");
            var rows = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.None).ToArray();
            Assert.Equal(3, rows.Length);
            Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
            var missing = Run(ListLandingFixture.Source(route, form, "outer", "missing"), "TRULIC3002");
            Assert.Equal(new[] { "TRULIC3002" }, missing.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
            Assert.DoesNotContain(missing.Diagnostics, d => d.Code == "TRULIC3003");
        }
    }

    [Fact]
    public void AGuardProvesAStoredList_ButDoesNotPretendToEncodeALiteral()
    {
        var stored = ListLandingFixture.Source("context", "stored", "outer")
            .Replace("error E", "error Guard { Short }\nerror E", StringComparison.Ordinal)
            .Replace("value.Length > 1 && value[0].N > 0", "value.Length > 1", StringComparison.Ordinal)
            .Replace("([BA(B { N: 0 }), BA(B { N: 7 })]) rejects E.Bad", "([]) rejects E.Bad", StringComparison.Ordinal)
            .Replace("verify \"first result\"", "rejects Guard.Short\n  check xs.Length > 1 rejects Guard.Short\n  verify \"guard failure\" { (B { N: 3 }, B { N: 7 }, [], true) rejects Guard.Short }\n  verify \"first result\"", StringComparison.Ordinal);
        var proven = Run(stored);
        Assert.DoesNotContain(proven.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var landing = Assert.Single(proven.Results, r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.AliasLanding);
        Assert.Equal(VerificationState.Verified, landing.State);
        var literal = ListLandingFixture.Source("context", "literal", "outer")
            .Replace("error E", "error Guard { Short }\nerror E", StringComparison.Ordinal)
            .Replace("verify \"first result\"", "rejects Guard.Short\n  check b.N > 0 && c.N > 0 rejects Guard.Short\n  verify \"first guard\" { (B { N: 0 }, B { N: 7 }, [], true) rejects Guard.Short }\n  verify \"second guard\" { (B { N: 3 }, B { N: 0 }, [], true) rejects Guard.Short }\n  verify \"first result\"", StringComparison.Ordinal);
        var refused = Run(literal);
        Assert.Equal(new[] { "TRULIC3020" }, refused.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Equal(VerificationState.Refused, Assert.Single(refused.Results, r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.AliasLanding).State);
    }
    public static IEnumerable<object[]> WrittenCells =>
        from route in new[] { "context", "holder", "let" }
        from checks in ListLandingFixture.Checks
        from flow in new[] { "direct", "branch", "nested" }
        select new object[] { route, checks, flow };
    [Theory]
    [MemberData(nameof(WrittenCells))]
    public void WrittenMap_ExposesEveryStoredObligation(string route, string checks, string flow)
    {
        var run = Run(TypedContainerFixture.Source(route, "map", checks, flow: flow));
        var count = (flow == "branch" ? 2 : 1) * (checks == "both" ? 2 : 1);
        var claims = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.AliasLanding).ToArray();
        Assert.Equal(count, claims.Length);
        Assert.All(claims, r => Assert.Equal(VerificationState.Refused, r.State));
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(Enumerable.Repeat("TRULIC3020", count), errors.Select(d => d.Code));
        Assert.Equal(claims.Select(r => (r.Line, r.Column)).Order(), errors.Select(d => (d.Location.Line, d.Location.Column)).Order());
    }
    [Theory]
    [InlineData("explicit")]
    [InlineData("context")]
    [InlineData("qualified")]
    [InlineData("named")]
    [InlineData("holder")]
    [InlineData("let")]
    public void WrittenMap_CarriedOuterCheckNeedsItsRow(string route)
    {
        var run = Run(TypedContainerFixture.Source(route, "map", "outer", "carried"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3003");
        var rows = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.None).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
        var missing = Run(TypedContainerFixture.Source(route, "map", "outer", "missing"), "TRULIC3002");
        Assert.Equal(new[] { "TRULIC3002" }, missing.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.DoesNotContain(missing.Diagnostics, d => d.Code == "TRULIC3003");
    }

    [Theory]
    [InlineData("empty-map", "outer")]
    [InlineData("empty-map", "element")]
    [InlineData("empty-map", "both")]
    [InlineData("empty-list", "outer")]
    [InlineData("empty-list", "element")]
    [InlineData("empty-list", "both")]
    public void WrittenEmptyContainers_KeepTheirProofObligations(string form, string checks)
    {
        var run = Run(TypedContainerFixture.Source("context", form, checks));
        var count = checks == "both" ? 2 : 1;
        var claims = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.AliasLanding).ToArray();
        Assert.Equal(count, claims.Length);
        Assert.All(claims, r => Assert.Equal(VerificationState.Refused, r.State));
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(Enumerable.Repeat("TRULIC3005", checks == "both" ? 3 : 2).Concat(Enumerable.Repeat("TRULIC3020", count)).Order(), errors.Select(d => d.Code).Order());
        Assert.Equal(claims.Select(r => (r.Line, r.Column)).Order(), errors.Where(d => d.Code == "TRULIC3020").Select(d => (d.Location.Line, d.Location.Column)).Order());
    }

    public static IEnumerable<object[]> ReceiverCells =>
        from route in new[] { "context", "holder", "let" }
        from form in MapReceiverFixture.Forms.Where(f => f != "mixed")
        from checks in ListLandingFixture.Checks
        select new object[] { route, form, checks };
    [Theory]
    [MemberData(nameof(ReceiverCells))]
    public void WrittenMapReceiver_OnlyRealCallsOweStoredChecks(string route, string form, string checks)
    {
        var run = Run(MapReceiverFixture.Source(route, form, checks));
        var count = (checks is "outer" or "both" ? 1 : 0)
            + (checks is "element" or "both" ? (form == "chain" ? 2 : 1) : 0);
        var claims = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.AliasLanding).ToArray();
        Assert.Equal(count, claims.Length);
        Assert.All(claims, r => Assert.Equal(VerificationState.Refused, r.State));
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(Enumerable.Repeat("TRULIC3020", count), errors.Select(d => d.Code));
        Assert.Equal(claims.Select(r => (r.Line, r.Column)).Order(), errors.Select(d => (d.Location.Line, d.Location.Column)).Order());
    }
    [Theory]
    [InlineData("context")]
    [InlineData("holder")]
    [InlineData("let")]
    public void WrittenMapReceiver_CarriedOuterCheckStillNeedsItsRow(string route)
    {
        var run = Run(MapReceiverFixture.Source(route, "direct", "outer", "carried"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Code == "TRULIC3003");
        var rows = run.Results.Where(r => r.TargetFunction == "Test.ListLanding.F" && r.Claim == ModuleVcClaim.None).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
        var missing = Run(MapReceiverFixture.Source(route, "direct", "outer", "missing"), "TRULIC3002");
        Assert.Equal(new[] { "TRULIC3002" }, missing.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.DoesNotContain(missing.Diagnostics, d => d.Code == "TRULIC3003");
    }
    [Fact]
    public void RestatedGuard_ProvesCompletedSetWithoutAReceiverRefusal()
    {
        var path = Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src", "Trulic.Compiler.Tests.E2E", "probes", "1517-r3-map-set-guard", "Main.trulic");
        var run = Run(File.ReadAllText(path));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claims = run.Results.Where(r => r.TargetFunction == "Test.R301l.F" && r.Claim == ModuleVcClaim.AliasLanding).ToArray();
        Assert.Equal(VerificationState.Verified, Assert.Single(claims).State);
        Assert.Equal(5, run.Results.Count(r => r.State == VerificationState.Verified));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
