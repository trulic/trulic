using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed class RejectionRound2GridTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-effects-grid-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    public static IEnumerable<object[]> Cells()
    {
        foreach (var caller in new[] { "pure", "contextual", "extern" })
            foreach (var effect in new[] { "none", "reject", "emit", "both" })
                foreach (var route in new[] { "local", "imported", "transitive" })
                    foreach (var ufcs in new[] { false, true })
                        foreach (var clause in caller == "extern" ? new[] { "E" } : new[] { "E", "E.Bad", "E | Other" })
                            foreach (var fieldHead in new[] { false, true })
                                yield return [caller, effect, route, ufcs, clause, fieldHead];
    }

    [Fact]
    public void Population()
    {
        Assert.Equal(336, Cells().Count());
        Assert.Equal(48, Cells().Count(c => (string)c[0] == "extern"));
        Assert.Equal(168, Cells().Count(c => (bool)c[5]));
        foreach (var effect in new[] { "none", "reject", "emit", "both" })
            Assert.Equal(84, Cells().Count(c => (string)c[1] == effect));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void CheckCallsShareTheBodyEffectBoundary(string caller, string effect, string route, bool ufcs, string clause, bool fieldHead)
    {
        var rejects = effect is "reject" or "both";
        var emits = effect is "emit" or "both";
        var resultType = fieldHead ? "Box" : "E";
        var value = fieldHead ? "Box { Err: E.Bad }" : "E.Bad";
        var declarations = "error E { Bad }\nerror Other { Spare }\nunion Ev { Done(N: Integer) }\n"
            + (fieldHead ? "shape Box { Err: E }\n" : "")
            + "pure Mk(n: Integer): " + resultType + " " + (rejects ? "rejects E.Bad check n != 9 rejects E.Bad " : "")
            + "verify \"mk\" { (7) == " + value + (emits ? " emits [Ev.Done { N: 7 }]" : "")
            + (rejects ? "\n(9) rejects E.Bad" : "") + " } { " + (emits ? "emit Ev.Done { N: n }; " : "") + "return " + value + "; }\n"
            + "pure Risky(n: Integer): Integer rejects E.Bad check n != 5 rejects E.Bad verify \"risk\" { (1) == 1\n(5) rejects E.Bad } { return n; }\n";
        var imported = route != "local" || caller == "extern";
        if (imported) File.WriteAllText(Path.Combine(_root, "Lib.trulic"), "module Test.Lib\n" + declarations);
        var called = "Mk";
        var import = "import Test.Lib\n";
        if (route == "transitive")
        {
            File.WriteAllText(Path.Combine(_root, "Bridge.trulic"), "module Test.Bridge\nimport Test.Lib\npure Forward(n: Integer): " + resultType + " "
                + (rejects ? "rejects E.Bad " : "") + "verify \"forward\" { (7) == " + value + (emits ? " emits [Ev.Done { N: 7 }]" : "")
                + (rejects ? "\n(9) rejects E.Bad" : "") + " } { return Mk(n); }");
            import += "import Test.Bridge\n";
            called = "Forward";
        }
        var head = ufcs ? $"n.{called}()" : $"{called}(n)";
        if (fieldHead) head += ".Err";
        var source = caller == "extern" ? "extern module Test.Use impl \"Use.impl.cs\"\n" : "module Test.Use\n";
        source += imported ? import : declarations;
        source += caller == "extern" ? "public extern F(n: Integer): Result<Integer, E> because \"host\"\n" : $"{caller} F(n: Integer): Integer rejects {clause}\n";
        if (clause.Contains('|')) source += "check n != 8 rejects Other.Spare\n";
        source += $"check n != 7 rejects {head}\ncheck n != 9 rejects {head}\nverify \"f\" {{ (1) == {(caller == "extern" ? 42 : 1)}\n(7) rejects E.Bad\n(9) rejects E.Bad\n"
            + (clause.Contains('|') ? "(8) rejects Other.Spare\n" : "") + (caller == "extern" ? "}" : "(5) rejects E.Bad } { let x = Risky(n); return x; }");
        File.WriteAllText(Path.Combine(_root, "Use.trulic"), source);
        if (caller == "extern") File.WriteAllText(Path.Combine(_root, "Use.impl.cs"), "using Trulic.Runtime; namespace Test.Use; public static partial class UseFunctions { private static partial Result<long, Test.Lib.E> F__Impl(long n) => n == 1 ? Result.Ok<long, Test.Lib.E>(42) : throw new System.InvalidOperationException(\"host entered for rejected input\"); }");
        var modules = Directory.GetFiles(_root, "*.trulic").Select(path => Trulic.Compiler.Syntax.TrulicParser.Parse(File.ReadAllText(path))).ToList();
        var use = modules.Single(module => module.Name == "Test.Use");
        var function = use.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single(f => f.Name == "F");
        var analysis = Trulic.Compiler.Analysis.ModuleAnalysis.Build(use, modules);
        var rejected = function.Checks[^1].RejectsExpr;
        Assert.True(analysis.Typed.TypeOf(rejected)?.Type.Name == "E", $"Declared E head typed as {analysis.Typed.TypeOf(rejected)?.Type.Name}: {rejected}; visible={analysis.BareFunctionNames.Contains(called)}");
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics);
        var expectedRows = (rejects ? 2 : 1) + 2 + (route == "transitive" ? (rejects ? 2 : 1) : 0)
            + (caller == "extern" ? 3 : 4) + (clause.Contains('|') ? 1 : 0);
        Assert.Equal(expectedRows, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
