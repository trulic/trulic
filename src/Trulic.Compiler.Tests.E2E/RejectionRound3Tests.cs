using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed class RejectionRound3Tests : IDisposable
{
    [Fact]
    public void ClauseFreeMessageAdviceDeclinesTheRefusedTargetAndKeepsLegalHeads()
    {
        var path = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes",
            "1374-a-qualified-message-reject-in-a-function-with-no-rejects-clause", "Probe.trulic");
        if (!File.Exists(path)) path = Directory.GetFiles(Path.GetDirectoryName(path)!, "*.trulic").Single();
        var source = File.ReadAllText(path);
        AssertRefused(source, new SourceLocation(16, 12),
            "'Code.Worse' gets its message from the check that declares it. Write the member alone, without arguments.");
        var declined = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, declined.Applied);
        Assert.Equal(source, declined.Output);
        var target = source.Replace("pure Pick(n: Integer): Integer", "pure Pick(n: Integer): Integer check n != 7 rejects Code.Worse(\"x\")", StringComparison.Ordinal)
            .Replace("reject Code.Worse(\"x\");", "return n;", StringComparison.Ordinal);
        AssertRefused(target, new SourceLocation(10, 53),
            "'Code.Worse' is named, not built: the text after it in the type's check is the check's message, not a payload.");
        var legal = source.Replace("Code.Worse(\"x\")", "Code.Worse", StringComparison.Ordinal);
        var rewrite = IfRejectRewriter.Rewrite(legal);
        Assert.Equal(1, rewrite.Applied);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(rewrite.Output!)]).Diagnostics);
        Assert.Equal(0, IfRejectRewriter.Rewrite(rewrite.Output!).Applied);

        static void AssertRefused(string input, SourceLocation location, string message)
        {
            var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(input)]).Diagnostics);
            Assert.Equal(("TRULIC2172", DiagnosticSeverity.Error, location, message, "Write `Code.Worse` without the parentheses."),
                (diagnostic.Code, diagnostic.Severity, diagnostic.Location, diagnostic.Message, diagnostic.Help));
        }
    }
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-round3-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    public static IEnumerable<object[]> HeadCells() =>
        from value in new[] { "b.Err", "b.Inner.Err", "GetBox(n).Err", "Mk(n)", "n.Mk()" }
        from clause in new[] { "E", "E.Bad", "E.Bad | E.Worse", "Other | E", "" }
        from position in new[] { "body", "check", "fix", "substituted" }
        from imported in new[] { false, true }
        select new object[] { value, clause, position, imported };

    [Fact]
    public void HeadPopulation()
    {
        Assert.Equal(200, HeadCells().Count());
        Assert.All(HeadCells().GroupBy(c => (string)c[0]), group => Assert.Equal(40, group.Count()));
        Assert.All(HeadCells().GroupBy(c => (string)c[1]), group => Assert.Equal(40, group.Count()));
        Assert.All(HeadCells().GroupBy(c => (string)c[2]), group => Assert.Equal(50, group.Count()));
        Assert.All(HeadCells().GroupBy(c => (bool)c[3]), group => Assert.Equal(100, group.Count()));
    }

    [Fact]
    public void ExpressionPopulationNamesEveryExcludedForm()
    {
        var population = typeof(AstNode).Assembly.GetTypes().Where(t => !t.IsAbstract
            && typeof(AstNode).IsAssignableFrom(t) && t.Name.EndsWith("Expr", StringComparison.Ordinal))
            .Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        string[] covered = [nameof(IdentifierExpr), nameof(QualifiedIdentifierExpr), nameof(MemberAccessExpr), nameof(CallExpr), nameof(ConstructExpr)];
        string[] unchanged = [nameof(LiteralExpr), nameof(ItExpr), nameof(BinaryExpr), nameof(UnaryExpr), nameof(IndexExpr), nameof(WithExpr), nameof(MatchExpr),
            nameof(TableExpr), nameof(SomeExpr), nameof(NoneExpr), nameof(IfExpr), nameof(ListExpr), nameof(LambdaExpr), nameof(RoundedExpr)];
        Assert.Equal(19, population.Length);
        Assert.Equal(population, covered.Concat(unchanged).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(HeadCells))]
    public void BoundValuesKeepTheirIdentityAcrossCheckPositions(string value, string clause, string position, bool imported)
    {
        var multi = clause == "E.Bad | E.Worse";
        var other = clause == "Other | E";
        string Box(string member) => "Box { Err: E." + member + ", Inner: Inner { Err: E." + member + " } }";
        var source = "module Test.Heads\nerror E { Bad" + (multi ? ", Worse" : "") + " }\nerror Other { Spare }\nshape Inner { Err: E }\nshape Box { Err: E, Inner: Inner }\n"
            + "pure GetBox(n: Integer): Box verify \"box\" { (7) == " + Box("Bad") + (multi ? "\n(8) == " + Box("Worse") : "")
            + " } { return " + (multi ? "if (n == 8) { " + Box("Worse") + " } else { " + Box("Bad") + " }" : Box("Bad")) + "; }\n"
            + "pure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad" + (multi ? "\n(8) == E.Worse" : "")
            + " } { return " + (multi ? "if (n == 8) { E.Worse } else { E.Bad }" : "E.Bad") + "; }\n"
            + "pure F(n: Integer, b: Box): Integer " + (clause.Length == 0 ? "" : "rejects " + clause) + "\n"
            + (other ? "check n != 9 rejects Other.Spare\n" : "")
            + (position == "check" ? "check n == 1 rejects " + value + "\n" : "")
            + "verify \"f\" { (1, " + Box("Bad") + ") == 1\n"
            + (clause.Length == 0 ? "" : "(7, " + Box("Bad") + ") rejects E.Bad\n")
            + (multi ? "(8, " + Box("Worse") + ") rejects E.Worse\n" : "")
            + (other ? "(9, " + Box("Bad") + ") rejects Other.Spare\n" : "")
            + "} { " + (position == "check" ? "" : (position == "substituted" ? "let local = " + value + "; " : "")
                + "if (n != 1) { reject " + (position == "substituted" ? "local" : value) + "; } ") + "return n; }";
        ModuleDecl? library = null;
        if (imported)
        {
            var split = source.IndexOf("pure F(", StringComparison.Ordinal);
            var declarations = source[..split].Replace("module Test.Heads", "module Test.Library", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(_root, "Lib.trulic"), declarations);
            library = TrulicParser.Parse(declarations);
            source = "module Test.Heads\nimport Test.Library\n" + source[split..];
        }
        if (position is "fix" or "substituted")
        {
            var rewrite = IfRejectRewriter.Rewrite(source, scopeModules: library is null ? null : [library]);
            Assert.Equal(1, rewrite.Applied);
            source = rewrite.Output!;
            Assert.Equal(0, IfRejectRewriter.Rewrite(source, scopeModules: library is null ? null : [library]).Applied);
        }
        var module = TrulicParser.Parse(source);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");
        ModuleDecl[] modules = library is null ? [module] : [library, module];
        var analysis = ModuleAnalysis.Build(module, modules);
        var head = position == "body" ? ((RejectStatement)((IfStatement)function.Body!.Statements[0]).ThenBlock.Statements[0]).Error
            : function.Checks[^1].RejectsExpr;
        Assert.Equal("E", analysis.Typed.TypeOf(head)?.Type.Name);
        Assert.Equal(new BoundTypeIdentity.Declared(imported ? "Test.Library" : "Test.Heads", "E"), analysis.Typed.TypeOf(head)!.Identity);
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        var expected = new List<string>();
        if (position == "body") expected.Add("TRULIC6001:this `if`-reject can be expressed as a precondition: `check n == 1 rejects " + value + "`");
        Assert.Equal(expected, diagnostics.Select(d => d.Code + ":" + d.Message));
        File.WriteAllText(Path.Combine(_root, "M.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(clause.Length == 0 ? 1 : 0, run.Diagnostics.Count(d => d.Code == "TRULIC3005"));
        Assert.Equal(expected, run.Diagnostics.Where(d => d.Code != "TRULIC3005").Select(d => d.Code + ":" + d.Message));
        Assert.Equal((clause.Length == 0 ? 3 : 4) + (multi ? 3 : 0) + (other ? 1 : 0), run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData("E")]
    [InlineData("E.Bad")]
    [InlineData("E.Bad | E.Worse")]
    [InlineData("Other | E")]
    [InlineData("")]
    public void AParameterHeadKeepsItsOpaqueCheckReading(string clause)
    {
        var module = TrulicParser.Parse("module Test.Parameter\nerror E { Bad, Worse }\nerror Other { Spare }\n"
            + "pure F(n: Integer, e: E): Integer " + (clause.Length == 0 ? "" : "rejects " + clause)
            + " check n != 7 rejects e { return n; }");
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var analysis = ModuleAnalysis.Build(module, [module]);
        Assert.Equal("ValidationError", analysis.Typed.TypeOf(function.Checks.Single().RejectsExpr)?.Type.Name);
    }

    public static IEnumerable<object[]> EffectCells() =>
        from effect in new[] { "none", "reject", "emit", "both" }
        from imported in new[] { false, true }
        from channel in new[] { false, true }
        from site in new[] { "header", "body", "both" }
        from ufcs in new[] { false, true }
        from caller in new[] { "pure", "contextual" }
        select new object[] { effect, imported, channel, site, ufcs, caller };

    [Fact]
    public void EffectPopulation()
    {
        Assert.Equal(192, EffectCells().Count());
        Assert.All(EffectCells().GroupBy(c => (string)c[0]), group => Assert.Equal(48, group.Count()));
        Assert.All(EffectCells().GroupBy(c => (string)c[3]), group => Assert.Equal(64, group.Count()));
        foreach (var axis in new[] { 1, 2, 4, 5 }) Assert.All(EffectCells().GroupBy(c => c[axis]), group => Assert.Equal(96, group.Count()));
    }

    [Theory]
    [MemberData(nameof(EffectCells))]
    public void IntentInferenceUsesTheLoweredContractBoundary(string effect, bool imported, bool channel, string site, bool ufcs, string caller)
    {
        var emits = effect is "emit" or "both";
        var rejects = effect is "reject" or "both";
        var call = ufcs ? "n.Mk()" : "Mk(n)";
        var library = "module Test.Lib\nerror E { Bad }\nunion Ev { Done }\npure Mk(n: Integer): E "
            + (rejects ? "rejects E.Bad check n != 9 rejects E.Bad " : "")
            + "verify \"mk\" { (7) == E.Bad" + (emits ? " emits [Ev.Done]" : "") + (rejects ? "\n(9) rejects E.Bad" : "")
            + " } { " + (emits ? "emit Ev.Done; " : "") + "return E.Bad; }\n"
            + caller + " F(n: Integer): Integer " + (channel ? "rejects E " : "")
            + (site != "body" ? "check n != 7 rejects " + call + " " : "")
            + "verify \"f\" { (1) == 1" + (channel && site != "body" ? "\n(7) rejects E.Bad" : "")
            + " } { " + (site != "header" ? "let e = " + call + "; " : "") + "return n; }";
        var use = imported ? "module Test.Use\nimport Test.Lib\n" : library + "\n";
        use += "pure G(n: Integer): Integer " + (channel ? "rejects E " : "") + "verify \"g\" { (1) == 1 } { return F(n); }";
        var modules = imported ? new[] { TrulicParser.Parse(library), TrulicParser.Parse(use) } : [TrulicParser.Parse(use)];
        var expected = emits && (channel || site != "header");
        foreach (var module in modules)
        {
            var inferred = IntentInferrer.InferEmits(module, modules);
            if (module.Declarations.OfType<FunctionDecl>().SingleOrDefault(f => f.Name == "F") is { } function)
            {
                Assert.Equal(expected, inferred.ContainsKey("F"));
                var unhandled = RejectionSites.UnhandledInFunction(UfcsRewriter.RewriteModule(module, allModules: modules).Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F"), new Dictionary<CallExpr, TemporalMembers.Member>());
                Assert.Equal(Enumerable.Repeat("Mk", site == "both" ? 2 : 1), unhandled.Calls.Select(c => c.Name));
                Assert.Empty(unhandled.Conversions);
            }
            if (module.Declarations.OfType<FunctionDecl>().Any(f => f.Name == "G")) Assert.Equal(expected, inferred.ContainsKey("G"));
        }
        if (!channel && !rejects)
        {
            var expectedIntents = expected ? " emits [Ev.Done]" : "";
            string Rows(string text) => text.Replace("\"f\" { (1) == 1", "\"f\" { (1) == 1" + expectedIntents, StringComparison.Ordinal)
                .Replace("\"g\" { (1) == 1", "\"g\" { (1) == 1" + expectedIntents, StringComparison.Ordinal);
            if (imported) File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Rows(library));
            File.WriteAllText(Path.Combine(_root, "Use.trulic"), Rows(use));
            var run = VerifyRunner.Run(_root);
            Assert.Equal(site == "body" ? Array.Empty<string>() : ["TRULIC3005"], run.Diagnostics.Select(d => d.Code));
            Assert.Equal(3, run.Results.Count);
            Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
            var emitted = Trulic.Compiler.CodeGen.CodeGenPipeline.EmitProject(modules, modules.Select(m => m.Name + ".trulic").ToList());
            var methods = emitted.SelectMany(e => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(e.SourceText).GetRoot().DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()).Where(m => m.Identifier.ValueText is "F" or "G").ToList();
            Assert.Equal(2, methods.Count);
            Assert.All(methods, method => Assert.Equal(expected ? "global::Trulic.Runtime.DomainOutcome<long>" : "long", method.ReturnType.ToString()));
        }
    }

    [Theory]
    [InlineData("1517-r3-r3-n2-clause-free-check-emitting", 4, 3, 8)]
    [InlineData("1517-r3-r3-n2-clause-free-imported", 5, 4, 8)]
    public void ClauseFreeHeaderRetainsAnalysisAndExecutedRows(string name, int total, int rows, int line)
    {
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes", name);
        foreach (var path in Directory.GetFiles(directory, "*.trulic")) File.Copy(path, Path.Combine(_root, Path.GetFileName(path)));
        var modules = Directory.GetFiles(_root, "*.trulic").Select(p => TrulicParser.Parse(File.ReadAllText(p))).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(new[] { "TRULIC3005:F: the false side of check `n != 7` (line " + line
            + ") is reached by no verify row. The inputs (n = 7) reach it: `trulic compile fix` adds the row `(7) == ___`, and the expected value is yours to state" },
            run.Diagnostics.Select(d => d.Code + ":" + d.Message));
        Assert.Equal(total, run.Results.Count);
        Assert.Equal(rows, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClauseFreeParameterAdviceRetainsItsExistingBoundary(bool substituted)
    {
        var source = "module Test.Advice\nerror E { Bad }\npure F(n: Integer, e: E): Integer { "
            + (substituted ? "let local = e; " : "") + "if (n == 7) { reject " + (substituted ? "local" : "e") + "; } return n; }";
        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(1, rewrite.Applied);
        Assert.Equal(0, IfRejectRewriter.Rewrite(rewrite.Output!).Applied);
        Assert.Equal(new[] { "TRULIC2001:Rejection 'e' in function 'F' names no union or error: no declaration the module can reach declares it.", "TRULIC3001:Function 'F' has no happy-path verification" },
            SemanticAnalyzer.Analyze([TrulicParser.Parse(rewrite.Output!)]).Diagnostics.Select(d => d.Code + ":" + d.Message));
    }
}
