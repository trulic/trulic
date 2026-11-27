using Trulic.Compiler.Analysis;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public sealed class RejectionRound2Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-round2-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    public static IEnumerable<object[]> Cases() => new[] {
        "r5-let", "r5-expr", "r5-fix", "r5-ctrl-literal", "r5-ctrl-nobody", "r5-ctrl-stored", "r5-emits",
        "r7-check-emitting", "r7-ctrl-plain", "r7-ctrl-stored", "r7-emitting-caller", "r7-fix",
        "r7-extern-check-emitting", "r7-extern-ctrl-plain", "r9-private-symbolic", "r9-ctrl-explicit-only",
        "r9-ctrl-value-only", "r9-public-witnessed", "N1-extern-rejecting-same", "N1-extern-rejecting-subset", "N1-extern-rejecting-ufcs"
    }.Select(name => new object[] { name });

    private void Copy(string name)
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "RejectionRound2", name);
        foreach (var file in Directory.GetFiles(path))
            File.Copy(file, Path.Combine(_root, Path.GetFileName(file).Replace(".cs.txt", ".cs", StringComparison.Ordinal)));
    }

    [Fact]
    public void FixturePopulationHasNoUnselectedProgram()
    {
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "RejectionRound2");
        var selected = Cases().Select(c => (string)c[0]).Concat(new[] { "N3-param-reject-fix", "r7-ctrl-cond-emitting", "r7-extern-ctrl-cond-emitting", "r9-ctrl-dead-explicit-only", "r9-ctrl-dead-explicit-value" });
        Assert.Equal(26, Directory.GetDirectories(directory).Length);
        Assert.Equal(Directory.GetDirectories(directory).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal), selected.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("r7-ctrl-cond-emitting", "TRULIC2141")]
    [InlineData("r7-extern-ctrl-cond-emitting", "TRULIC2141")]
    [InlineData("r9-ctrl-dead-explicit-only", "TRULIC3022")]
    [InlineData("r9-ctrl-dead-explicit-value", "TRULIC3022")]
    public void ExistingRefusalsRemain(string name, string code)
    {
        Copy(name);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(name == "r9-ctrl-dead-explicit-only" ? new[] { code, "TRULIC3002" } : [code],
            run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Code));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SavedTriggerPreservesItsOutcome(string name)
    {
        Copy(name);
        if (name.EndsWith("-fix", StringComparison.Ordinal))
            foreach (var path in Directory.GetFiles(_root, "*.trulic"))
            {
                var rewrite = IfRejectRewriter.Rewrite(File.ReadAllText(path));
                File.WriteAllText(path, rewrite.Output!);
                Assert.Equal(0, IfRejectRewriter.Rewrite(rewrite.Output!).Applied);
            }
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var expectedRows = Directory.GetFiles(_root, "*.trulic").Select(path => Trulic.Compiler.Syntax.TrulicParser.Parse(File.ReadAllText(path)))
            .SelectMany(module => module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>()).SelectMany(function => function.VerifyBlocks).Sum(block => block.Assertions.Count);
        Assert.Equal(expectedRows, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, result => Assert.Equal(name == "r9-ctrl-value-only" && result.TargetFunction.EndsWith(".F", StringComparison.Ordinal) && result.Claim == ModuleVcClaim.RejectionCompleteness
            ? VerificationState.Refused : VerificationState.Verified, result.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParameterGuardIsPreserved(bool substituted)
    {
        Copy("N3-param-reject-fix");
        var path = Directory.GetFiles(_root, "*.trulic").Single();
        var source = File.ReadAllText(path);
        if (substituted) source = source.Replace("if (n == 2) { reject e; }", "let local = e;\n  if (n == 2) { reject local; }", StringComparison.Ordinal);
        Assert.Empty(SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]).Diagnostics);
        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, rewrite.Applied);
        Assert.Equal(source, rewrite.Output);
    }

    [Fact]
    public void BareParameterCheckPolicyRemainsRefused()
    {
        Copy("N3-param-reject-fix");
        var source = File.ReadAllText(Directory.GetFiles(_root, "*.trulic").Single())
            .Replace("if (n == 2) { reject e; }", "", StringComparison.Ordinal)
            .Replace("verify \"f\"", "check n != 2 rejects e\n  verify \"f\"", StringComparison.Ordinal);
        Assert.Equal(new[] { "TRULIC3002", "TRULIC3003", "TRULIC3003", "TRULIC3004" },
            SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]).Diagnostics.Select(d => d.Code).OrderBy(code => code, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("b.Err")]
    [InlineData("Mk(n)")]
    [InlineData("n.Mk()")]
    public void LegalValueGuardsStillConvert(string value)
    {
        var source = "module Test.Guards\nerror E { Bad }\nshape Box { Err: E }\npure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad } { return E.Bad; }\n"
            + "pure F(n: Integer, b: Box): Integer rejects E verify \"f\" { (1, Box { Err: E.Bad }) == 1\n(7, Box { Err: E.Bad }) rejects E.Bad }\n"
            + "{ let local = " + value + "; if (n == 7) { reject local; } return n; }";
        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(1, rewrite.Applied);
        Assert.Equal(0, IfRejectRewriter.Rewrite(rewrite.Output!).Applied);
        File.WriteAllText(Path.Combine(_root, "M.trulic"), rewrite.Output);
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics);
        Assert.Equal(3, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConditionalEdgesInsideARejectionHeadRemainRefused(bool ufcs)
    {
        var source = "module Test.Conditional\nerror E { Bad }\nunion Ev { Done }\npure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad } { emit Ev.Done; return E.Bad; }\n"
            + "pure F(n: Integer, flag: Boolean): Integer rejects E check n != 2 rejects E.Bad\ncheck n != 7 rejects if (flag) { " + (ufcs ? "n.Mk()" : "Mk(n)")
            + " } else { E.Bad }\nverify \"f\" { (1, true) == 1\n(2, true) rejects E.Bad\n(7, true) rejects E.Bad } { return n; }";
        var analysis = SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]);
        Assert.Equal(new[] { "TRULIC2139" }, analysis.Diagnostics.Select(d => d.Code));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportedHeaderEmitterPropagatesToItsCaller(bool ufcs)
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), "module Test.Lib\nerror E { Bad }\nunion Ev { Done }\npure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad emits [Ev.Done] } { emit Ev.Done; return E.Bad; }\n"
            + "pure Gate(n: Integer): Integer rejects E check n != 7 rejects Mk(n) verify \"gate\" { (1) == 1\n(7) rejects E.Bad } { return n; }");
        File.WriteAllText(Path.Combine(_root, "Use.trulic"), "module Test.Use\nimport Test.Lib\npure F(n: Integer): Integer rejects E verify \"f\" { (1) == 1\n(7) rejects E.Bad } { return " + (ufcs ? "n.Gate()" : "Gate(n)") + "; }");
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics);
        Assert.Equal(5, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportAliasCollisionExamplesAreOutsideTheGrammar(bool lowerAlias)
    {
        var source = lowerAlias ? "module Test.Use\nimport Test.Lib as lib\n"
            : "module Test.Use\npure F(n: Integer): Integer { let L = 1; return n; }";
        var (_, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(source);
        Assert.Equal(new[] { "TRULIC1001" }, diagnostics.Select(d => d.Code));
        Assert.Equal(lowerAlias ? "expected a name after `as` for the import alias, found `lib`"
            : "expected an identifier after `let` to name the binding, found `L`", Assert.Single(diagnostics).Message);
    }
}
