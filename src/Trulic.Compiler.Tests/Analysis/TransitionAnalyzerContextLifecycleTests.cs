using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The alias walk's module context is a THREAD-STATIC, and an entry point that
/// merely SETS it leaves it populated for whatever runs next on the same
/// thread — so a standalone-declaration analysis could read a previous
/// call's module set and resolve an alias against stale ASTs.
///
/// <para>That is the CLI-vs-LSP divergence class specifically: the language
/// server reuses threads and analyses standalone declarations constantly, so it
/// would see answers the CLI never produces, or the reverse. Every test here
/// therefore exercises the ORDERING — a single entry point in isolation cannot
/// observe the bug.</para>
///
/// <para>WHICH MUTATION MOVES WHICH TEST — the measured table, not a summary of
/// it. There are two barriers: every entry point ESTABLISHES its own context
/// (the module overload with its module set, everything else with none), and
/// <c>AliasContext</c> RESTORES the previous one on dispose. They are redundant
/// by design, so <em>no single mutation moves any test</em> — each row below
/// needs both halves broken:
/// <list type="table">
///   <item><term>restore only</term><description>nothing — every entry point
///   still establishes.</description></item>
///   <item><term>all standalone establishment only</term><description>nothing —
///   the module overload still restores.</description></item>
///   <item><term>both</term><description>every
///   <c>StandaloneOverload_IsOrderIndependent</c> row, and
///   <c>ModuleOverloadThenStandalone_OnOneThread_DoesNotLeakTheModuleSet</c>.</description></item>
///   <item><term>ONE overload's establishment only, + no restore</term>
///   <description>that overload's row alone.</description></item>
///   <item><term>module overload inherits instead of establishing, + no
///   restore</term><description>
///   <c>ModuleOverload_IsRepeatable_AndDoesNotDependOnAPreviousCall</c>.</description></item>
/// </list>
/// Recorded because a reader will otherwise mutate one barrier, see green, and
/// delete it — the redundancy is the point, and it is also what makes any
/// single-mutation claim about this suite false.</para>
///
/// <para>The axis is DERIVED from the type by reflection, each row gets its own
/// module and its own module call, and every row must prove it is non-vacuous
/// before its claim is allowed to mean anything: the per-test attributions
/// above are measured, not invented; CHAINING the probes after one module call
/// hides a per-overload defect, because a sibling overload's establishment
/// clears the leak in between; and a row that passes <em>empty</em> lists
/// reaches no code at all.</para>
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

    private const string Header = """
        module Z.Consumer
        import A.Lib { SA }

        """;

    /// <summary>A guarded, non-total match over an alias whose base union the
    /// consumer does NOT import — resolvable only with the module set.</summary>
    private const string FunctionDeclaration = """
        pure Weigh(s: SA, n: Integer): Integer {
          return match s {
            Draft when n > 0 => 0
            Active(k) => k
          };
        }
        """;

    /// <summary>
    /// The projection's shape is forced, not stylistic. <c>ProjectionScope</c>
    /// binds only <c>state</c> (to the projection name) and the handler's
    /// binding (to the EVENT VARIANT name), and <c>ResolveSubjectTypeName</c>
    /// follows member paths only through shape/entity fields — so
    /// <c>evt.Field</c> never pins. Naming the variant after the alias is the
    /// one spelling that types the binding as something the walk resolves.
    /// Measured both ways: <c>evt.S</c> over a <c>Bumped(S: SA)</c> variant
    /// produces nothing at any entry point, with or without the module set.
    /// </summary>
    private const string ProjectionDeclaration = """
        union Ev {
          SA(X: Integer)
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

    private const string CheckClauseDeclaration = """
        error BoxError {
          Bad
        }
        shape Box {
          S: SA
          check match S {
            Draft when 1 > 0 => false
            Active(k) => k > 0
          } rejects Bad
        }
        """;

    /// <summary>
    /// The standalone entry points, each with the declaration that reaches it
    /// and the EXACT code set its non-vacuity
    /// control must produce. Non-emptiness would not do: if
    /// <c>ResolveMatchSubject</c> kept emitting TRULIC2077 while
    /// <c>ResolveSubjectDomain</c> stopped producing TRULIC2097, a non-empty
    /// guard stays green while the row no longer exercises the guarded-arm
    /// check it exists for. A vacuity guard that is itself vacuous is worse
    /// than none, because it licenses trust.
    /// <para>
    /// Adding a row here is all a new overload needs — the reflection gate below
    /// fails until it is either listed or excluded with a reason.
    /// </para>
    /// </summary>
    public static TheoryData<string, string[]> StandaloneEntryPoints() => new()
    {
        // Both codes, because the fixture's `Draft` arm is guarded: TRULIC2077
        // names the variant no arm covers, and TRULIC2097 gives the totality
        // verdict. The pair is the EXACT set, which is what keeps this control
        // non-vacuous — the summary above says why non-emptiness would not do.
        { "function", [DiagnosticCodes.NonExhaustiveVariantMatch, DiagnosticCodes.GuardedArmCannotCloseMatch] },
        { "projection", [DiagnosticCodes.NonExhaustiveVariantMatch, DiagnosticCodes.GuardedArmCannotCloseMatch] },
        { "check-clause", [DiagnosticCodes.NonExhaustiveVariantMatch, DiagnosticCodes.GuardedArmCannotCloseMatch] },
    };

    /// <summary>
    /// <paramref name="visibleBase"/> switches the import between the selective
    /// form that HIDES the alias's base union — the scenario under test — and
    /// the unfiltered form that makes it visible, which is the non-vacuity
    /// control: with <c>Status</c> in scope the walk never needs the module set,
    /// so the standalone overload must diagnose on its own.
    /// </summary>
    private static string SourceFor(string entryPoint, bool visibleBase = false)
    {
        var header = visibleBase
            ? "module Z.Consumer\nimport A.Lib\n\n"
            : Header;
        return header + entryPoint switch
        {
            "function" => FunctionDeclaration,
            "projection" => ProjectionDeclaration,
            "check-clause" => CheckClauseDeclaration,
            _ => throw new ArgumentOutOfRangeException(nameof(entryPoint), entryPoint, null),
        };
    }

    private static IReadOnlyList<Diagnostic> Standalone(
        string entryPoint, ModuleDecl consumer, SymbolTable table)
    {
        switch (entryPoint)
        {
            case "function":
                return TransitionAnalyzer.CheckMatchExhaustiveness(
                    consumer.Declarations.OfType<FunctionDecl>().Single(), table);
            case "projection":
                return TransitionAnalyzer.CheckMatchExhaustiveness(
                    consumer.Declarations.OfType<ProjectionDecl>().Single(), table);
            case "check-clause":
                var box = consumer.Declarations.OfType<ShapeDecl>().Single();
                return TransitionAnalyzer.CheckMatchExhaustiveness(box.Checks, box.Fields, table);
            default:
                throw new ArgumentOutOfRangeException(nameof(entryPoint), entryPoint, null);
        }
    }

    private static (ModuleDecl Consumer, ModuleDecl Lib, SymbolTable Table) Build(string source)
    {
        var lib = TrulicParser.Parse(Lib);
        var consumer = TrulicParser.Parse(source);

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

    /// <summary>
    /// Each standalone overload must answer the same whether or not a module
    /// analysis ran before it on this thread.
    /// <para>
    /// EVERY ROW PROVES ITSELF NON-VACUOUS FIRST. A probe that reaches no code
    /// answers empty under both arms of the comparison and passes forever —
    /// which is exactly what the check-clause row did for three rounds while
    /// passing EMPTY check and field lists. Asserting that the same declaration
    /// DOES diagnose once the module set is available makes that impossible to
    /// repeat, for this row and for any row added later.
    /// </para>
    /// <para>
    /// EACH ROW GETS ITS OWN MODULE AND ITS OWN MODULE CALL. Measured: with the
    /// module set leaking and only ONE overload's establishment removed, a
    /// chained module-call-then-probe-each sequence stays green, because a
    /// sibling overload's establishment runs in between and clears the leak.
    /// Chaining turns the other overloads into accidental cleanup.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(StandaloneEntryPoints))]
    public void StandaloneOverload_IsOrderIndependent(string entryPoint, string[] expectedWhenVisible)
    {
        // NON-VACUITY, structural, and through THIS ENTRY POINT — not through
        // the module overload, which cannot see a projection handler's body at
        // all and would have passed the projection row for the wrong reason.
        // Same declaration, same overload, base union visible so no module set
        // is needed: it must produce EXACTLY the guarded-arm refusal this row
        // exists to exercise, not merely something.
        var (visible, _, visibleTable) = Build(SourceFor(entryPoint, visibleBase: true));
        Assert.Equal(
            expectedWhenVisible.OrderBy(c => c, StringComparer.Ordinal),
            Codes(Standalone(entryPoint, visible, visibleTable)).OrderBy(c => c, StringComparer.Ordinal));

        var (consumer, lib, table) = Build(SourceFor(entryPoint));

        // The isolation baseline: without a module set the walk cannot leave the
        // consumer's scope, the subject does not pin, and TRULIC2097 is skipped.
        var before = Codes(Standalone(entryPoint, consumer, table));
        Assert.Empty(before);

        TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]);

        Assert.Equal(before, Codes(Standalone(entryPoint, consumer, table)));
    }

    /// <summary>
    /// The AXIS, derived from the type rather than enumerated. Every public
    /// entry point on <see cref="TransitionAnalyzer"/> must be covered by a row
    /// above or excluded here with a reason a reviewer can check — so a new
    /// overload fails this test instead of quietly falling outside the claim.
    /// Counting is the test's job.
    /// </summary>
    [Fact]
    public void EveryPublicEntryPoint_IsCoveredByARow_OrExcludedWithAReason()
    {
        var covered = new HashSet<string>(StringComparer.Ordinal)
        {
            "CheckMatchExhaustiveness(FunctionDecl, SymbolTable)",
            "CheckMatchExhaustiveness(ProjectionDecl, SymbolTable)",
            "CheckMatchExhaustiveness(IReadOnlyList<CheckClause>, IReadOnlyList<FieldDecl>, SymbolTable)",
        };
        var excluded = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CheckMatchExhaustiveness(ModuleDecl, SymbolTable, IReadOnlyList<ModuleDecl>)"] =
                "the module overload IS the context establisher; its own repeatability is "
                + "ModuleOverload_IsRepeatable_AndDoesNotDependOnAPreviousCall",
            ["CheckExhaustiveness(ShapeDecl, SymbolTable)"] =
                "routes through CheckExhaustivenessCore, which never calls CheckMatchesIn and so "
                + "cannot reach the alias walk — it establishes no context and owes no claim",
            ["CheckExhaustiveness(EntityDecl, SymbolTable)"] =
                "same as the ShapeDecl overload",
            ["CheckExhaustiveness(UnionDecl, SymbolTable)"] =
                "same as the ShapeDecl overload: a union's own transitions block (#744) routes "
                + "through CheckExhaustivenessCore too",
        };

        var actual = typeof(TransitionAnalyzer)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name is "CheckMatchExhaustiveness" or "CheckExhaustiveness")
            .Select(m =>
                $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => Render(p.ParameterType)))})")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var unaccounted = actual.Where(s => !covered.Contains(s) && !excluded.ContainsKey(s)).ToList();
        Assert.True(unaccounted.Count == 0,
            "Entry points neither covered by a StandaloneOverload_IsOrderIndependent row nor "
            + "excluded with a reason:\n  " + string.Join("\n  ", unaccounted));

        var stale = covered.Concat(excluded.Keys).Where(s => !actual.Contains(s)).ToList();
        Assert.True(stale.Count == 0,
            "Listed entry points that no longer exist:\n  " + string.Join("\n  ", stale));
    }

    /// <summary>
    /// A parameter type rendered with its GENERIC ARGUMENTS. <c>Type.Name</c>
    /// gives <c>IReadOnlyList`1</c> for every closed list, so
    /// <c>IReadOnlyList&lt;CheckClause&gt;</c> and
    /// <c>IReadOnlyList&lt;SomethingElse&gt;</c> render identically — a new
    /// overload taking a different element type would match an existing key and
    /// pass the gate above with no theory row, which is the exact promise that
    /// gate makes. The derivation is itself a claim and gets the same scrutiny
    /// a hand-written list would.
    /// </summary>
    private static string Render(Type type) =>
        type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}"
              + $"<{string.Join(", ", type.GetGenericArguments().Select(Render))}>"
            : type.Name;

    [Fact]
    public void ModuleOverloadThenStandalone_OnOneThread_DoesNotLeakTheModuleSet()
    {
        // THE BUG, and the ordering IS the test. The module overload populates
        // the walk's context; the standalone overload must not inherit it.
        var (consumer, lib, table) = Build(Header + FunctionDeclaration);
        var func = consumer.Declarations.OfType<FunctionDecl>().Single();

        var fromModule = Codes(
            TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));
        var fromStandalone = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));

        // The exact set, not "contains": an extra code here would mean the
        // module arm is refusing the fixture for some other reason too, and the
        // contrast with the empty standalone arm would stop being about the
        // module set at all.
        Assert.Equal(
            [DiagnosticCodes.NonExhaustiveVariantMatch, DiagnosticCodes.GuardedArmCannotCloseMatch],
            fromModule.OrderBy(c => c, StringComparer.Ordinal));
        Assert.Empty(fromStandalone);
    }

    [Fact]
    public void ModuleOverload_IsRepeatable_AndDoesNotDependOnAPreviousCall()
    {
        // The other direction: a module analysis must not be affected by an
        // earlier one either, so the context is established per call rather
        // than merely cleared afterwards.
        var (consumer, lib, table) = Build(Header + FunctionDeclaration);

        var first = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));
        var second = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table, [consumer, lib]));
        var withoutModules = Codes(TransitionAnalyzer.CheckMatchExhaustiveness(consumer, table));

        Assert.Equal(first, second);
        Assert.Equal(
            [DiagnosticCodes.NonExhaustiveVariantMatch, DiagnosticCodes.GuardedArmCannotCloseMatch],
            first.OrderBy(c => c, StringComparer.Ordinal));
        // No module set: the same module overload declines, and having run WITH
        // one first must not change that.
        Assert.Empty(withoutModules);
    }
}
