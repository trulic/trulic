using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed class RejectionRepairBoundaryGridTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-rejection-repair-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private const string Alias = "type Code: Integer check value > 0 rejects Worse verify \"code\" { (1) == 1\n(0) rejects Worse }\n";
    private const string Record = "shape Code {\n N: Integer\n check N > 0 rejects Worse\n}\n"
        + "pure Land(n: Integer): Integer rejects Code.Worse verify \"land\" { (1) == 1\n(0) rejects Code.Worse } { return Code { N: n }.N; }\n";

    private static List<ModuleDecl> Modules(string source, bool record, bool imported) =>
        (imported ? new[] { "module Test.Library\n" + (record ? Record : Alias), source } : new[] { source }).Select(TrulicParser.Parse).ToList();

    private static string Header(bool record, bool imported) => "module Test.Use\n" + (imported ? "import Test.Library as L\n" : record ? Record : Alias);

    private void Write(string source, bool record, bool imported)
    {
        File.WriteAllText(Path.Combine(_root, "Use.trulic"), source);
        if (imported) File.WriteAllText(Path.Combine(_root, "Library.trulic"), "module Test.Library\n" + (record ? Record : Alias));
    }

    private static string At(string source, string marker)
    {
        var at = source.LastIndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0);
        return $"{source[..at].Count(c => c == '\n') + 1}:{at - source.LastIndexOf('\n', at)}";
    }

    [Theory]
    [InlineData(false, "E")]
    [InlineData(true, "E")]
    [InlineData(false, "Other")]
    [InlineData(true, "Other")]
    [InlineData(false, "Integer")]
    [InlineData(true, "Integer")]
    public void ExternCheck_JudgesTheEffectiveErrorChannel(bool ufcs, string returned)
    {
        var value = returned == "Integer" ? "7" : returned + "." + (returned == "E" ? "Bad" : "Spare");
        var library = "module Test.Lib\nerror E { Bad }\nerror Other { Spare }\n"
            + $"pure Mk(n: Integer): {returned} verify \"mk\" {{ (7) == {value} }} {{ return {value}; }}";
        var head = ufcs ? "n.Mk()" : "Mk(n)";
        var source = "extern module Test.Ext impl \"Ext.impl.cs\"\nimport Test.Lib\n"
            + "public extern F(n: Integer): Result<Integer, E>\nbecause \"test extern\"\n"
            + $"check n != 7 rejects {head}\nverify \"f\" {{ (1) == 1\n" + (returned == "E" ? "(7) rejects E.Bad\n" : "") + "}";
        var diagnostics = SemanticAnalyzer.Analyze(new[] { library, source }.Select(TrulicParser.Parse).ToList()).Diagnostics;
        Assert.Equal(returned == "E" ? Array.Empty<string>() : new[] { $"TRULIC3004@{At(source, head)}" },
            diagnostics.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
        if (returned != "E")
        {
            Assert.Equal($"Rejection value of '{returned}' is not carried by 'rejects E' in function 'F'", Assert.Single(diagnostics).Message);
            return;
        }
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), library);
        File.WriteAllText(Path.Combine(_root, "Ext.trulic"), source);
        File.WriteAllText(Path.Combine(_root, "Ext.impl.cs"), "using Trulic.Runtime;\nnamespace Test.Ext;\npublic static partial class ExtFunctions { private static partial Result<long, Test.Lib.E> F__Impl(long n) => Result.Ok<long, Test.Lib.E>(n); }");
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    public static IEnumerable<object[]> RowCells()
    {
        foreach (var subject in new[] { "function", "transition", "fact" })
            foreach (var record in new[] { false, true })
                foreach (var imported in new[] { false, true })
                    foreach (var payload in new[] { "", "(\"x\")", " { Foo: 1 }" })
                        yield return [subject, record, imported, payload];
    }

    [Fact]
    public void RowPopulation_CrossesAllSubjects() => Assert.Equal(36, RowCells().Count());

    [Theory]
    [MemberData(nameof(RowCells))]
    public void ForeignOwnedRow_UsesTheActualSubject(string subject, bool record, bool imported, string payload)
    {
        var expected = (imported ? "L." : "") + "Code.Worse" + payload;
        var source = Header(record, imported) + "error Fault { Bad }\n" + (subject switch
        {
            "function" => "pure F(n: Integer): Integer rejects Fault.Bad check n != 7 rejects Fault.Bad\nverify \"subject\" {\n(1) == 1\n(7) rejects Fault.Bad\n(7) rejects " + expected + "\n}\n{ return n; }",
            "transition" => "union Phase { Open\nDone }\nentity Job {\nId: Integer\nStatus: Phase\ntransitions on Status {\nFinish(n: Integer): Open => Done check n > 0 rejects Fault.Bad\nverify \"subject\" {\nFinish(Job.Fresh, 1) is { Status: Phase.Done }\nFinish(Job.Fresh, 0) rejects Fault.Bad\nFinish(Job.Fresh, 0) rejects " + expected + "\n}\n}\nexample Fresh { Id: 1\nStatus: Phase.Open }\n}",
            _ => "union Ev { Hit }\nshape Box {\nN: Integer\ntransitions {\ninit { N: 0 }\nEv {\nHit: _ => with { N: N + 1 } check N < 1 rejects Fault.Bad\n}\nverify \"subject\" {\n[Ev.Hit] is { N: 1 }\n[Ev.Hit, Ev.Hit] rejects Fault.Bad\n[Ev.Hit, Ev.Hit] rejects " + expected + "\n}\n}\n}",
        });
        var code = subject == "function" ? "TRULIC3004" : payload.Length == 0 ? null : payload[0] == '(' ? "TRULIC2096" : "TRULIC2070";
        var marker = code == "TRULIC2070" ? "Foo: 1" : expected;
        var diagnostics = SemanticAnalyzer.Analyze(Modules(source, record, imported)).Diagnostics;
        Assert.Equal(code is null ? Array.Empty<string>() : new[] { $"{code}@{At(source, marker)}" }, diagnostics.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
        if (code is not null) return;
        Write(source, record, imported);
        var run = VerifyRunner.Run(_root);
        var first = int.Parse(At(source, "verify \"subject\"").Split(':')[0], System.Globalization.CultureInfo.InvariantCulture);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None && r.SourceFile.EndsWith("Use.trulic", StringComparison.Ordinal) && r.Line >= first).ToList();
        Assert.Equal(new[] { VerificationState.Verified, VerificationState.Verified, VerificationState.Failed }, rows.Select(r => r.State));
    }

    public static IEnumerable<object[]> FixCells()
    {
        foreach (var record in new[] { false, true })
            foreach (var imported in new[] { false, true })
                foreach (var qualified in new[] { false, true })
                    foreach (var application in new[] { "name", "empty-call", "message", "braced" })
                        yield return [record, imported, qualified, application];
    }

    [Fact]
    public void FixPopulation_PinsEachApplication()
    {
        Assert.Equal(32, FixCells().Count());
        foreach (var application in new[] { "name", "empty-call", "message", "braced" })
            Assert.Equal(8, FixCells().Count(c => (string)c[3] == application));
    }

    [Theory]
    [MemberData(nameof(FixCells))]
    public void Fix_DeclinesAnOwnedApplicationTheCheckRefuses(bool record, bool imported, bool qualified, string application)
    {
        var owner = (imported ? "L." : "") + "Code.Worse";
        var head = (qualified ? owner : "Worse") + (application switch { "empty-call" => "()", "message" => "(\"x\")", "braced" => " {}", _ => "" });
        var source = Header(record, imported) + $"pure F(n: Integer): Integer rejects {owner}\nverify \"subject\" {{ (1) == 1\n(7) rejects {owner}\n}}\n{{ if (n == 7) {{ reject {head}; }} return n; }}";
        var modules = Modules(source, record, imported);
        var findings = IfRejectPreconditionAnalyzer.Collect(modules[^1], modules);
        var refused = application is "message" or "braced";
        Assert.Equal(refused ? 0 : 1, findings.Count);
        var rewritten = IfRejectRewriter.Rewrite(source, scopeModules: modules);
        Assert.Equal(refused ? 0 : 1, rewritten.Applied);
        if (refused) Assert.Equal(source, rewritten.Output);
        Assert.Equal(0, IfRejectRewriter.Rewrite(rewritten.Output!, scopeModules: modules).Applied);
        if (application == "message")
        {
            var diagnostic = Assert.Single(SemanticAnalyzer.Analyze(modules).Diagnostics);
            Assert.Equal(("TRULIC2172", At(source, head),
                    "'Code.Worse' is named, not built: the text after it in the type's check is the check's message, not a payload."),
                (diagnostic.Code, $"{diagnostic.Location.Line}:{diagnostic.Location.Column}", diagnostic.Message));
            return;
        }
        if (application == "braced") return;
        Write(rewritten.Output!, record, imported);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
