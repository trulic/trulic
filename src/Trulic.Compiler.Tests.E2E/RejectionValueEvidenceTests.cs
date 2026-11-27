using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed class RejectionValueEvidenceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-value-evidence-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    public static readonly string[] Forms = ["check", "check-ufcs", "body", "body-ufcs", "stored"];

    private static string[] Advice(string form) => form is "body" or "body-ufcs"
        ? [$"TRULIC6001:this `if`-reject can be expressed as a precondition: `check n == 1 rejects {(form == "body" ? "Mk(n)" : "n.Mk()")}`"] : [];

    internal static string Source(string form, bool multi, bool complete, bool privateFunction = false) =>
        "module Test.Values\nerror E { Bad, Worse }\n"
        + "pure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad\n(8) == E.Worse }\n{ return if (n == 7) { E.Bad } else { E.Worse }; }\n"
        + (privateFunction ? "private " : "") + "pure F(n: Integer): Integer rejects " + (multi ? "E.Bad | E.Worse" : "E") + "\n"
        + (form.StartsWith("check", StringComparison.Ordinal) ? "check n == 1 rejects " + (form == "check" ? "Mk(n)" : "n.Mk()") + "\n" : "")
        + (privateFunction ? "" : "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n" + (complete ? "(8) rejects E.Worse\n" : "") + "}\n")
        + (form.StartsWith("check", StringComparison.Ordinal) ? "{ return n; }" : "{ if (n != 1) { " + (form == "stored" ? "let e = Mk(n); reject e;" : "reject " + (form == "body" ? "Mk(n)" : "n.Mk()") + ";") + " } return n; }");

    public static IEnumerable<object[]> EvidenceCells() =>
        from form in Forms from multi in new[] { false, true } from complete in new[] { false, true }
        select new object[] { form, multi, complete };

    [Fact]
    public void EvidencePopulation() => Assert.Equal(20, EvidenceCells().Count());

    [Theory]
    [MemberData(nameof(EvidenceCells))]
    public void AValueContributesEveryKindToTheContract(string form, bool multi, bool complete)
    {
        var source = Source(form, multi, complete);
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        Assert.Equal((complete ? Array.Empty<string>() : ["TRULIC3002:Rejection 'E.Worse' is used in function 'F' but has no verification"]).Concat(Advice(form)),
            diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        if (!complete) return;
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(Advice(form), run.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        Assert.Equal(5, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PrivateValuesOweEvidenceFromTheirCallers(bool multi, bool caller)
    {
        var source = Source("body", multi, true, privateFunction: true);
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");
        Assert.Equal(new[] { "E.Bad", "E.Worse" }, ContractValidator.RejectionsRequiringEvidence(function, analysis,
            TemporalRejectionSites.Collect(module, analysis).ByNode).Select(k => k.Spelling));
        if (caller)
            source += "\npure G(n: Integer): Integer rejects E verify \"g\" { (1) == 1\n(7) rejects E.Bad\n(8) rejects E.Worse } { return F(n); }";
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(caller ? new[] { "TRULIC6001" } : new[] { "TRULIC3002", "TRULIC3002", "TRULIC3005", "TRULIC3005", "TRULIC6001" },
            run.Diagnostics.Select(d => d.Code).OrderBy(c => c, StringComparer.Ordinal));
        if (caller)
        {
            Assert.Equal(multi ? 0 : 2, run.Results.Count(r => r.State == VerificationState.Refused));
            Assert.All(run.Results, r => Assert.Equal(!multi && r.TargetFunction == "Test.Values.F"
                && r.Claim == ModuleVcClaim.RejectionCompleteness ? VerificationState.Refused : VerificationState.Verified, r.State));
        }
    }

    public static IEnumerable<object[]> AliasCells() =>
        from form in Forms from multi in new[] { false, true } from depth in new[] { 0, 1, 2 } from imported in new[] { false, true }
        select new object[] { form, multi, depth, imported };

    [Fact]
    public void AliasPopulation() => Assert.Equal(60, AliasCells().Count());

    [Theory]
    [MemberData(nameof(AliasCells))]
    public void AnErrorAliasCanEnterAChannelUnion(string form, bool multi, int depth, bool imported)
    {
        var source = Source(form, multi: false, complete: true)
            .Replace("error E { Bad, Worse }", "error E { Bad, Worse }\nerror Other { Spare }\ntype One: E\ntype Two: One", StringComparison.Ordinal)
            .Replace("Mk(n: Integer): E", "Mk(n: Integer): " + (depth == 0 ? "E" : depth == 1 ? "One" : "Two"), StringComparison.Ordinal);
        if (multi)
            source = source.Replace("rejects E\n", "rejects E | Other\ncheck n != 2 rejects Other.Spare\n", StringComparison.Ordinal)
                .Replace("verify \"f\" { (1) == 1", "verify \"f\" { (2) rejects Other.Spare\n(1) == 1", StringComparison.Ordinal);
        if (imported)
        {
            var at = source.IndexOf("pure F", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(_root, "Library.trulic"), source[..at].Replace("module Test.Values", "module Test.Library", StringComparison.Ordinal));
            source = "module Test.Values\nimport Test.Library\n" + source[at..];
        }
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(Advice(form), run.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        Assert.Equal(multi ? 6 : 5, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
