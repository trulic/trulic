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
///   <item><term>all standalone establishment only</term><description>nothing —
///   the module overload still restores.</description></item>
///   <item><term>both</term><description>
///   <c>StandaloneOverloads_AreOrderIndependent_AcrossEveryEntryPoint</c> and
///   <c>ModuleOverloadThenStandalone_OnOneThread_DoesNotLeakTheModuleSet</c>.</description></item>
///   <item><term>the PROJECTION overload's establishment only, + no
///   restore</term><description>
///   <c>StandaloneOverloads_AreOrderIndependent_AcrossEveryEntryPoint</c>
///   alone.</description></item>
///   <item><term>module overload inherits instead of establishing, + no
///   restore</term><description>
///   <c>ModuleOverload_IsRepeatable_AndDoesNotDependOnAPreviousCall</c>.</description></item>
/// </list>
/// Recorded because a reader will otherwise mutate one barrier, see green, and
/// delete it — the redundancy is the point, and it is also what makes any
/// single-mutation claim about this suite false. An earlier version of this
/// comment attributed one barrier to each test; #592 review round 14 measured
/// it and found neither attribution held. Round 15 then found the table itself
/// blind to the projection entry point, and re-measured every row against all
/// three.</para>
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

    /// <summary>
    /// Guarded, non-total matches over an alias whose base union the consumer
    /// does NOT import — resolvable only with the module set. One per STANDALONE
    /// entry point that can reach the alias walk, so the suite exercises each
    /// rather than a representative.
    /// <para>
    /// The projection's shape is forced, not stylistic. `ProjectionScope` binds
    /// only `state` (to the projection name) and the handler's binding (to the
    /// EVENT VARIANT name), and `ResolveSubjectTypeName` follows member paths
    /// only through shape/entity fields — so `evt.Field` never pins. Naming the
    /// variant after the alias is the one spelling that types the binding as
    /// something the alias walk can resolve, and it is a legal program. Measured
    /// both ways: `evt.S` over a `Bumped(S: SA)` variant produces nothing at any
    /// entry point, with or without the module set.
    /// </para>
    /// </summary>
    private const string Consumer = """
        module Z.Consumer
        import A.Lib { SA }
        union Ev {
          SA(X: Integer)
        }
        pure Weigh(s: SA, n: Integer): Integer {
          return match s {
            Draft when n > 0 => 0
            Active(k) => k
          };
        }
        projection Tally handles Ev {
          init {
            N: 0,
          }

          when SA(evt) {
            return state with {
              N: match evt {
                Draft when state.N > 0 => 0
                Active(k) => k
              },
            };
          }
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

    /// <summary>
    /// Each standalone overload must answer the same whether or not a module
    /// analysis ran before it on this thread. Asserted per overload, because
    /// they establish their context separately and one could be missed.
    /// <para>
    /// THE NAME IS A CLAIM, so it is enumerated rather than sampled. Three
    /// public overloads reach <c>ResolveSubjectDomain</c> without a module set —
    /// <c>FunctionDecl</c>, <c>ProjectionDecl</c>, and the
    /// <c>CheckClause</c> list — and all three are here. (The
    /// <c>ShapeDecl</c>/<c>EntityDecl</c> <c>CheckExhaustiveness</c> overloads
    /// are public but route through <c>CheckExhaustivenessCore</c>, which never
    /// reaches the walk, so they establish no context and belong to no claim
    /// here.) An earlier version covered two of the three; #592 review round 15
    /// counted the overloads.
    /// </para>
    /// <para>
    /// EACH OVERLOAD GETS ITS OWN MODULE CALL, and that is load-bearing rather
    /// than tidy. Measured: with the module set leaking and only the PROJECTION
    /// overload's establishment removed, a chained
    /// module-call-then-three-probes sequence stays green, because the function
    /// overload's own establishment runs in between and clears the leak before
    /// the projection is reached. Chaining turns the other overloads into
    /// accidental cleanup, so a per-overload defect hides behind its
    /// neighbours — the same one-of-N shape the coverage gap itself was.
    /// </para>
    /// </summary>
    [Fact]
    public void StandaloneOverloads_AreOrderIndependent_AcrossEveryEntryPoint()
    {
        var (consumer, lib, table) = Build();
        var func = consumer.Declarations.OfType<FunctionDecl>().Single();
        var projection = consumer.Declarations.OfType<ProjectionDecl>().Single();

        List<string> Module() =>
            Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));

        var beforeFunc = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));
        var beforeProjection = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(projection, table));
        var beforeChecks = Codes(TransitionAnalyzer.CheckMatchExhaustiveness([], [], table));

        Module();
        Assert.Equal(beforeFunc, Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table)));

        Module();
        Assert.Equal(
            beforeProjection, Codes(TransitionAnalyzer.CheckMatchExhaustiveness(projection, table)));

        Module();
        Assert.Equal(beforeChecks, Codes(TransitionAnalyzer.CheckMatchExhaustiveness([], [], table)));
    }

    [Fact]
    public void StandaloneProjectionOverload_InIsolation_Declines()
    {
        // The projection baseline the ordered case must reproduce, so
        // "unchanged" above is measured against a known value rather than
        // against whatever the overload happens to return.
        var (consumer, _, table) = Build();
        var projection = consumer.Declarations.OfType<ProjectionDecl>().Single();

        Assert.Empty(TransitionAnalyzer.CheckMatchExhaustiveness(projection, table));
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
