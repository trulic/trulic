using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The alias walk's module set is held in thread-static state — set by the
/// MODULE entry point, which is the only overload that receives one. The other
/// overloads (function, projection, check-clause) analyse a standalone
/// declaration and have no module set at all.
///
/// <para>If the module overload leaves that state populated, a later
/// standalone-declaration call ON THE SAME THREAD reads the PREVIOUS call's
/// module set, and an imported alias whose base is selectively hidden acquires
/// a domain from stale ASTs — where the same call in isolation declines. The
/// analysis result then depends on call ORDER.</para>
///
/// <para>That is the CLI-vs-LSP divergence class specifically: the language
/// server reuses threads and analyses standalone declarations constantly, so it
/// would see answers the CLI never produces, or the reverse. Every test here
/// therefore exercises the ORDERING — a single entry point in isolation cannot
/// observe the bug.</para>
///
/// <para>WHICH MUTATION MOVES WHICH TEST — the measured table, not a summary of
/// it. The fix has two barriers: every entry point ESTABLISHES its own context
/// (the module overload with its module set, everything else with none), and
/// <see cref="AliasContext"/> RESTORES the previous one on dispose. They are
/// redundant by design, so <em>no single mutation moves any test</em> — each row
/// below needs both halves broken:
/// <list type="table">
///   <item><term>restore only</term><description>nothing — every entry point
///   still establishes.</description></item>
///   <item><term>standalone establish only</term><description>nothing — the
///   module overload still restores.</description></item>
///   <item><term>both</term><description>
///   <c>ModuleOverloadThenStandalone_OnOneThread_DoesNotLeakTheModuleSet</c> and
///   <c>StandaloneOverloads_AreOrderIndependent_AcrossEveryEntryPoint</c>.</description></item>
///   <item><term>module overload inherits instead of establishing, + no
///   restore</term><description>
///   <c>ModuleOverload_IsRepeatable_AndDoesNotDependOnAPreviousCall</c>.</description></item>
/// </list>
/// Recorded because a reader will otherwise mutate one barrier, see green, and
/// delete it — the redundancy is the point, and it is also what makes any
/// single-mutation claim about this suite false. An earlier version of this
/// comment attributed one barrier to each test; #592 review round 14 measured
/// it and found neither attribution held.</para>
/// </summary>
public class TransitionAnalyzerContextLifecycleTests
{
    private const string Lib = """
        module A.Lib
        union Status {
          Draft
          Active(Level: Integer)
        }
        type SA: Status
        """;

    /// <summary>A guarded, non-total match over an alias whose base union the
    /// consumer does NOT import — resolvable only with the module set.</summary>
    private const string Consumer = """
        module Z.Consumer
        import A.Lib { SA }
        pure Weigh(s: SA, n: Integer): Integer {
          return match s {
            Draft when n > 0 => 0
            Active(k) => k
          };
        }
        """;

    private static (ModuleDecl Consumer, ModuleDecl Lib, SymbolTable Table) Build()
    {
        var lib = TrulicParser.Parse(Lib);
        var consumer = TrulicParser.Parse(Consumer);

        var libTable = new SymbolTable(lib.Name);
        libTable.Register(lib);
        var table = new SymbolTable(consumer.Name);
        table.Register(consumer);
        foreach (var import in consumer.Imports)
            table.ImportFrom(libTable, import);

        return (consumer, lib, table);
    }

    private static List<string> Codes(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(d => d.Code).ToList();

    [Fact]
    public void StandaloneFunctionOverload_InIsolation_Declines()
    {
        // The baseline the ordered case must reproduce. Without a module set,
        // the walk cannot leave the consumer's scope, `Status` is not visible,
        // the subject does not pin, and TRULIC2097 is skipped.
        var (consumer, _, table) = Build();
        var func = consumer.Declarations.OfType<FunctionDecl>().Single();

        Assert.Empty(Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table)));
    }

    [Fact]
    public void ModuleOverload_WithTheModuleSet_Fires()
    {
        // The control: the module overload DOES resolve it, so the two entry
        // points genuinely differ and the ordered test below is meaningful.
        var (consumer, lib, table) = Build();

        Assert.Contains(
            DiagnosticCodes.GuardedArmCannotCloseMatch,
            Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib])));
    }

    [Fact]
    public void ModuleOverloadThenStandalone_OnOneThread_DoesNotLeakTheModuleSet()
    {
        // THE BUG, and the ordering IS the test. The module overload populates
        // the walk's context; the standalone overload must not inherit it.
        var (consumer, lib, table) = Build();
        var func = consumer.Declarations.OfType<FunctionDecl>().Single();

        var fromModule = Codes(
            TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));
        var fromStandalone = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));

        Assert.Contains(DiagnosticCodes.GuardedArmCannotCloseMatch, fromModule);
        Assert.Empty(fromStandalone);
    }

    [Fact]
    public void StandaloneOverloads_AreOrderIndependent_AcrossEveryEntryPoint()
    {
        // Each standalone overload must answer the same whether or not a module
        // analysis ran before it on this thread. Asserted per overload, because
        // they establish their context separately and one could be missed.
        var (consumer, lib, table) = Build();
        var func = consumer.Declarations.OfType<FunctionDecl>().Single();

        var beforeFunc = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));
        var beforeChecks = Codes(TransitionAnalyzer.CheckMatchExhaustiveness([], [], table));

        TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]);

        Assert.Equal(beforeFunc, Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table)));
        Assert.Equal(beforeChecks, Codes(TransitionAnalyzer.CheckMatchExhaustiveness([], [], table)));
    }

    [Fact]
    public void ModuleOverload_IsRepeatable_AndDoesNotDependOnAPreviousCall()
    {
        // The other direction: a module analysis must not be affected by an
        // earlier one either, so the context is established per call rather
        // than merely cleared afterwards.
        var (consumer, lib, table) = Build();

        var first = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));
        var second = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));
        var withoutModules = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table));

        Assert.Equal(first, second);
        Assert.Contains(DiagnosticCodes.GuardedArmCannotCloseMatch, first);
        // No module set: the same module overload declines, and having run WITH
        // one first must not change that.
        Assert.Empty(withoutModules);
    }
}
