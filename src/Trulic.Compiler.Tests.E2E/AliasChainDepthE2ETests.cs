using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Alias unwrapping has no hop cap. An ACYCLIC chain of any length resolves its
/// union, emits its arms qualified, and unwraps its subject; a chain that
/// truncated silently past a cap would pass <c>compile check</c> and emit C#
/// that does not compile, which is the exact invariant this suite exists to
/// protect.
/// <para>
/// C# does not chain user-defined implicit conversions, so the verify manifest
/// cannot build the subject on its own (#630). Closed from both ends:
/// <c>EmitCoerced</c> writes the chain's hops out at the coercing positions —
/// an alias chain over a UNION is the same relation as one over a primitive —
/// and each alias struct emits one conversion per deeper chain type
/// (owner-walked), so the Roslyn id set is EMPTY at every length. A depth
/// limit is defensible; silently miscompiling past it is not, so termination
/// rests on cycle detection, which halts on every input because each step adds
/// a new <c>(name, scope)</c> pair drawn from finitely many declarations.
/// </para>
/// <para>
/// This suite asserts the PROPERTY rather than a boundary: chain length does not
/// change the answer. A boundary test would follow the constant and stay green
/// through exactly this miscompile.
/// </para>
/// </summary>
public class AliasChainDepthE2ETests
{
    private static string Chain(int hops)
    {
        var sb = new StringBuilder();
        sb.AppendLine("module P.Cap");
        sb.AppendLine("union Status {");
        sb.AppendLine("  Draft");
        sb.AppendLine("  Active(Level: Integer)");
        sb.AppendLine("}");
        sb.AppendLine("type A0: Status");
        for (var i = 1; i < hops; i++)
            sb.AppendLine($"type A{i}: A{i - 1}");
        sb.AppendLine($"pure Pick(s: A{hops - 1}): Integer");
        sb.AppendLine("  verify \"smoke\" {");
        sb.AppendLine("    (Status.Draft) == 0");
        sb.AppendLine("  }");
        sb.AppendLine("{");
        sb.AppendLine("  return match s {");
        sb.AppendLine("    Draft => 0");
        sb.AppendLine("    _ => 1");
        sb.AppendLine("  };");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static List<string> RoslynErrorIds(int hops)
    {
        var module = TrulicParser.Parse(Chain(hops));

        // Analysis stays clean at every length — which is exactly why a
        // truncating walk was dangerous rather than merely limited.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject([module], ["P.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasChainDepth_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return CompilationCache.Diagnostics(compilation)
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    public void ChainLength_DoesNotChangeWhatIsEmitted(int hops)
    {
        // The WHOLE id set, not "does not contain CS0103": an extra code at one
        // length and not another is the length-dependent behaviour this pins
        // against, whatever form it takes. Empty since the #630 chain
        // conversions landed — at every length, which is the property.
        Assert.Equal([], RoslynErrorIds(hops));
    }
}
