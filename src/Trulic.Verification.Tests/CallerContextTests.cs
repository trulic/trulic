using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Verification.Coverage;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class CallerContextTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-caller-context-" + Guid.NewGuid().ToString("N"));
    private const string Lib = """
        module Gate.Lib
        pure Clamp(n: Integer): Integer verify "own" { (5) == 5 } {
          if (n < 0) { return 0; }
          if (n > 100) { return 100; }
          return n;
        }
        """;
    private const string App = """
        module Gate.App
        import Gate.Lib { Clamp }
        pure Price(n: Integer): Integer
          verify "price" { (-3) == 0 }
        { return Clamp(n); }
        """;

    private VerifyRun Run(string lib, string app)
    {
        Directory.CreateDirectory(_root);
        var paths = new[] { Path.Combine(_root, "lib.trulic"), Path.Combine(_root, "app.trulic") };
        File.WriteAllText(paths[0], lib);
        File.WriteAllText(paths[1], app);
        var run = VerifyRunner.RunFiles(paths);
        Assert.All(run.Diagnostics, d => Assert.Equal("TRULIC3005", d.Code));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        return run;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiskRoundTrip_RetainsOnlyIdentities_AndNeverDischargesCoverage(bool secret)
    {
        var lib = secret ? Lib.Replace("n: Integer", "n: @Secret Integer", StringComparison.Ordinal) : Lib;
        var app = secret ? App.Replace("n: Integer", "n: @Secret Integer", StringComparison.Ordinal) : App;
        if (secret) { lib += "\ntag Secret propagates blocks [Logging]\n"; app += "\ntag Secret propagates blocks [Logging]\n"; }
        var before = Run(lib, app);
        var context = new CallerContext();
        context.Update(before.Modules, TrulicCoverage.Compute(before));
        context.Save(_root);
        var snapshot = JsonSerializer.Deserialize<CallerContext.Snapshot>(File.ReadAllText(Path.Combine(_root, ".trulic", "caller-context.json")))!;
        Assert.Equal(1, snapshot.Format);
        Assert.All(snapshot.Entries, e => Assert.Equal(new[] { "Gate.App.Price: Price \"price\" row at 4:20" }, e.Callers));
        Assert.Single(snapshot.Entries);

        var after = Run(lib, app.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal));
        var coverage = TrulicCoverage.Compute(after);
        var original = OutcomeObligationRule.Check(after.Modules, coverage).Select(f => f.Diagnostic.Message).ToArray();
        Assert.Equal(new[] { "Clamp: then branch of `if (n < 0)` (line 3) is reached by no verify row" }, original);
        for (var i = 0; i < 2; i++)
        {
            context = CallerContext.ForRoot(_root);
            context.Update(after.Modules, coverage);
            Assert.Equal(new[] { original[0] + ". Previously reached through Gate.App.Price: Price \"price\" row at 4:20" },
                OutcomeObligationRule.Check(after.Modules, coverage, callerContext: context).Select(f => f.Diagnostic.Message));
            context.Save(_root);
        }
        Assert.Equal(original, OutcomeObligationRule.Check(after.Modules, coverage).Select(f => f.Diagnostic.Message));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("null")]
    [InlineData("version")]
    [InlineData("body")]
    [InlineData("rename")]
    [InlineData("delete")]
    public void InapplicableHistory_LeavesTheWholeGenericOutput(string change)
    {
        var before = Run(Lib, App);
        var context = new CallerContext();
        context.Update(before.Modules, TrulicCoverage.Compute(before));
        context.Save(_root);
        var path = Path.Combine(_root, ".trulic", "caller-context.json");
        switch (change)
        {
            case "missing": File.Delete(path); break;
            case "malformed": File.WriteAllText(path, "{"); break;
            case "null": File.WriteAllText(path, "{\"Format\":1,\"Entries\":[null]}"); break;
            case "version": File.WriteAllText(path, JsonSerializer.Serialize(JsonSerializer.Deserialize<CallerContext.Snapshot>(File.ReadAllText(path))! with { Version = "stale" })); break;
        }
        context = CallerContext.ForRoot(_root);
        var lib = change == "body" ? Lib.Replace("n < 0", "n < -1", StringComparison.Ordinal) : Lib;
        var app = App.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal);
        if (change == "rename") { lib = lib.Replace("Clamp", "Limit", StringComparison.Ordinal); app = app.Replace("Clamp", "Limit", StringComparison.Ordinal); }
        if (change == "delete") { lib = "module Gate.Lib"; app = "module Gate.App"; }
        var after = Run(lib, app);
        var coverage = TrulicCoverage.Compute(after);
        context.Update(after.Modules, coverage);
        Assert.Equal(OutcomeObligationRule.Check(after.Modules, coverage).Select(f => f.Diagnostic),
            OutcomeObligationRule.Check(after.Modules, coverage, callerContext: context).Select(f => f.Diagnostic));
        context.Save(_root);
        var snapshot = JsonSerializer.Deserialize<CallerContext.Snapshot>(File.ReadAllText(path))!;
        Assert.Equal(change == "delete" ? [] : new[] { change == "rename" ? "Gate.Lib.Limit" : "Gate.Lib.Clamp" },
            snapshot.Entries.Select(e => e.Target));
    }

    [Fact]
    public void MultipleFormerCallers_SurviveDeletion_AndFreshCreditReplacesThem()
    {
        var extra = App[App.IndexOf("pure Price", StringComparison.Ordinal)..].Replace("Price", "Discount", StringComparison.Ordinal);
        var before = Run(Lib, App + "\n" + extra);
        var context = new CallerContext();
        context.Update(before.Modules, TrulicCoverage.Compute(before));
        var renamed = App.Replace("Price", "Checkout", StringComparison.Ordinal);
        var after = Run(Lib, renamed.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal));
        context.Update(after.Modules, TrulicCoverage.Compute(after));
        var findings = OutcomeObligationRule.Check(after.Modules, TrulicCoverage.Compute(after), callerContext: context);
        Assert.Equal(new[] { "Clamp: then branch of `if (n < 0)` (line 3) is reached by no verify row. Previously reached through "
            + "Gate.App.Discount: Discount \"price\" row at 7:20; Gate.App.Price: Price \"price\" row at 4:20" }, findings.Select(f => f.Diagnostic.Message));
        var fresh = Run(Lib, renamed);
        context.Update(fresh.Modules, TrulicCoverage.Compute(fresh));
        context.Save(_root);
        var snapshot = JsonSerializer.Deserialize<CallerContext.Snapshot>(File.ReadAllText(Path.Combine(_root, ".trulic", "caller-context.json")))!;
        Assert.Equal(new[] { "Gate.App.Checkout: Checkout \"price\" row at 4:20" },
            snapshot.Entries.Single(e => e.Outcome.Line == 3 && e.Outcome.OutcomeId == 1).Callers);
    }

    [Fact]
    public void PopulationAuthority_CrossesAbsentUnchangedAndChangedMeasuredOwners()
    {
        var before = Run(Lib, App);
        var beforeCoverage = TrulicCoverage.Compute(before);
        var changed = Run(Lib.Replace("n < 0", "n < -1", StringComparison.Ordinal),
            App.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal));
        var changedCoverage = TrulicCoverage.Compute(changed);
        var retained = 0;
        var removed = 0;
        foreach (var complete in new[] { false, true })
        foreach (var state in new[] { "absent", "unchanged", "changed" })
        {
            var context = new CallerContext();
            context.Update(before.Modules, beforeCoverage);
            switch (state)
            {
                case "absent": context.Update([], [], complete); break;
                case "unchanged": context.Update(before.Modules, beforeCoverage, complete); break;
                case "changed": context.Update(changed.Modules, changedCoverage, complete); break;
            }
            var actual = context.Sentence("Gate.Lib.Clamp", new OutcomeKey(3, 3, Trulic.Compiler.CodeGen.BranchSiteKind.If, 1));
            var expected = (complete, state) switch
            {
                (false, "absent") or (_, "unchanged") => ". Previously reached through Gate.App.Price: Price \"price\" row at 4:20",
                (true, "absent") or (_, "changed") => "",
                _ => throw new InvalidOperationException("Unclassified population cell"),
            };
            Assert.Equal(expected, actual);
            if (actual.Length == 0) removed++; else retained++;
        }
        Assert.Equal(3, retained);
        Assert.Equal(3, removed);
    }

    [Fact]
    public void SharedWording_DoesNotReplaceAdmittedCallerContext()
    {
        var older = Run(Lib, App);
        var freshApp = App.Replace("Price", "Checkout", StringComparison.Ordinal);
        var fresh = Run(Lib, freshApp);
        var context = new CallerContext();
        context.Update(fresh.Modules, TrulicCoverage.Compute(fresh));
        OutcomeObligationRule.Check(older.Modules, TrulicCoverage.Compute(older), callerContext: context);
        var unmet = Run(Lib, freshApp.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal));
        var coverage = TrulicCoverage.Compute(unmet);
        context.Update(unmet.Modules, coverage);
        Assert.Equal(new[] { "Clamp: then branch of `if (n < 0)` (line 3) is reached by no verify row. Previously reached through Gate.App.Checkout: Checkout \"price\" row at 4:20" },
            OutcomeObligationRule.Check(unmet.Modules, coverage, callerContext: context).Select(f => f.Diagnostic.Message));
    }

    [Fact]
    public void OnlyVerifiedCallerRows_EnterHistory()
    {
        var run = Run(Lib, App);
        var coverage = TrulicCoverage.Compute(run);
        var admitted = 0;
        var excluded = 0;
        foreach (var state in Enum.GetValues<VerificationState>())
        {
            var changed = coverage.Select(f => f with
            {
                Lines = f.Lines.Select(l => l with
                {
                    Outcomes = l.Outcomes.Select(o => o with
                    {
                        ThroughCallers = o.ThroughCallers.Select(r => r with { State = state }).ToArray(),
                    }).ToArray(),
                }).ToArray(),
            }).ToArray();
            var context = new CallerContext();
            context.Update(run.Modules, changed);
            var actual = context.Sentence("Gate.Lib.Clamp", new OutcomeKey(3, 3, Trulic.Compiler.CodeGen.BranchSiteKind.If, 1));
            var expected = state switch
            {
                VerificationState.Verified => ". Previously reached through Gate.App.Price: Price \"price\" row at 4:20",
                VerificationState.Failed or VerificationState.Unverified or VerificationState.Refused => "",
                _ => throw new InvalidOperationException("New verification state needs a history admission decision"),
            };
            Assert.Equal(expected, actual);
            if (actual.Length > 0) admitted++; else excluded++;
        }
        Assert.Equal(1, admitted);
        Assert.Equal(3, excluded);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
