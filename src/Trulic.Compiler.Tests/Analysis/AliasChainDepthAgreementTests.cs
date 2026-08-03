using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #592 review round 20. Round 19 removed the alias-walk owner's depth cap but
/// did not re-read the walks that had kept their own, so
/// <c>TransitionAnalyzer.ResolveAliasChain</c> — the fallback used by the
/// STANDALONE overloads and by the module overload called without
/// <c>allModules</c> — stayed bounded at 32 while the module pipeline became
/// unbounded.
/// <para>
/// The consequence was not a truncation but a FALSE REFUSAL. Past the bound the
/// chain stopped at an alias, <c>DomainOf</c> returned null, the match was
/// treated as open-domain, and a legal program — a guarded arm followed by
/// unguarded arms covering every variant — took a <b>non-overridable</b>
/// TRULIC2097. Measured at the regressed head:
/// </para>
/// <list type="table">
///   <item><term>2 and 32 hops</term><description>all three paths
///   clean</description></item>
///   <item><term>33 and 40 hops</term><description>standalone
///   <b>TRULIC2097</b>, module-without-module-set <b>TRULIC2097</b>, module
///   pipeline clean</description></item>
/// </list>
/// <para>
/// A false unsuppressable diagnostic on legal code is the failure mode
/// CLAUDE.md singles out, and this PR is what introduced the diagnostic. The
/// suite asserts AGREEMENT ACROSS ENTRY POINTS rather than a boundary, because
/// a boundary test would follow whatever bound survives — the mistake round 19
/// already made once.
/// </para>
/// </summary>
public class AliasChainDepthAgreementTests
{
    /// <summary>A LEGAL program behind <paramref name="hops"/> same-module
    /// aliases: one guarded arm, then unguarded arms covering every variant, so
    /// nothing is open and TRULIC2097 must not fire at any depth.</summary>
    private static string Source(int hops)
    {
        var sb = new StringBuilder();
        sb.AppendLine("module P.Deep");
        sb.AppendLine("union Status {");
        sb.AppendLine("  Draft");
        sb.AppendLine("  Active(Level: Integer)");
        sb.AppendLine("}");
        sb.AppendLine("type A0: Status");
        for (var i = 1; i < hops; i++)
            sb.AppendLine($"type A{i}: A{i - 1}");
        sb.AppendLine($"pure Pick(s: A{hops - 1}, n: Integer): Integer {{");
        sb.AppendLine("  return match s {");
        sb.AppendLine("    Draft when n > 0 => 0");
        sb.AppendLine("    Draft => 1");
        sb.AppendLine("    Active(k) => k");
        sb.AppendLine("  };");
        sb.AppendLine("}");
        return sb.ToString();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    public void EveryEntryPoint_AcceptsALegalMatch_AtAnyChainDepth(int hops)
    {
        var module = TrulicParser.Parse(Source(hops));
        var table = new SymbolTable(module.Name);
        table.Register(module);
        var func = module.Declarations.OfType<FunctionDecl>().Single();

        // All three paths that can reach the subject-domain walk. Asserted
        // empty, not "no TRULIC2097": any refusal of a legal program is the
        // defect, whichever code it arrives under.
        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));
        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(module, table));
        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(module, table, [module]));
    }
}
