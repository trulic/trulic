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
    [Theory]
    [InlineData("E.Bad")]
    [InlineData("Hit { N: n }")]
    [InlineData("n")]
    [InlineData("Copy(E.Bad)")]
    [InlineData("Bad")]
    public void ExplicitRejectWithoutAClauseIsRefused(string head)
    {
        var source = $$"""
            module Test.ExplicitReject
            error E { Bad, Hit(N: Integer) }
            pure Copy(e: E): E
              verify "copy" { (E.Bad) == E.Bad }
            { return e; }
            pure F(n: Integer): Integer
              verify "ok" { (1) == 1 }
            {
              if (n == 7) { reject {{head}}; }
              return n;
            }
            """;

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal((DiagnosticCodes.ClosedRejectionSetViolation, DiagnosticSeverity.Error, 9),
            (diagnostic.Code, diagnostic.Severity, diagnostic.Location.Line));
        Assert.Contains("declares no `rejects` clause", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(0, IfRejectRewriter.Rewrite(source).Applied);
    }

    [Fact]
    public void ClauseFreeCheckReadsADeclaredExampleField()
    {
        var library = TrulicParser.Parse("""
            module Test.CheckLibrary
            error E { Bad }
            shape P {
              Err: E
              example Sample { Err: E.Bad }
            }
            """);
        var source = TrulicParser.Parse("""
            module Test.QualifiedCheck
            import Test.CheckLibrary as L
            pure F(n: Integer): Integer
              check n != 7 rejects L.P.Sample.Err
              verify "ok" { (1) == 1 }
            { return n; }
            """);

        Assert.Empty(SemanticAnalyzer.Analyze([library, source]).Diagnostics);
    }

    [Theory]
    [InlineData("type Code: String check value != \"\" rejects Blank")]
    [InlineData("shape Code {\n  Value: String\n  check Value != \"\" rejects Blank\n}")]
    public void ClauseFreeCheckRecognizesOwnedRejectionLeaves(string owner)
    {
        var source = TrulicParser.Parse($$"""
            module Test.QualifiedCheck
            {{owner}}
            pure F(n: Integer): Integer
              check n >= 0 rejects if (n == -1) { Code.Blank } else { Code.Blank }
              verify "ok" { (1) == 1 }
            { return n; }
            """);

        Assert.Empty(SemanticAnalyzer.Analyze([source]).Diagnostics);
    }

    [Fact]
    public void ClauseFreeCheckAcceptsAQualifiedErrorProducer()
    {
        const string library = """
            module Test.CheckLibrary
            error E { Bad }
            pure Copy(e: E): E
              verify "copy" { (E.Bad) == E.Bad }
            { return e; }
            """;
        const string source = """
            module Test.QualifiedCheck
            import Test.CheckLibrary as L
            pure F(n: Integer): Integer
              check n != 7 rejects L.Copy(L.E.Bad)
              verify "ok" {
                (1) == 1
                (7) rejects L.E.Bad
              }
            { return n; }
            """;

        File.WriteAllText(Path.Combine(_root, "Library.trulic"), library);
        File.WriteAllText(Path.Combine(_root, "Qualified.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, item => item.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(result => result.SourceFile.EndsWith("Qualified.trulic", StringComparison.Ordinal))
            .OrderBy(result => result.Line).ToList();
        Assert.Equal([VerificationState.Verified, VerificationState.Verified], rows.Select(row => row.State));
    }

    [Theory]
    [InlineData("E.Bad(7)", VerificationState.Verified)]
    [InlineData("E.Bad { N: 8 }", VerificationState.Failed)]
    [InlineData("E.Other", VerificationState.Failed)]
    public void ThrowingCheckRowsCompareTheKindAndPayload(string expectation, VerificationState expected)
    {
        var source = $$"""
            module Test.ThrowingCheck

            error E { Bad(N: Integer), Other }
            private pure Error(n: Integer): E { return E.Bad(n); }
            pure F(n: Integer): Integer
              check n != 7 rejects Error(n)
              verify "rows" {
                (1) == 1
                (7) rejects {{expectation}}
              }
            { return n; }
            """;

        File.WriteAllText(Path.Combine(_root, "Throwing.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal([VerificationState.Verified, expected],
            run.Results.Where(result => result.Claim == ModuleVcClaim.None)
                .OrderBy(result => result.Line).Select(result => result.State));
        string[] diagnostics = expected == VerificationState.Verified ? [] : [DiagnosticCodes.UntakenOutcome];
        Assert.Equal(diagnostics,
            run.Diagnostics.Where(item => item.Severity == DiagnosticSeverity.Error).Select(item => item.Code));
    }

    [Fact]
    public void ThrowingCheckRowAcceptsADeclaredAliasRejection()
    {
        const string source = """
            module Test.ThrowingOwned
            type Code: Integer
              check value != 0 rejects Blank
              verify "code" { (1) == 1
                (0) rejects Blank }
            pure F(n: Integer): Integer
              check n != 7 rejects Code.Blank
              verify "paths" { (1) == 1
                (7) rejects Code.Blank }
            { return n; }
            """;

        File.WriteAllText(Path.Combine(_root, "Owned.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal(4, run.Results.Count(result => result.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, result => Assert.Equal(VerificationState.Verified, result.State));
    }

    [Theory]
    [InlineData("match n { -1 => Code.Blank, _ => Code.Reserved }")]
    [InlineData("table (n) {\n    (-1) => Code.Blank\n    (_) => Code.Reserved\n  }")]
    public void ThrowingCheckRowAcceptsTheAliasRejectionSelectedByAnOrderedExpression(string head)
    {
        var source = $$"""
            module Test.ThrowingOwned
            type Code: Integer
              check value != 0 rejects Blank
              check value != 1 rejects Reserved
              verify "code" {
                (2) == 2
                (0) rejects Blank
                (1) rejects Reserved
              }
            pure F(n: Integer): Integer
              check n >= 0 rejects {{head}}
              verify "paths" {
                (2) == 2
                (-1) rejects Code.Blank
                (-2) rejects Code.Reserved
              }
            { return n; }
            """;

        File.WriteAllText(Path.Combine(_root, "Ordered.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal(6, run.Results.Count(result => result.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, result => Assert.Equal(VerificationState.Verified, result.State));
    }

    [Theory]
    [InlineData("Twice(Copy(E.Bad(n)))")]
    [InlineData("if (n == 0) { Twice(Copy(E.Bad(0))) } else { Twice(Copy(E.Bad(n))) }")]
    [InlineData("match n { 0 => Twice(Copy(E.Bad(0))), _ => Twice(Copy(E.Bad(n))) }")]
    [InlineData("table (n) {\n    (0) => Twice(Copy(E.Bad(0)))\n    (_) => Twice(Copy(E.Bad(n)))\n  }")]
    [InlineData("if (n == 0) { Twice(Copy(E.Bad(0))) } else { E.Bad(n) }")]
    [InlineData("match n { 0 => Twice(Copy(E.Bad(0))), _ => E.Bad(n) }")]
    [InlineData("table (n) {\n    (0) => Twice(Copy(E.Bad(0)))\n    (_) => E.Bad(n)\n  }")]
    public void ThrowingCheckRowsReadThroughErrorAliases(string head)
    {
        var source = $$"""
            module Test.ThrowingErrorAlias
            error E { Bad(N: Integer) }
            type Copy: E
            type Twice: Copy
            pure F(n: Integer): Integer
              check n > 0 rejects {{head}}
              verify "paths" { (1) == 1
                (0) rejects E.Bad(0)
                (-1) rejects E.Bad(-1) }
            { return n; }
            """;

        File.WriteAllText(Path.Combine(_root, "ErrorAlias.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal([VerificationState.Verified, VerificationState.Verified, VerificationState.Verified],
            run.Results.Where(result => result.Claim == ModuleVcClaim.None)
                .OrderBy(result => result.Line).Select(result => result.State));
    }

    [Fact]
    public void ThrowingCheckRowRequiresTheSubjectsThrow()
    {
        const string source = """
            module Test.ThrowingOwner
            error E { Bad }
            private pure G(n: Integer): Integer
              check n != 8 rejects E.Bad
            { return n; }
            pure F(n: Integer): Integer
              check n != 7 rejects E.Bad
              verify "paths" { (1) == 1
                (7) rejects E.Bad
                (8) rejects E.Bad
                (F(7)) rejects E.Bad }
            { return G(n); }
            """;

        File.WriteAllText(Path.Combine(_root, "Owner.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal([VerificationState.Verified, VerificationState.Verified,
                VerificationState.Unverified, VerificationState.Unverified],
            run.Results.Where(result => result.Claim == ModuleVcClaim.None)
                .OrderBy(result => result.Line).Select(result => result.State));
    }

    [Theory]
    [InlineData("GetBox(n).Err")]
    [InlineData("Copy(GetBox(n).Err)")]
    public void ClauseFreeCheckRefusesAnEmittingCallDuringAnalysis(string head)
    {
        var source = TrulicParser.Parse($$"""
            module Test.EmittingCheckReceiver
            error E { Bad }
            union Ev { Done }
            shape Box { Err: E }
            pure GetBox(n: Integer): Box
              verify "box" { (7) == Box { Err: E.Bad } emits [Ev.Done] }
            { emit Ev.Done; return Box { Err: E.Bad }; }
            pure F(n: Integer): Integer
              check n != 7 rejects {{head}}
              verify "ok" { (1) == 1 }
            { return n; }
            private pure Copy(e: E): E { return e; }
            """);

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([source]).Diagnostics,
            item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal((DiagnosticCodes.EffectfulCallInCheckClause, 9), (diagnostic.Code, diagnostic.Location.Line));
        Assert.Contains("GetBox", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("which emits", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("e", null)]
    [InlineData("if (n == 7) { e } else { E.Bad }", null)]
    [InlineData("n", "Integer")]
    [InlineData("Other.Low", "Other")]
    public void ClauseFreeCheckRequiresAnErrorValue(string head, string? refusedType)
    {
        var source = TrulicParser.Parse($$"""
            module Test.TypedCheck
            error E { Bad }
            union Other { Low }
            pure F(n: Integer, e: E): Integer
              check n != 7 rejects {{head}}
              verify "ok" { (1, E.Bad) == 1 }
            { return n; }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([source]).Diagnostics;
        if (refusedType is null)
            Assert.Empty(diagnostics);
        else
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal((DiagnosticCodes.ClosedRejectionSetViolation, DiagnosticSeverity.Error, 5),
                (diagnostic.Code, diagnostic.Severity, diagnostic.Location.Line));
            Assert.Contains($"has type '{refusedType}'", diagnostic.Message, StringComparison.Ordinal);
        }
    }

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
        var legal = source.Replace("Code.Worse(\"x\")", "Code.Worse", StringComparison.Ordinal)
            .Replace("pure Pick(n: Integer): Integer", "pure Pick(n: Integer): Integer rejects Code.Worse", StringComparison.Ordinal)
            .Replace("  verify \"rows\" {", "  verify \"rows\" {\n    (7) rejects Code.Worse", StringComparison.Ordinal);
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
            Assert.Equal(clause.Length == 0 ? 0 : 1, rewrite.Applied);
            source = rewrite.Output!;
            Assert.Equal(0, IfRejectRewriter.Rewrite(source, scopeModules: library is null ? null : [library]).Applied);
        }
        var module = TrulicParser.Parse(source);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");
        ModuleDecl[] modules = library is null ? [module] : [library, module];
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        if (clause.Length == 0 && position != "check")
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, diagnostic.Code);
            Assert.Contains("declares no `rejects` clause", diagnostic.Message, StringComparison.Ordinal);
            return;
        }
        var analysis = ModuleAnalysis.Build(module, modules);
        var head = position == "body" ? ((RejectStatement)((IfStatement)function.Body!.Statements[0]).ThenBlock.Statements[0]).Error
            : function.Checks[^1].RejectsExpr;
        Assert.Equal("E", analysis.Typed.TypeOf(head)?.Type.Name);
        Assert.Equal(new BoundTypeIdentity.Declared(imported ? "Test.Library" : "Test.Heads", "E"), analysis.Typed.TypeOf(head)!.Identity);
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
    public void AClauseFreeCheckReadsAnErrorParameterAsAValue(string clause)
    {
        var module = TrulicParser.Parse("module Test.Parameter\nerror E { Bad, Worse }\nerror Other { Spare }\n"
            + "pure F(n: Integer, e: E): Integer " + (clause.Length == 0 ? "" : "rejects " + clause)
            + " check n != 7 rejects e { return n; }");
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var analysis = ModuleAnalysis.Build(module, [module]);
        Assert.Equal(clause.Length == 0 ? "E" : "ValidationError",
            analysis.Typed.TypeOf(function.Checks.Single().RejectsExpr)?.Type.Name);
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
            if (emits && site != "body")
            {
                Assert.Equal([DiagnosticCodes.EffectfulCallInCheckClause], run.Diagnostics.Select(d => d.Code));
                Assert.Empty(run.Results);
                return;
            }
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
    [InlineData("1517-r3-r3-n2-clause-free-check-emitting")]
    [InlineData("1517-r3-r3-n2-clause-free-imported")]
    public void ClauseFreeHeaderRefusesAnEmittingProducer(string name)
    {
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes", name);
        foreach (var path in Directory.GetFiles(directory, "*.trulic")) File.Copy(path, Path.Combine(_root, Path.GetFileName(path)));
        var run = VerifyRunner.Run(_root);
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal((DiagnosticCodes.EffectfulCallInCheckClause, 8), (diagnostic.Code, diagnostic.Location.Line));
        Assert.Contains("'Mk' (which emits)", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(run.Results);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClauseFreeParameterGuardHasNoRewrite(bool substituted)
    {
        var source = "module Test.Advice\nerror E { Bad }\npure F(n: Integer, e: E): Integer { "
            + (substituted ? "let local = e; " : "") + "if (n == 7) { reject " + (substituted ? "local" : "e") + "; } return n; }";
        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, rewrite.Applied);
        Assert.Equal(source, rewrite.Output);
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        Assert.Equal(new[]
        {
            ("TRULIC3001", DiagnosticSeverity.Error, new SourceLocation(3, 1), "Function 'F' has no happy-path verification"),
            ("TRULIC3004", DiagnosticSeverity.Error, new SourceLocation(3, substituted ? 73 : 58),
                $"Rejection '{(substituted ? "local" : "e")}' in function 'F' is carried by no channel: the function declares no `rejects` clause"),
        }, diagnostics.Select(d => (d.Code, d.Severity, d.Location, d.Message)));
    }
}
