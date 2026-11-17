using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Executes the hand-kept context, route and payload core.</summary>
/// <remarks>
/// CoreCases and the path spelling/form controls are hand-kept; an omitted context, route, payload or form receives no execution coverage here.
/// </remarks>
public sealed class RowRootDisclosureExecutionTests
{
    public static TheoryData<bool, bool, string, string> PathCases()
    {
        var cases = new TheoryData<bool, bool, string, string>();
        foreach (var dotted in new[] { false, true })
        foreach (var hidden in new[] { false, true })
        foreach (var form in new[] { "formula", "table", "cases", "source" })
        foreach (var use in new[] { "literal", "guard", "result" })
            cases.Add(dotted, hidden, form, use);
        return cases;
    }

    [Fact]
    public void PathCases_CrossEveryDeclaredSpellingProtectionAndForm() => Assert.Equal(48, PathCases().Count);

    [Theory]
    [MemberData(nameof(PathCases))]
    public void RecordPatternPaths_CompileExecuteBothArmsAndHideOnlyTaggedLiterals(bool dotted, bool hidden, string form, string use)
    {
        var value = use == "literal" ? "9137" : "m";
        var pattern = dotted ? $"Box {{ In.Pin: {value}, In.N: 2718 }}" : $"Box {{ In: {{ Pin: {value}, N: 2718 }} }}";
        var guard = use == "guard" ? " when m == 9137" : "";
        var result = use == "result" ? "m == 9137" : "true";
        var match = $"match b {{\n    {pattern}{guard} => {result}\n    _ => false\n}}";
        var body = form switch
        {
            "formula" => $"return ({match}) && true;",
            "table" when use == "guard" => $"return table () {{\n    () => {match}\n}};",
            "table" => $"return table (b) {{\n    ({pattern}) => {result}\n    (_) => false\n}};",
            "cases" => $"return {match};",
            _ => $"let r = {match};\nreturn r;",
        };
        var source = $$"""
            module Probe.Paths
            tag Secret propagates blocks [Logging]
            shape Leaf {
              {{(hidden ? "@Secret " : "")}}Pin: Integer
              N: Integer
            }
            shape Box { In: Leaf }
            pure Rule(b: Box): Boolean
              verify "branches" {
                (Box { In: Leaf { Pin: 9137, N: 2718 } }) == true
                (Box { In: Leaf { Pin: 0, N: 0 } }) == false
                {{(use == "literal" ? "" : "(Box { In: Leaf { Pin: 0, N: 2718 } }) == false")}}
              }
            {
            {{body}}
            }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var directory = Directory.CreateTempSubdirectory("trulic-pattern-disclosure-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "Paths.trulic"), source);
            var run = VerifyRunner.Run(directory);
            Assert.Empty(run.Diagnostics);
            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
            Assert.Equal(use == "literal" ? 2 : 3, rows.Count);
            Assert.Equal(rows.Count, rows.Select(r => (r.TargetFunction, r.EntryName)).Distinct().Count());
            Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
            var system = DocSystemBuilder.Build([module], analysis).System;
            var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
            var html = DocumentationHtmlEmitter.Emit(system,
                [new HtmlDocPage("m-Probe.Paths", "Probe.Paths", markdown, "Probe.Paths")], "");
            foreach (var output in new[] { DocumentationJsonEmitter.Emit(system), markdown, html })
            {
                Assert.Equal(!hidden, output.Contains("9137", StringComparison.Ordinal));
                Assert.Contains("2718", output, StringComparison.Ordinal);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    public static IEnumerable<object[]> CoreCases() => RowRootDisclosureFixture.Cases();

    [Theory]
    [MemberData(nameof(CoreCases))]
    public void EveryLegalCoreCell_CompilesAndExecutesItsRows(string context, string route, string payload, bool hidden)
    {
        var sources = RowRootDisclosureFixture.Sources(context, route, payload, hidden);
        Assert.Empty(SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics);
        var directory = Directory.CreateTempSubdirectory("trulic-root-owner-").FullName;
        try
        {
            for (var i = 0; i < sources.Length; i++) File.WriteAllText(Path.Combine(directory, $"M{i}.trulic"), sources[i]);
            var run = VerifyRunner.Run(directory);
            Assert.Empty(run.Diagnostics);
            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
            Assert.Equal((route == "none" ? 2 : 3) + (context == "rejection" ? 1 : 0), rows.Count);
            Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
