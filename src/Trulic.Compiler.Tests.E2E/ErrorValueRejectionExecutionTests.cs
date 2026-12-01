using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <remarks>
/// Member-only clauses, clause-free heads and other subjects remain in
/// <see cref="RejectionHeadFamilyGridTests"/> and <see cref="ClauseFreeRejectionHeadGridTests"/>.
/// Refused value types are analysis-only cells in RejectionContract1517Tests.
/// </remarks>
/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed class ErrorValueRejectionExecutionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-error-value-" + Guid.NewGuid().ToString("N"));
    public ErrorValueRejectionExecutionTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void TableHeadWithCarriedMembersExecutes()
    {
        const string source = """
            module Test.Table
            error E { A, B, C }
            pure F(n: Integer): Integer rejects E.A | E.B
            verify "f" { (1) == 1
            (2) rejects E.A
            (3) rejects E.B }
            { if (n != 1) { reject table (n) { (2) => E.A
            (_) => E.B }; } return n; }
            """;
        AssertVerifiedRows(source, 3);
    }

    [Theory]
    [InlineData("if", false)]
    [InlineData("if", true)]
    [InlineData("match", false)]
    [InlineData("match", true)]
    public void ExternFaultHeadWithCarriedMembersExecutes(string form, bool check)
    {
        const string first = "ExternFault.Unexpected { Extern: \"f\", ExceptionType: \"first\", Detail: \"x\" }";
        const string second = "ExternFault.Unexpected { Extern: \"f\", ExceptionType: \"second\", Detail: \"x\" }";
        var head = form == "if" ? $"if (n == 2) {{ {first} }} else {{ {second} }}"
            : $"match n {{ 2 => {first}, _ => {second} }}";
        var source = "module Test.Builtin\npure F(n: Integer): Integer rejects ExternFault\n"
            + (check ? $"check n == 1 rejects {head}\n" : "")
            + $"verify \"f\" {{ (1) == 1\n(2) rejects {first}\n(3) rejects {second} }}\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        AssertVerifiedRows(source, 3);
    }

    public static IEnumerable<object[]> ConditionalHeads()
    {
        foreach (var form in new[] { "if", "match" })
            foreach (var check in new[] { false, true })
                foreach (var clause in new[] { "E", "E.A | E.B", "E.A" })
                    yield return [form, check, clause];
    }

    [Fact]
    public void ConditionalHeadPopulation() => Assert.Equal(12, ConditionalHeads().Count());

    [Theory]
    [MemberData(nameof(ConditionalHeads))]
    public void ConditionalHeadWithCarriedArmsExecutes(string form, bool check, string clause)
    {
        var second = clause == "E.A" ? "E.A" : "E.B";
        var head = form == "if" ? $"if (n == 2) {{ E.A }} else {{ {second} }}"
            : $"match n {{ 2 => E.A, _ => {second} }}";
        var source = "module Test.Conditional\nerror E { A, B }\n"
            + $"pure F(n: Integer): Integer rejects {clause}\n"
            + (check ? $"check n == 1 rejects {head}\n" : "")
            + $"verify \"f\" {{ (1) == 1\n(2) rejects E.A\n(3) rejects {second} }}\n"
            + (check ? "{ return n; }" : $"{{ if (n != 1) {{ reject {head}; }} return n; }}");
        AssertVerifiedRows(source, 3);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CheckWithAnOwnedRejectionInAnArmExecutes(bool record, bool mixed)
    {
        var owner = record ? "Box" : "Code";
        var declarations = record
            ? "shape Box { N: Integer\ncheck N > 0 rejects Low(\"too low\")\ncheck N < 100 rejects High(\"too high\") }\n"
                + "pure Land(n: Integer): Integer rejects Box.Low | Box.High\nverify \"land\" { (1) == 1\n(0) rejects Box.Low\n(100) rejects Box.High }\n"
                + "{ return Box { N: n }.N; }\n"
            : "type Code: Integer check value > 0 rejects Low(\"too low\")\ncheck value < 100 rejects High(\"too high\")\n"
                + "verify \"code\" { (1) == 1\n(0) rejects Low\n(100) rejects High }\n";
        var secondChannel = mixed ? "E" : $"{owner}.High";
        var secondMember = mixed ? "E.Bad" : secondChannel;
        var source = "module Test.Owned\nerror E { Bad }\n" + declarations
            + $"pure F(n: Integer): Integer rejects {owner}.Low | {secondChannel}\n"
            + $"check n == 1 rejects if (n == 2) {{ {owner}.Low }} else {{ {secondMember} }}\n"
            + $"verify \"f\" {{ (1) == 1\n(2) rejects {owner}.Low\n(3) rejects {secondMember} }}\n{{ return n; }}";
        AssertVerifiedRows(source, 6);
    }

    private void AssertVerifiedRows(string source, int count)
    {
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToArray();
        Assert.Equal(count, rows.Length);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData("Worse")]
    [InlineData("Code.Worse")]
    public void NamedRejectionsPreserveTheDeclaredMessageAndPayload(string member)
    {
        var source = $$"""
            module Test.Payloads
            type Code: Integer check value > 0 rejects Worse("declared here")
              verify "code" { (1) == 1
                (0) rejects Worse }
            error E { Bad(Why: String) }
            pure Shared(n: Integer): Integer rejects Code.Worse
              verify "shared" { (1) == 1
                (7) rejects Code.Worse }
            { if (n == 7) { reject {{member}}; } return n; }
            pure Payload(s: String): String rejects E
              verify "payload" { ("b") == "b"
                ("x") rejects E.Bad("kept") }
            { if (s == "x") { reject E.Bad("kept"); } return s; }
            pure Identity(n: Integer): Integer verify "id" { (1) == 1 } { return n; }
            """;
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToArray();
        Assert.Equal(7, rows.Length);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
        var assembly = AliasLandingE2ETests.CompileAndLoad(source);
        var rejection = AliasLandingE2ETests.Outcome(AliasLandingE2ETests.CallIn(assembly, "Shared", 7L));
        Assert.False(rejection.IsOk);
        Assert.Equal("declared here", rejection.Payload!.GetType().GetProperty("Message")!.GetValue(rejection.Payload));
    }

    [Fact]
    public void LegalGuard_PreservesEveryChannel()
    {
        const string source = "module Test.GuardChannels\nerror E { Bad }\nerror Other { Spare }\n"
            + "pure F(n: Integer): Integer rejects E | Other\ncheck n != 8 rejects Other.Spare\n"
            + "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n(8) rejects Other.Spare }\n"
            + "{ if (n == 7) { reject E.Bad; } return n; }";
        var file = Path.Combine(_root, "Module.trulic");
        File.WriteAllText(file, source);
        var before = VerifyRunner.Run(_root);
        Assert.DoesNotContain(before.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(3, before.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(before.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));
        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(1, rewrite.Applied);
        File.WriteAllText(file, rewrite.Output);
        var after = VerifyRunner.Run(_root);
        Assert.DoesNotContain(after.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(3, after.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(after.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(0, IfRejectRewriter.Rewrite(rewrite.Output!).Applied);
    }

    public static IEnumerable<object[]> Cells()
    {
        foreach (var form in new[] { "direct", "ufcs", "check", "check-ufcs", "stored" })
            foreach (var listed in new[] { false, true })
                foreach (var imported in new[] { false, true })
                    yield return [form, listed, imported];
    }

    [Fact]
    public void Population_IsTwenty() => Assert.Equal(20, Cells().Count());

    [Theory]
    [MemberData(nameof(Cells))]
    public void ErrorValue_CompilesAndRunsBothOutcomes(string form, bool listed, bool imported)
    {
        var source = "module Test.ErrorValue\nerror E { Bad }\nerror Other { Spare }\n"
            + "pure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad } { return E.Bad; }\n"
            + "pure F(n: Integer): Integer rejects " + (listed ? "E | Other" : "E") + "\n"
            + (listed ? "check n != 8 rejects Other.Spare\n" : "")
            + (form.StartsWith("check", StringComparison.Ordinal) ? "check n != 7 rejects " + (form == "check-ufcs" ? "n.Mk()" : "Mk(n)") + "\n" : "")
            + "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n" + (listed ? "(8) rejects Other.Spare\n" : "") + "}\n{ "
            + (form.StartsWith("check", StringComparison.Ordinal) ? "" : "if (n == 7) { " + (form == "stored" ? "let e = Mk(n); reject e;" : form == "ufcs" ? "reject n.Mk();" : "reject Mk(n);") + " } ")
            + "return n; }";
        var scope = new List<Trulic.Compiler.Ast.ModuleDecl>();
        if (imported)
        {
            var split = source.IndexOf("pure F", StringComparison.Ordinal);
            var library = source[..split].Replace("Test.ErrorValue", "Test.Library", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(_root, "Library.trulic"), library);
            scope.Add(TrulicParser.Parse(library));
            source = "module Test.ErrorValue\nimport Test.Library as L\n" + source[split..]
                .Replace("Integer rejects E", "Integer rejects L.E", StringComparison.Ordinal)
                .Replace("E.Bad", "L.E.Bad", StringComparison.Ordinal)
                .Replace("Other", "L.Other", StringComparison.Ordinal)
                .Replace("Mk(n)", "L.Mk(n)", StringComparison.Ordinal);
        }
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(listed ? 4 : 3, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));
        if (form is "direct" or "ufcs")
        {
            var rewrite = IfRejectRewriter.Rewrite(source, scopeModules: scope);
            Assert.Equal(1, rewrite.Applied);
            Assert.Equal(0, IfRejectRewriter.Rewrite(rewrite.Output!, scopeModules: scope).Applied);
            File.WriteAllText(Path.Combine(_root, "Module.trulic"), rewrite.Output);
            var converted = VerifyRunner.Run(_root);
            Assert.DoesNotContain(converted.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(listed ? 4 : 3, converted.Results.Count(r => r.Claim == ModuleVcClaim.None));
            Assert.All(converted.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));
        }
    }
}
