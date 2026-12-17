using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Pins the whole documentation output (<c>docs.json</c>, the Markdown page,
/// and the HTML page) of each <c>Fixtures/*.trulic</c> module against its
/// committed <c>&lt;fixture&gt;.doc.&lt;format&gt;</c> golden.
/// </summary>
public class DocArtifactGoldenTests
{
    private static readonly string FixturesDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Fixtures");

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var fixture in Directory.GetFiles(FixturesDir, "*.trulic")
                     .Select(p => Path.GetFileNameWithoutExtension(p))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            foreach (var format in new[] { "json", "md", "html" })
                data.Add(fixture, format);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DocOutput_MatchesGolden(string fixture, string format)
    {
        // One model with the analysis, as `trulic compile` builds it, renders all three formats.
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(FixturesDir, fixture + ".trulic")));
        var docs = DocSystemBuilder.Build([module], SemanticAnalyzer.Analyze([module])).System;
        var markdown = DocumentationMarkdownEmitter.Emit(docs, docs.Modules.Single());
        var mark = DocumentationHtmlEmitter.NewBadgeMark();
        var output = format switch
        {
            "json" => DocumentationJsonEmitter.Emit(docs),
            "md" => markdown,
            // The pinned Mermaid script is stood in for: its bytes are the CLI's and would bury the page in the diff.
            _ => DocumentationHtmlEmitter.Emit(
                docs, DocumentationMarkdownEmitter.ModulePages(docs, mark).ToList(), "/* mermaid.min.js */", mark),
        };

        GoldenFile.AssertMatches(
            Path.Combine(FixturesDir, $"{fixture}.doc.{format}"), output,
            $"Documentation drift for {fixture}.doc.{format}.");
    }
}
