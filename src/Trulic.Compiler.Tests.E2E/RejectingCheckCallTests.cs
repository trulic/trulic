using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed class RejectingCheckCallTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-rejecting-head-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    public static IEnumerable<object[]> Cells() =>
        from foreign in new[] { false, true } from ufcs in new[] { false, true }
        from imported in new[] { false, true } from position in new[] { "check", "body", "stored", "fix" }
        select new object[] { foreign, ufcs, imported, position };

    [Fact]
    public void Population() => Assert.Equal(32, Cells().Count());

    [Theory]
    [MemberData(nameof(Cells))]
    public void CheckHeadsPropagateTheCalleesRejection(bool foreign, bool ufcs, bool imported, string position)
    {
        var declarations = "error E { Bad }\nerror Other { Spare }\n"
            + $"pure Mk(n: Integer): E rejects {(foreign ? "Other" : "E")} check n != 9 rejects {(foreign ? "Other.Spare" : "E.Bad")}\n"
            + $"verify \"mk\" {{ (7) == E.Bad\n(9) rejects {(foreign ? "Other.Spare" : "E.Bad")} }} {{ return E.Bad; }}\n";
        var call = ufcs ? "n.Mk()" : "Mk(n)";
        var source = "module Test.Caller\n" + (imported ? "import Test.Library\n" : declarations)
            + "pure F(n: Integer): Integer rejects E\n"
            + (position == "check" ? $"check n == 1 rejects {call}\n" : "")
            + "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n(9) rejects E.Bad }\n"
            + (position == "check" ? "{ return n; }" : "{ if (n != 1) { " + (position == "stored" ? $"let e = {call}; reject e;" : $"reject {call};") + " } return n; }");
        var modules = (imported ? new[] { "module Test.Library\n" + declarations, source } : new[] { source }).Select(TrulicParser.Parse).ToList();
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        var advice = position is "body" or "fix" ? new[] { $"TRULIC6001:this `if`-reject can be expressed as a precondition: `check n == 1 rejects {call}`" } : [];
        Assert.Equal((foreign ? new[] { "TRULIC2028:Function 'F' rejects 'E' but calls 'Mk' which rejects 'Other'; use match to handle the rejection" } : Array.Empty<string>()).Concat(advice),
            diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        if (foreign)
        {
            Assert.Equal("'F' does not declare Other.Spare. Handle each in a match, or add it to the rejects clause.", diagnostics[0].Help);
            return;
        }
        if (position == "fix")
        {
            var rewrite = IfRejectRewriter.Rewrite(source, scopeModules: modules);
            Assert.Equal(1, rewrite.Applied);
            source = rewrite.Output!;
            Assert.Equal(0, IfRejectRewriter.Rewrite(source, scopeModules: modules).Applied);
        }
        File.WriteAllText(Path.Combine(_root, "Caller.trulic"), source);
        if (imported) File.WriteAllText(Path.Combine(_root, "Library.trulic"), "module Test.Library\n" + declarations);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(position == "body" ? advice : [], run.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        Assert.Equal(5, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
