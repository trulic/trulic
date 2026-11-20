using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class RejectionReferenceOriginTests
{
    private const string Error = "error E {\n  Low\n}\n";

    public static IEnumerable<object[]> Channels =>
        from channel in new[] { "member", "whole", "alias", "sole-public" }
        from reverse in new[] { false, true }
        from supplied in new[] { false, true }
        select new object[] { channel, reverse, supplied };

    [Theory]
    [MemberData(nameof(Channels))]
    public void AChannel_KeepsItsResolvedOwnerBesideALocalVariant(string channel, bool reverse, bool supplied)
    {
        var alias = channel == "alias";
        var name = alias ? "Amount" : "E";
        var library = "module P.Lib\n" + (alias
            ? "type Amount: Integer\n  check value > 0 rejects Neg\n  verify \"amount\" {\n    (1) == 1\n    (0) rejects Neg\n  }\n"
            : Error);
        var imports = channel == "sole-public"
            ? (reverse ? "import P.Hidden\nimport P.Lib as L\n" : "import P.Lib as L\nimport P.Hidden\n")
            : "import P.Lib as L\n";
        var local = channel is "sole-public" or "whole" ? "" : $"union L {{\n  {name}\n}}\n";
        var rejection = channel switch { "member" => "L.E.Low", "whole" => "L.E", "alias" => "L.Amount.Neg", _ => "L.E" };
        var check = alias ? "L.Amount.Neg" : "L.E.Low";
        var app = $"module P.App\n{imports}{local}pure F(n: Integer): Integer\n  rejects {rejection}\n"
            + $"  check n > 0 rejects {check}\n  verify \"f\" {{\n    (1) == 1\n    (0) rejects {(alias ? "Neg" : "Low")}\n  }}\n"
            + "{\n  return n;\n}\n";
        var sources = new List<string> { library, app };
        if (channel == "sole-public") sources.Add("module P.Hidden\nprivate " + Error);
        if (reverse) sources.Reverse();
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);

        var scope = ModuleAnalysis.Build(modules.Single(m => m.Name == "P.App"), modules);
        var function = modules.Single(m => m.Name == "P.App").Declarations.OfType<FunctionDecl>().Single();
        var owner = Assert.Single(RejectionChannels.Of(function, scope.RejectionDomains).Entries).Group;
        Assert.Equal(("P.Lib", name), (owner?.DeclaringModule, owner?.Name));
        Assert.Equal([$"P.Lib.{name} <- P.App"], Edges(modules));
        Assert.Equal([$"P.Lib.{name} <- P.App"], ModelEdges(DocSystemBuilder.Build(modules, supplied ? analysis : null).System));
    }

    private static string[] Edges(IReadOnlyList<ModuleDecl> modules) =>
        [.. CrossModuleGraph.Build(modules).Select(e => $"{e.Module}.{e.Name} <- {string.Join(", ", e.ReferencedBy)}")];

    private static string[] ModelEdges(DocSystem system) =>
        [.. system.ReferenceIndex.Select(e => $"{e.Module}.{e.Name} <- {string.Join(", ", e.ReferencedBy)}")];
}
