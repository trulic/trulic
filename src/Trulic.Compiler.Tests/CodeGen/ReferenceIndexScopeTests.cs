using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The reference index (<c>docs.json</c>'s <c>referenceIndex</c>) reads each
/// referenced name where it is written, by the declaration it names there,
/// whatever order the modules arrive in. A type case a fact's head or an
/// arrow's source names was written in its union's module, so it names that
/// module's type even where the referrer imports no type of the name, imports
/// another, or declares its own (AQ-R5). A function's rejection channel names
/// the error its owner resolves to, written bare or behind a module qualifier,
/// as a whole error or a member, or an alias's rejection, which names the
/// alias (AQ-R6, AQ-R7). A shape's or an entity's check names its owner the
/// same way.
/// </summary>
public class ReferenceIndexScopeTests
{
    private const string A = "module P.A\n\nshape Box {\n  V: Integer\n}\n";

    private const string B = "module P.B\n\nimport P.A { Box }\n\nunion Hold(Box) {\n  Other\n}\n\n"
        + "pure MakeBox(): Box\n  verify \"make\" {\n    () is { V: 1 }\n  }\n{\n  return Box { V: 1 };\n}\n";

    private const string D = "module P.D\n\nshape Box {\n  W: String\n}\n";

    private static string C(string form, string referrer)
    {
        var import = referrer == "imports another" ? "import P.D\n" : "";
        var own = referrer == "declares its own" ? "shape Box {\n  X: Boolean\n}\n\n" : "";
        var block = form == "head"
            ? "shape View {\n  N: Integer\n\n  transitions {\n    init { N: 0 }\n\n    Hold {\n      Box: _ => with { N: N + 1 }\n"
                + "      Other: _ => unchanged\n    }\n\n    verify \"v\" {\n      [MakeBox()] is { N: 1 }\n      [Hold.Other] is { N: 0 }\n    }\n  }\n}\n"
            : "shape Desk {\n  Spot: Hold\n\n  transitions on Spot {\n    init Other\n\n    Free: Box => Other\n\n"
                + "    verify \"d\" {\n      Free(Desk { Spot: MakeBox() }) is { Spot: Hold.Other }\n    }\n  }\n}\n";
        return $"module P.C\n\nimport P.B {{ Hold, MakeBox }}\n{import}\n{own}{block}";
    }

    /// <summary>
    /// A type case read in its union's module: P.C's head or source names
    /// <c>Box</c>, Hold's case, which is P.A's, in each module order and
    /// whatever P.C has of its own named <c>Box</c>.
    /// </summary>
    [Theory]
    [InlineData("head", "imports none", false)]
    [InlineData("head", "imports none", true)]
    [InlineData("head", "imports another", false)]
    [InlineData("head", "imports another", true)]
    [InlineData("head", "declares its own", false)]
    [InlineData("head", "declares its own", true)]
    [InlineData("source", "imports none", false)]
    [InlineData("source", "imports none", true)]
    [InlineData("source", "imports another", false)]
    [InlineData("source", "imports another", true)]
    [InlineData("source", "declares its own", false)]
    [InlineData("source", "declares its own", true)]
    public void ATypeCase_NamesTheTypeItsUnionsModuleDeclares(string form, string referrer, bool referrerFirst)
    {
        var sources = new List<string> { A, B, C(form, referrer) };
        if (referrer == "imports another")
            sources.Insert(0, D);
        if (referrerFirst)
            sources.Reverse();
        var modules = sources.Select(TrulicParser.Parse).ToList();
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(["P.A.Box <- P.B, P.C", "P.B.Hold <- P.C"], Edges(modules));
    }

    /// <summary>
    /// A function's channel names the error its owner resolves to in the
    /// module that writes it: bare under a selective import, behind the
    /// import's alias, behind the module path's last segment or the full
    /// path, as the whole error or one member. A local error of the same name
    /// beside an import that brings <c>E</c> in is TRULIC2003, so a local
    /// namesake has no cell here.
    /// </summary>
    [Theory]
    [InlineData("import P.Lib { E }", "", false)]
    [InlineData("import P.Lib { E }", "", true)]
    [InlineData("import P.Lib as L", "L.", false)]
    [InlineData("import P.Lib as L", "L.", true)]
    [InlineData("import P.Lib", "Lib.", false)]
    [InlineData("import P.Lib", "Lib.", true)]
    [InlineData("import P.Lib", "P.Lib.", false)]
    [InlineData("import P.Lib", "P.Lib.", true)]
    public void ARejectionChannel_NamesTheErrorItsOwnerResolvesTo(string import, string qualifier, bool member)
    {
        const string library = "module P.Lib\n\nerror E {\n  Low\n}\n";
        var channel = $"{qualifier}E{(member ? ".Low" : "")}";
        var app = $"module P.App\n\n{import}\n\npure F(n: Integer): Integer\n  rejects {channel}\n"
            + $"  check n > 0 rejects {qualifier}E.Low\n  verify \"f\" {{\n    (1) == 1\n    (0) rejects {qualifier}E.Low\n  }}\n"
            + "{\n  return n;\n}\n";
        foreach (var order in new[] { new[] { library, app }, [app, library] })
        {
            var modules = order.Select(TrulicParser.Parse).ToList();
            Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal(["P.Lib.E <- P.App"], Edges(modules));
        }
    }

    /// <summary>
    /// A channel that names an alias's own rejection, bare (<c>rejects Neg</c>)
    /// or under the alias (<c>rejects Amount.Neg</c>), names the alias, which
    /// declares it, in each module order.
    /// </summary>
    [Theory]
    [InlineData("Neg")]
    [InlineData("Amount.Neg")]
    public void ARejectionChannel_NamesTheAliasWhoseRejectionItNames(string channel)
    {
        const string library = "module P.Lib\n\ntype Amount: Integer\n  check value > 0 rejects Neg\n"
            + "  verify \"a\" {\n    (1) == 1\n    (0) rejects Neg\n  }\n";
        var app = $"module P.App\n\nimport P.Lib\n\npure F(n: Integer): Integer\n  rejects {channel}\n"
            + $"  check n > 0 rejects {channel}\n  verify \"f\" {{\n    (1) == 1\n    (0) rejects {channel}\n  }}\n"
            + "{\n  return n;\n}\n";
        foreach (var order in new[] { new[] { library, app }, [app, library] })
        {
            var modules = order.Select(TrulicParser.Parse).ToList();
            Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal(["P.Lib.Amount <- P.App"], Edges(modules));
        }
    }

    /// <summary>
    /// A shape's or an entity's check names the error its owner resolves to
    /// in the record's module, bare under a selective import or behind the
    /// import's alias, in each module order. Another module's error of the
    /// same name gets no entry.
    /// </summary>
    [Theory]
    [InlineData("shape S", "import P.Lib { E }", "")]
    [InlineData("shape S", "import P.Lib as L", "L.")]
    [InlineData("entity S(K)", "import P.Lib { E }", "")]
    [InlineData("entity S(K)", "import P.Lib as L", "L.")]
    public void ARecordCheck_NamesTheErrorItsOwnerResolvesTo(string record, string import, string qualifier)
    {
        const string library = "module P.Lib\n\nerror E {\n  Low\n}\n";
        const string other = "module P.Other\n\nerror E {\n  Low\n}\n";
        var app = $"module P.App\n\n{import}\n\n{record} {{\n  K: Integer\n  check K > 0 rejects {qualifier}E.Low\n}}\n";
        const string verify = "module P.Verify\n\nimport P.App { S }\nimport P.Lib { E }\n\npure F(n: Integer): Integer\n"
            + "  rejects E\n  verify \"f\" {\n    (1) == 1\n    (0) rejects E.Low\n  }\n{\n  let s = S { K: n };\n  return s.K;\n}\n";
        foreach (var order in new[] { new[] { library, other, app, verify }, [verify, app, other, library] })
        {
            var modules = order.Select(TrulicParser.Parse).ToList();
            Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal(["P.App.S <- P.Verify", "P.Lib.E <- P.App, P.Verify"], Edges(modules));
        }
    }

    /// <summary>
    /// A record check that names an alias's rejection names the alias, which
    /// declares it, in each module order.
    /// </summary>
    [Fact]
    public void ARecordCheck_NamesTheAliasWhoseRejectionItNames()
    {
        const string library = "module P.Lib\n\ntype Amount: Integer\n  check value > 0 rejects Neg\n"
            + "  verify \"a\" {\n    (1) == 1\n    (0) rejects Neg\n  }\n";
        const string app = "module P.App\n\nimport P.Lib { Amount }\n\nshape S {\n  K: Integer\n  check K > 0 rejects Amount.Neg\n}\n";
        foreach (var order in new[] { new[] { library, app }, [app, library] })
        {
            var modules = order.Select(TrulicParser.Parse).ToList();
            Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal(["P.Lib.Amount <- P.App"], Edges(modules));
        }
    }

    /// <summary>
    /// A record check that names the module's own error makes no entry, also
    /// beside another module's error of the same name.
    /// </summary>
    [Fact]
    public void ARecordCheck_OfALocalError_MakesNoEntry()
    {
        const string library = "module P.Lib\n\nerror E {\n  Low\n}\n";
        const string app = "module P.App\n\nerror E {\n  Low\n}\n\nshape S {\n  K: Integer\n  check K > 0 rejects E.Low\n}\n";
        foreach (var order in new[] { new[] { library, app }, [app, library] })
        {
            var modules = order.Select(TrulicParser.Parse).ToList();
            Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

            Assert.Empty(Edges(modules));
        }
    }

    /// <summary>
    /// A transition's check and a command's <c>otherwise</c> name the error
    /// they reject with, in each module order.
    /// </summary>
    [Theory]
    [InlineData("    Go(k: Integer): A => B\n      check k > 0 rejects E.Low\n")]
    [InlineData("    Go(k: Integer) {\n      A => B when k > 0\n      otherwise rejects E.Low\n    }\n")]
    public void ACommandRejection_NamesItsError(string command)
    {
        const string library = "module P.Lib\n\nerror E {\n  Low\n}\n";
        var app = "module P.App\n\nimport P.Lib { E }\n\nunion State {\n  A, B\n\n  transitions {\n    init A\n\n" + command
            + "\n    verify \"go\" {\n      Go(A, 1) == B\n      Go(A, 0) rejects E.Low\n    }\n  }\n}\n";
        foreach (var order in new[] { new[] { library, app }, [app, library] })
        {
            var modules = order.Select(TrulicParser.Parse).ToList();
            Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

            Assert.Equal(["P.Lib.E <- P.App"], Edges(modules));
        }
    }

    private static string[] Edges(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules) =>
        [.. CrossModuleGraph.Build(modules).Select(edge => $"{edge.Module}.{edge.Name} <- {string.Join(", ", edge.ReferencedBy)}")];
}
