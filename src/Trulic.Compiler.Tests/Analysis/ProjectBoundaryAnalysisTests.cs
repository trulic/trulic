using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// What a module of one project can reach in another (ADR-0050): only a module of a project its own project
/// references directly, and only a declaration that the other project exports.
/// </summary>
public sealed class ProjectBoundaryAnalysisTests
{
    private static readonly string Base = Path.Combine(Path.GetTempPath(), "trulic-boundaries");

    private static string Folder(string project) => Path.Combine(Base, project);

    private static string File(string project, string name) => Path.Combine(Folder(project), name + ".trulic");

    private static ProjectBoundaries.Project Project(string name, string[] files, params string[] references) =>
        new(Folder(name), TrulicProjectConfig.Empty, [.. files.Select(f => File(name, f))], [.. references.Select(Folder)]);

    private static IReadOnlyList<Diagnostic> Analyze(
        ProjectBoundaries projects, params (string Project, string Name, string Source)[] files)
    {
        var result = SemanticAnalyzer.Analyze(
            [.. files.Select(f => TrulicParser.Parse(f.Source))],
            modulePaths: [.. files.Select(f => File(f.Project, f.Name))],
            projects: projects);
        return [.. result.ModuleDiagnostics
            .Where(d => d.ModuleName == "App.Orders" && d.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Diagnostic)];
    }

    private const string Orders = """
        module App.Orders
        import Lib.Money

        pure Total(a: Amount, b: Amount): Amount
        {
          return Add(a, b)

          verify "adds" { (Amount(1), Amount(2)) == Amount(3) }
        }
        """;

    private const string Money = """
        module Lib.Money

        type Amount: Integer

        pure Add(a: Amount, b: Amount): Amount
        {
          return Amount(a.Value + b.Value)

          verify "adds" { (Amount(1), Amount(2)) == Amount(3) }
        }
        """;

    [Fact]
    public void AModuleOfADirectReference_IsImportable()
    {
        var projects = new ProjectBoundaries([Project("App", ["Orders"], "Lib"), Project("Lib", ["Money"])]);

        Assert.Empty(Analyze(projects, ("App", "Orders", Orders), ("Lib", "Money", Money)));
    }

    [Fact]
    public void AModuleOnlyAReferenceOfAReferenceHolds_IsTrulic2195()
    {
        var projects = new ProjectBoundaries(
        [
            Project("App", ["Orders"], "Mid"),
            Project("Mid", ["Pass"], "Lib"),
            Project("Lib", ["Money"]),
        ]);
        const string pass = "module Mid.Pass\nimport Lib.Money\n";

        var error = Assert.Single(Analyze(projects, ("App", "Orders", Orders), ("Mid", "Pass", pass), ("Lib", "Money", Money)));

        Assert.Equal(DiagnosticCodes.ImportFromUnreferencedProject, error.Code);
        Assert.Equal("'Lib.Money' is a module of the project 'Lib', which the project 'App' does not reference", error.Message);
        Assert.Equal("add the folder of 'Lib' to 'references' in the trulic.json of 'App'", error.Help);
        Assert.Equal((2, 1), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ALibraryInternalExternOfAnotherProject_IsTrulic2196_AndItsPublicNeighbourIsNot()
    {
        const string hashing = """
            extern module Lib.Hashing impl "Hashing.impl.cs"

            public extern Digest(data: Bytes): Bytes
              because "the host hashes"
              verify "empty" { (Bytes.Empty) == Bytes.Empty }

            extern Mix(data: Bytes): Bytes
            """;
        const string orders = """
            module App.Orders
            import Lib.Hashing

            pure Seal(data: Bytes): Bytes
              rejects ExternFault
            {
              return Mix(Digest(data))

              verify "empty" { (Bytes.Empty) == Bytes.Empty }
            }
            """;
        var across = new ProjectBoundaries([Project("App", ["Orders"], "Lib"), Project("Lib", ["Hashing"])]);
        var within = new ProjectBoundaries([Project("App", ["Orders", "Hashing"])]);

        var error = Assert.Single(Analyze(across, ("App", "Orders", orders), ("Lib", "Hashing", hashing)));
        Assert.Empty(Analyze(within, ("App", "Orders", orders), ("App", "Hashing", hashing)));

        Assert.Equal(DiagnosticCodes.DeclarationNotExported, error.Code);
        Assert.Equal("'Mix' is internal to the project 'Lib': a module of the project 'App' cannot use it", error.Message);
        Assert.Equal((7, 10), (error.Location.Line, error.Location.Column));
    }
}
