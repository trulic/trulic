using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The zone reaches the reader (#795, ADR-0029).
/// <para>
/// A <c>Zone</c> arrives as a parameter, so the compiler proves the zone did
/// not come from the machine. That signature is also what a business reader
/// sees: without the parameter in the rendered document, "Sunday 02:00" names
/// no zone at all and the reader cannot tell which one a window means.
/// </para>
/// </summary>
public class ZoneDocArtifactTests
{
    private const string Source = """
        module Test.Windows

        /// Whether an instant falls in the weekly deletion window.
        pure InDeletionWindow(at: Instant, zone: Zone): Boolean {
          let local = at.in(zone);
          return local.Date.DayOfWeek == DayOfWeek.Sunday;
        }
        """;

    private static ModuleDecl Module() => TrulicParser.Parse(Source);

    [Fact]
    public void TheMarkdown_RendersTheZoneParameter()
    {
        var markdown = DocumentationMarkdownEmitter.Emit(Module());

        Assert.Contains("zone", markdown, System.StringComparison.Ordinal);
        Assert.Contains("Zone", markdown, System.StringComparison.Ordinal);
        Assert.Contains(
            "InDeletionWindow(at: Instant, zone: Zone): Boolean",
            markdown,
            System.StringComparison.Ordinal);
    }

    [Fact]
    public void TheJsonArtifact_CarriesTheZoneParameterWithItsType()
    {
        var module = Module();
        var json = JsonDocument.Parse(
            DocumentationJsonEmitter.Emit(
                [module], SemanticAnalyzer.Analyze([module])));

        var function = json.RootElement
            .GetProperty("modules")[0]
            .GetProperty("functions")
            .EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "InDeletionWindow");

        var parameters = function.GetProperty("params")
            .EnumerateArray()
            .Select(p => (Name: p.GetProperty("name").GetString(),
                          Type: p.GetProperty("type").GetString()))
            .ToArray();

        Assert.Equal([("at", "Instant"), ("zone", "Zone")], parameters);
    }
}
