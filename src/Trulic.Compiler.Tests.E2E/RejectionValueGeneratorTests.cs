using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

public partial class CodegenPathParityTests
{
    [Theory]
    [InlineData("1517-r3-r3-n2-clause-free-check-emitting")]
    [InlineData("1517-r3-r3-n2-clause-free-imported")]
    public void GeneratorRefusesAnEmittingClauseFreeCheck(string name)
    {
        var directory = Path.Combine(Root, "src", "Trulic.Compiler.Tests.E2E", "probes", name);
        var inputs = Directory.GetFiles(directory, "*.trulic").Select(path => (path, File.ReadAllText(path))).ToList();
        var (_, diagnostics) = RunGenerator(inputs, null);
        Assert.Equal("TRULIC2141", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void GeneratorKeepsTheBoundFieldInARejection()
    {
        var directory = Path.Combine(Root, "src", "Trulic.Compiler.Tests.E2E", "probes", "1517-r3-r3-n1-field-direct-member-clause");
        var inputs = Directory.GetFiles(directory, "*.trulic").Select(path => (path, File.ReadAllText(path))).ToList();
        var (sources, diagnostics) = RunGenerator(inputs, null);
        Assert.Empty(diagnostics);
        var compilation = RoslynReferences.CreateCompilation(sources.Select(s => CSharpSyntaxTree.ParseText(s.Value, path: s.Key)), nrtStrict: true);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("r5-let")]
    [InlineData("r7-check-emitting")]
    [InlineData("r7-extern-check-emitting")]
    [InlineData("N1-extern-rejecting-ufcs")]
    public void GeneratorLowersFailedCheckEffects(string name)
    {
        var directory = Path.Combine(Root, "src", "Trulic.Compiler.Tests.E2E", "RejectionRound2", name);
        var inputs = Directory.GetFiles(directory, "*.trulic").Select(path => (path, File.ReadAllText(path))).ToList();
        var (sources, diagnostics) = RunGenerator(inputs, null);
        Assert.Empty(diagnostics);
        var trees = sources.Select(source => CSharpSyntaxTree.ParseText(source.Value, path: source.Key)).ToList();
        trees.AddRange(Directory.GetFiles(directory, "*.cs.txt").Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path)));
        Assert.DoesNotContain(RoslynReferences.CreateCompilation(trees, nrtStrict: true).GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeneratorRequiresRowsForEveryValueKind(bool multi)
    {
        var (_, diagnostics) = RunGenerator([(Path.Combine(Root, "Values.trulic"), RejectionValueEvidenceTests.Source("check", multi, false))], null);
        Assert.Equal(new[] { "TRULIC3002:Rejection 'E.Worse' is used in function 'F' but has no verification" },
            diagnostics.Select(d => $"{d.Id}:{d.GetMessage()}"));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void GeneratorEmitsErrorValuesThroughAliases(bool multi, int depth)
    {
        var source = RejectionValueEvidenceTests.Source("check", false, true)
            .Replace("error E { Bad, Worse }", "error E { Bad, Worse }\nerror Other { Spare }\ntype One: E\ntype Two: One", StringComparison.Ordinal)
            .Replace("Mk(n: Integer): E", "Mk(n: Integer): " + (depth == 0 ? "E" : depth == 1 ? "One" : "Two"), StringComparison.Ordinal);
        if (multi)
            source = source.Replace("rejects E\n", "rejects E | Other\ncheck n != 2 rejects Other.Spare\n", StringComparison.Ordinal)
                .Replace("verify \"f\" { (1) == 1", "verify \"f\" { (2) rejects Other.Spare\n(1) == 1", StringComparison.Ordinal);
        AssertGeneratorCompiles(source);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GeneratorChecksAndLowersRejectingHeads(bool foreign, bool ufcs)
    {
        var source = "module Test.Values\nerror E { Bad }\nerror Other { Spare }\n"
            + $"pure Mk(n: Integer): E rejects {(foreign ? "Other" : "E")} check n != 9 rejects {(foreign ? "Other.Spare" : "E.Bad")}\n"
            + $"verify \"mk\" {{ (7) == E.Bad\n(9) rejects {(foreign ? "Other.Spare" : "E.Bad")} }} {{ return E.Bad; }}\n"
            + "pure F(n: Integer): Integer rejects E\ncheck n == 1 rejects " + (ufcs ? "n.Mk()" : "Mk(n)")
            + "\nverify \"f\" { (1) == 1\n(7) rejects E.Bad\n(9) rejects E.Bad } { return n; }";
        if (!foreign) { AssertGeneratorCompiles(source); return; }
        var (_, diagnostics) = RunGenerator([(Path.Combine(Root, "Values.trulic"), source)], null);
        Assert.Equal(new[] { "TRULIC2028:Function 'F' rejects 'E' but calls 'Mk' which rejects 'Other'; use match to handle the rejection" },
            diagnostics.Select(d => $"{d.Id}:{d.GetMessage()}"));
    }

    private static void AssertGeneratorCompiles(string source)
    {
        var (sources, diagnostics) = RunGenerator([(Path.Combine(Root, "Values.trulic"), source)], null);
        Assert.Empty(diagnostics);
        var compilation = RoslynReferences.CreateCompilation(sources.Select(s => CSharpSyntaxTree.ParseText(s.Value, path: s.Key)), nrtStrict: true);
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }
}
