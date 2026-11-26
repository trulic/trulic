using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class SelectiveRejectionReferenceTests
{
    public static IEnumerable<object[]> Cases =>
        from form in new[] { "fact", "function" }
        from listed in new[] { false, true }
        from reverse in new[] { false, true }
        from supplied in new[] { false, true }
        from supplier in listed ? ["import P.Other"] : new[] { "import P.Other", "import P.Lib as A { E }" }
        select new object[] { form, listed, reverse, supplied, supplier };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ASelectiveImport_ControlsTheRejectionOwnersEdge(string form, bool listed, bool reverse, bool supplied, string supplier)
    {
        const string library = "module P.Lib\nerror E {\n  Low\n}\nshape Other {\n  N: Integer\n}\n";
        const string other = "module P.Other\nerror E {\n  Low\n}\n";
        // The second import brings an `E` in bare: another module's, or the
        // same module's under another qualifier (#1458). Neither lets `L`
        // reach an `E` its own list leaves out.
        var imports = $"import P.Lib as L {{ Other{(listed ? ", E" : "")} }}\n{supplier}\n";
        const string local = "union L {\n  E\n}\n";
        var body = form == "fact"
            ? "union Ev {\n  Hit\n}\nshape View {\n  N: Integer\n  transitions {\n    init { N: 0 }\n    Ev {\n      Hit: _ => with { N: N + 1 }\n        check N < 1 rejects L.E.Low\n    }\n    verify \"facts\" {\n      [Ev.Hit] is { N: 1 }\n    }\n  }\n}\n"
            : "pure F(n: Integer): Integer\n  rejects L.E.Low\n  check n > 0 rejects L.E.Low\n  verify \"f\" {\n    (1) == 1\n  }\n{\n  return n;\n}\n";
        var sources = new List<string> { library, other, "module P.App\n" + imports + local + body };
        if (reverse) sources.Reverse();
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(new[] { listed ? "TRULIC2082" : "TRULIC2001", form == "fact" ? "TRULIC2123" : "TRULIC3002" },
            analysis.Diagnostics.Select(d => d.Code));
        if (form == "fact")
        {
            var app = modules.Single(m => m.Name == "P.App");
            var scope = ModuleAnalysis.Build(app, modules);
            var group = app.Declarations.OfType<ShapeDecl>().Single().Transitions!.Handles.Single();
            Assert.Equal(listed || supplier.StartsWith("import P.Lib", StringComparison.Ordinal) ? "P.Lib" : "P.Other",
                TransitionRejections.FactError(group, scope)?.DeclaringModule);
        }
        var graph = Edges(modules);
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System.ReferenceIndex
            .Select(e => $"{e.Module}.{e.Name} <- {string.Join(", ", e.ReferencedBy)}").ToArray();
        string[] expected = listed ? ["P.Lib.E <- P.App"] : [];
        Assert.Equal(expected, graph);
        Assert.Equal(expected, model);
    }

    private static string[] Edges(IReadOnlyList<ModuleDecl> modules) =>
        [.. CrossModuleGraph.Build(modules).Select(e => $"{e.Module}.{e.Name} <- {string.Join(", ", e.ReferencedBy)}")];
}
