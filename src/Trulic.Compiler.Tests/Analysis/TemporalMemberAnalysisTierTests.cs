using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class TemporalMemberAnalysisTierTests
{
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
            pure Good(at: Instant, zone: Zone): DateTime { return A.Source(at).in(zone); }
            pure Bad(day: Date, zone: Zone): DateTime { return B.Source(day).in(zone); }
            pure SameLocal(value: Instant): Instant { return value; }
            pure Ufcs(at: Instant, zone: Zone): DateTime { return at.SameLocal().in(zone); }
            pure LetGood(at: Instant, zone: Zone): DateTime { let local = A.Source(at); return local.in(zone); }
            pure BadArgument(at: Instant, day: Date): DateTime { return at.in(day); }
            contextual Emits(at: Instant): Instant { emit AuditEvent.Seen(at); return A.Source(at); }
            pure ThroughEmits(at: Instant, zone: Zone): DateTime { return Emits(at).in(zone); }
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

        Assert.Equal(
            expected.Select(Describe).ToArray(),
            actual.Select(Describe).ToArray());
        Assert.Equal(new[] { "TRULIC2111|6:52", "TRULIC2113|10:61" },
            actual.Select(Describe).ToArray());
        Assert.NotEqual(actual.Select(Describe).ToArray(), starved.Select(Describe).ToArray());
    }

    private static string Describe(Trulic.Compiler.Diagnostics.Diagnostic diagnostic) =>
        $"{diagnostic.Code}|{diagnostic.Location.Line}:{diagnostic.Location.Column}";
}
