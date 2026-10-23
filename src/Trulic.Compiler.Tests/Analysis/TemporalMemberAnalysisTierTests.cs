using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class TemporalMemberAnalysisTierTests
{
    [Fact]
    public void NullModule_PreservesTheEmptyDiagnosticResult()
    {
        Assert.Empty(TemporalMemberAnalyzer.Analyze(null!, []));
    }

    [Fact]
    public void OriginalRoots_AgreeWithTheCorrespondingRewrittenAnalysis()
    {
        var sources = new[]
        {
            """
            module Alpha.Clock
            type Tick: Instant
            pure Source(value: Instant): Tick { return value; }
            """,
            """
            module Beta.Clock
            pure Source(value: Date): Date { return value; }
            """,
            """
            module App.Measure
            import Alpha.Clock as A
            import Beta.Clock as B
            union AuditEvent { Seen(At: Instant) }
            pure Good(at: Instant, zone: Zone): LocalDateTime { return A.Source(at).in(zone); }
            pure Bad(day: Date, zone: Zone): LocalDateTime { return B.Source(day).in(zone); }
            pure SameLocal(value: Instant): Instant { return value; }
            pure Ufcs(at: Instant, zone: Zone): LocalDateTime { return at.SameLocal().in(zone); }
            pure LetGood(at: Instant, zone: Zone): LocalDateTime { let local = A.Source(at); return local.in(zone); }
            pure BadArgument(at: Instant, day: Date): LocalDateTime { return at.in(day); }
            contextual Emits(at: Instant, zone: Zone): LocalDateTime { emit AuditEvent.Seen(at); return A.Source(at).in(zone); }
            contextual Stamp(at: Instant): Instant { emit AuditEvent.Seen(at); return at; }
            contextual ThroughEmits(at: Instant, zone: Zone): LocalDateTime { return Stamp(at).in(zone); }
            """,
        };
        var original = sources.Select(TrulicParser.Parse).ToList();
        var lookup = UfcsRewriter.BuildModuleLookup(original);
        var emits = UfcsRewriter.BuildCalleeEmits(original);
        var rewritten = original.Select(module => UfcsRewriter.RewriteModule(
            module, allModules: original, moduleLookup: lookup, calleeEmits: emits)).ToList();
        var expected = TemporalMemberAnalyzer.Analyze(original[2], original);
        var actual = TemporalMemberAnalyzer.Analyze(
            original[2], ModuleAnalysis.Build(rewritten[2], rewritten));
        var starved = TemporalMemberAnalyzer.Analyze(
            original[2], ModuleAnalysis.Build(rewritten[2], [rewritten[2]]));

        var expectedSites = DescribeSites(original[2], ModuleAnalysis.Build(original[2], original));
        var actualSites = DescribeSites(original[2], ModuleAnalysis.Build(rewritten[2], rewritten));

        Assert.Equal(expectedSites, actualSites);
        Assert.Equal(new[]
        {
            "5:60|Instant|Zone",
            "6:57|Date|Zone",
            // A UFCS call result has no declared type; its bound type is an
            // `Instant` (#1136).
            "8:60|Instant|Zone",
            "9:89|Instant|Zone",
            "10:66|Instant|Date",
            "11:93|Instant|Zone",
            // An emitting callee's call denotes its declared type: the
            // call-site lowering hoists it and reads `.Result` (#694).
            "13:74|Instant|Zone",
        }, actualSites);
        Assert.Equal(new[]
        {
            "TRULIC2111|Error|6:57|1|`.in` is defined on an `Instant`, and `B.Source(…)` is a `Date`. A `Date`, a `Time` and a `LocalDateTime` carry no zone already, so they need no projection.",
            "TRULIC2113|Error|10:66|1|`.in` takes a `Zone`, and `day` is a `Date`.",
        }, actual.Select(Describe).ToArray());
        Assert.Equal(
            new[] { "TRULIC2113|Error|10:66|1|`.in` takes a `Zone`, and `day` is a `Date`." },
            starved.Select(Describe).ToArray());
    }

    [Fact]
    public void AnEmittingCalleeReturningALocalDateTime_IsRefusedByTheMemberRule_NotByTheHostCompiler()
    {
        // An emitting callee's call denotes its declared type (#694), so `.in`
        // over one that returns a LocalDateTime is TRULIC2111 here, where it
        // used to reach Roslyn as CS1061 on a DomainOutcome<System.DateTime>.
        var module = TrulicParser.Parse("""
            module App.Measure
            union AuditEvent { Seen(At: Instant) }
            contextual Emits(at: Instant, zone: Zone): LocalDateTime { emit AuditEvent.Seen(at); return at.in(zone); }
            contextual ThroughEmits(at: Instant, zone: Zone): LocalDateTime { return Emits(at, zone).in(zone); }
            """);
        var rewritten = UfcsRewriter.RewriteModule(module, allModules: [module]);
        var diag = Assert.Single(TemporalMemberAnalyzer.Analyze(
            module, ModuleAnalysis.Build(rewritten, [rewritten])));
        Assert.Equal("TRULIC2111", diag.Code);
        Assert.Contains("`Emits(…)` is a `LocalDateTime`", diag.Message, StringComparison.Ordinal);
    }

    private static string[] DescribeSites(ModuleDecl module, ModuleAnalysis analysis) =>
        ExpressionRootEnumerator.Enumerate(module)
            .SelectMany(root => BoundSites.Collect(root, analysis, node =>
                node is CallExpr { Target: MemberAccessExpr { MemberName: "in" } }))
            .Select(site =>
            {
                var call = (CallExpr)site.Node;
                var target = (MemberAccessExpr)call.Target;
                var receiver = ExpressionTypes.BaseTypeOf(target.Object, site.Scope, analysis) ?? "?";
                var argument = ExpressionTypes.BaseTypeOf(call.Arguments[0], site.Scope, analysis) ?? "?";
                return $"{call.Location.Line}:{call.Location.Column}|{receiver}|{argument}";
            })
            .ToArray();

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Code}|{diagnostic.Severity}|{diagnostic.Location.Line}:{diagnostic.Location.Column}|{diagnostic.Length}|{diagnostic.Message}";
}
