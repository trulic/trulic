using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class GenericPayloadReviewTests
{
    private static string Probe(string name) => Path.Combine(RecordedProjectMetadata.RepositoryRoot,
        "src", "Trulic.Compiler.Tests.E2E", "probes", "1517-r1-" + name);

    private static VerifyRun Run(string name, Func<string, string>? transform = null, string[]? analysisCodes = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-payload-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            var sources = Directory.GetFiles(Probe(name), "*.trulic").Select(path =>
            {
                var source = File.ReadAllText(path).ReplaceLineEndings("\n");
                source = transform?.Invoke(source) ?? source;
                File.WriteAllText(Path.Combine(dir, Path.GetFileName(path)), source);
                return source;
            }).ToArray();
            var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
            Assert.Equal(analysisCodes ?? [], analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
            return VerifyRunner.Run(dir);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static void Codes(VerifyRun run, params string[] expected)
    {
        Assert.Equal(expected, run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3003");
    }

    private static VerificationResult[] Landings(VerifyRun run) => run.Results
        .Where(r => r.Claim == ModuleVcClaim.AliasLanding &&
            (r.TargetFunction.EndsWith(".F", StringComparison.Ordinal) || r.TargetFunction.EndsWith(".Uncarried", StringComparison.Ordinal)))
        .ToArray();

    [Theory]
    [InlineData("qualified-if", 2, false)]
    [InlineData("self-qualified-if", 2, false)]
    [InlineData("qualified-match", 2, false)]
    [InlineData("qualified-element", 2, true)]
    [InlineData("qualified-literal", 1, true)]
    [InlineData("inferred-outer", 1, false)]
    [InlineData("inferred-element", 1, true)]
    public void CheckedPayloads_RetainEveryObligation(string probe, int count, bool refused)
    {
        var run = Run(probe);
        Codes(run, Enumerable.Repeat("TRULIC3020", count).ToArray());
        var claims = Landings(run);
        Assert.Equal(count, claims.Length);
        Assert.All(claims, r => Assert.Equal(refused ? VerificationState.Refused : VerificationState.Failed, r.State));
        Assert.Equal(run.Diagnostics.Where(d => d.Code == "TRULIC3020").Select(d => (d.Location.Line, d.Location.Column)).Order(),
            claims.Select(r => (r.Line, r.Column)).Order());
    }

    [Theory]
    [InlineData("qualified-carried")]
    [InlineData("outer-named")]
    [InlineData("outer-reordered")]
    [InlineData("outer-holder")]
    public void CarriedPayloads_ExecuteAllRowsWithoutFalseUnusedRejection(string probe)
    {
        var run = Run(probe);
        Codes(run);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None && r.TargetFunction.EndsWith(".F", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void QualifiedCarriedPayload_RequiresItsRejectionRow()
    {
        var run = Run("qualified-carried", source => string.Join("\n", source.Split('\n')
            .Where(line => !line.Contains("verify \"bad\"", StringComparison.Ordinal))), ["TRULIC3002"]);
        Codes(run, "TRULIC3002");
        var error = Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3002");
        Assert.Equal("Rejection 'E.Bad' is used in function 'F' but has no verification", error.Message);
        Assert.Equal((12, 1), (error.Location.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("qualified-if")]
    [InlineData("self-qualified-if")]
    [InlineData("qualified-match")]
    public void QualifiedPayload_ARealPreconditionProvesEveryBranch(string probe)
    {
        var run = Run(probe, source => source.Replace("  verify \"t\"", "  rejects E.Bad\n  check m1.Length > 1 && m2.Length > 1 rejects E.Bad\n  verify \"bad\" { (true, Map {}, Map {}) rejects E.Bad }\n  verify \"bad2\" { (true, Map { \"a\": B { N: 3 }, \"b\": B { N: 7 } }, Map {}) rejects E.Bad }\n  verify \"t\"", StringComparison.Ordinal));
        Codes(run);
        Assert.Equal(2, Landings(run).Length);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void MixedOuterAndElementChecks_KeepTheirSeparateVerdicts()
    {
        var run = Run("outer-and-element");
        Codes(run, "TRULIC3020");
        var claims = Landings(run);
        Assert.Equal(2, claims.Length);
        Assert.Single(claims, r => r.State == VerificationState.Verified);
        var refused = Assert.Single(claims, r => r.State == VerificationState.Refused);
        Assert.Equal((refused.Line, refused.Column), (claims[0].Line, claims[0].Column));
        var error = Assert.Single(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((refused.Line, refused.Column), (error.Location.Line, error.Location.Column));
        Assert.Contains("BA", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReorderedInference_HasNoCheckedElementLanding()
    {
        var run = Run("inferred-element-reordered");
        Codes(run);
        Assert.Empty(Landings(run));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData("inferred-outer", "Later<Prices>", "Map<String, B>", null, "Prices", "Prices")]
    [InlineData("inferred-element", "Box<Count>", "Map<String, Integer>", null, "Map<String, Count>", "Count")]
    [InlineData("inferred-element-reordered", "Box<Integer>", "Map<String, Integer>", "Map<String, Integer>", null, null)]
    public void InferredFields_KeepTheirSourceAndDistinctSlotFacts(
        string probe, string instance, string source, string? slot, string? misfit, string? check)
    {
        var module = TrulicParser.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(Probe(probe), "*.trulic"))));
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var construct = (ConstructExpr)((LetStatement)function.Body!.Statements[0]).Value;
        var value = Assert.Single(construct.Assignments, a => a.Path.SequenceEqual(new[] { "V" })).Value;
        Assert.Equal(instance, analysis.Typed.TypeOf(construct)!.Type.Format());
        Assert.Equal(source, analysis.Typed.TypeOf(value)!.Type.Format());
        Assert.Equal(slot, analysis.Typed.SlotAt(value)?.Type.Format());
        Assert.Equal(misfit, analysis.Typed.MisfitSlotAt(value)?.Type.Format());
        Assert.Equal(check is null ? Array.Empty<string>() : new[] { check },
            LandingSites.ConversionLandingsAt(value, analysis).Concat(LandingSites.StoredContainerLandingsAt(value, analysis)).Select(l => l.Alias.Name));
    }

    [Theory]
    [InlineData("Box.Full", false)]
    [InlineData("Box<Prices>.Full", false)]
    [InlineData("Test.SelfQual.Box.Full", true)]
    public void LiteralPayload_UsesTheSameObligationAtEachResolvedOwner(string callee, bool self)
    {
        var run = Run("qualified-literal", source =>
        {
            if (self) source = source.Replace("module Test.App\nimport Test.Lib as L", "module Test.SelfQual\nunion Box<T> { Full(V: T) }", StringComparison.Ordinal);
            return source.Replace("L.Box.Full", callee, StringComparison.Ordinal);
        });
        Codes(run, "TRULIC3020");
        Assert.Equal(VerificationState.Refused, Assert.Single(Landings(run)).State);
    }

    [Theory]
    [InlineData("list-literal-box")]
    [InlineData("list-literal-holder")]
    [InlineData("list-builder-box")]
    [InlineData("list-builder-holder")]
    [InlineData("list-parameter-builder-box")]
    [InlineData("list-parameter-builder-holder")]
    [InlineData("list-stored-box")]
    public void ListConstruction_KeepsItsOuterAliasCheck(string probe)
    {
        var run = Run(probe);
        Codes(run, probe == "list-stored-box" ? ["TRULIC3005", "TRULIC3020"] : ["TRULIC3020"]);
        Assert.Equal(VerificationState.Refused, Assert.Single(Landings(run)).State);
    }
}
