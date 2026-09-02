using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// <c>FunctionEmitter.EmitsAsExtensionMethod</c> claims to be THE single answer
/// to whether an emitted signature carries <c>this</c> on its first parameter.
/// This is the correspondence gate for that claim: for every function the
/// corpus declares, the predicate is compared against whether the EMITTED C#
/// signature actually carries the modifier.
/// <para>
/// Only one side is derived from the compiler's own vocabulary. The expected
/// side is the predicate; the actual side is read out of the emitted text (via
/// Roslyn, so a formatting change cannot silently turn the check into a
/// substring coincidence). Reading both from the predicate — or from a
/// hand-written table of function names — would assert a tautology: AGENTS.md,
/// "derive one side of a comparison, not both".
/// </para>
/// <para>
/// The rule was stated in two places before #621's batch: the predicate
/// resolved the receiver type WITHOUT an <c>EmitContext</c> while
/// <c>BuildParameterList</c> — the site that actually writes the modifier —
/// re-derived it inline WITH one. That is the #658 defect shape reproduced one
/// level up, and the two statements already disagreed (see
/// <c>probes/658-trait-shadows-scalar</c>). <c>BuildParameterList</c> now asks
/// the predicate, so this test compares the emitter against its own owner
/// rather than against a second opinion.
/// </para>
/// </summary>
public class ExtensionReceiverCorrespondenceTests
{
    /// <summary>
    /// One emitted function: what the predicate said, and what the emitted
    /// signature does.
    /// </summary>
    private sealed record Observation(
        string Module,
        string Function,
        FunctionKind Kind,
        bool PredicateSaysThis,
        bool EmittedCarriesThis);

    [Fact]
    public void Predicate_AgreesWithEveryEmittedSignature()
    {
        var observations = Observe();

        var disagreements = observations
            .Where(o => o.PredicateSaysThis != o.EmittedCarriesThis)
            .Select(o =>
                $"  {o.Module}.{o.Function} ({o.Kind}): predicate={o.PredicateSaysThis}, " +
                $"emitted carries `this`={o.EmittedCarriesThis}")
            .ToList();

        Assert.True(
            disagreements.Count == 0,
            "EmitsAsExtensionMethod disagrees with the emitted signature:\n"
            + string.Join("\n", disagreements));
    }

    /// <summary>
    /// The correspondence above is vacuous if every observation lands on the
    /// same side — an all-<see langword="false"/> corpus would agree with a
    /// predicate hard-wired to <see langword="false"/>. Both polarities must be
    /// present, and the <see cref="FunctionKind"/> axis is DERIVED from the
    /// enum, so a new function kind reddens this until the corpus exercises it.
    /// </summary>
    [Fact]
    public void Corpus_ExercisesBothPolarities_AndEveryFunctionKind()
    {
        var observations = Observe();

        Assert.Contains(observations, o => o.EmittedCarriesThis);
        Assert.Contains(observations, o => !o.EmittedCarriesThis);

        var kinds = Enum.GetValues<FunctionKind>();
        var missing = kinds
            .Where(k => !observations.Any(o => o.Kind == k))
            .ToList();
        Assert.True(
            missing.Count == 0,
            "No corpus function exercises these FunctionKinds: "
            + string.Join(", ", missing)
            + ". Add one — the predicate branches on kind.");

        // `Extern` is the one kind the predicate refuses outright: C# has no
        // `this` on a method whose body is a host call routed through a
        // wrapper. Pin it as a claim about the KIND, not about whichever
        // extern the stdlib happens to declare today.
        Assert.All(
            observations.Where(o => o.Kind == FunctionKind.Extern),
            o => Assert.False(o.EmittedCarriesThis));
    }

    /// <summary>
    /// The receiver axis, derived from what each corpus set declares rather
    /// than enumerated: the observations must cover a primitive receiver (no
    /// <c>this</c>), a user-typed receiver (<c>this</c>), and a zero-parameter
    /// function (no receiver at all) — the three ways
    /// <c>IsEligibleForThisModifier</c> can be reached.
    /// </summary>
    [Fact]
    public void Corpus_ExercisesEveryReceiverDisposition()
    {
        var observations = Observe();

        Assert.Contains(observations, o => o.Kind != FunctionKind.Extern && !o.EmittedCarriesThis);
        Assert.Contains(observations, o => o.Kind != FunctionKind.Extern && o.EmittedCarriesThis);
        Assert.Contains(observations, o => o.Function is "NoReceiver");
    }

    // -----------------------------------------------------------------------
    // Harness
    // -----------------------------------------------------------------------

    private static readonly Lazy<IReadOnlyList<Observation>> Cached = new(Collect);

    private static IReadOnlyList<Observation> Observe() => Cached.Value;

    /// <summary>
    /// Every module set the gate reads. Each set is analyzed and emitted
    /// together, so cross-module trait names resolve the way production
    /// resolves them.
    /// </summary>
    private static IEnumerable<string[]> ModuleSets()
    {
        yield return Directory.GetFiles(CorpusDir("examples"), "*.trulic");
        yield return Directory.GetFiles(CorpusDir("stdlib"), "*.trulic");
        // The receiver whose eligibility DEPENDS on the EmitContext: a trait
        // whose name shadows a built-in scalar. Without a context the head
        // resolves through the scalar table to `long` and is refused; with one
        // it is `IInteger` and eligible. This is the cell that made the two
        // statements of the rule disagree.
        yield return Directory.GetFiles(
            CorpusDir(Path.Combine("src", "Trulic.Compiler.Tests.E2E", "probes", "658-trait-shadows-scalar")),
            "*.trulic");
        yield return [Path.Combine(AppContext.BaseDirectory, "snapshots", "extension-receiver.trulic")];
        // The cell that separates the KIND guard from the TYPE guard: an
        // extern whose first parameter is a user-declared union. Every stdlib
        // extern takes `Bytes` or `String`, which the type test refuses on its
        // own, so without this the `Extern` guard is redundant across the
        // whole corpus — measured: removing it left all 1576 E2E tests green.
        yield return Directory.GetFiles(
            CorpusDir(Path.Combine("src", "Trulic.Compiler.Tests.E2E", "ExtensionReceiverFixtures")),
            "*.trulic");
    }

    private static List<Observation> Collect()
    {
        var observations = new List<Observation>();

        foreach (var files in ModuleSets())
        {
            var modules = files
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => TrulicParser.Parse(File.ReadAllText(f)))
                .ToList();

            var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            Assert.True(
                errors.Count == 0,
                "Corpus set is not analysis-clean, so it is not a program the pipeline would emit:\n"
                + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

            var context = EmitContext.Build(modules);

            foreach (var module in modules)
            {
                var emitted = CSharpEmitter.Emit(module, modules).ToList();
                Assert.NotEmpty(emitted);

                // Scope to the class FunctionEmitter emits into, named by the
                // compiler's own accessor. The host-boundary FACADE emits a
                // same-named overload that is deliberately NOT an extension
                // method (it takes the alias's underlying primitive and wraps
                // it), so an unscoped search would compare the predicate
                // against a signature it never claimed to describe.
                var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
                var methodsByName = emitted
                    .SelectMany(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)
                        .GetRoot()
                        .DescendantNodes()
                        .OfType<MethodDeclarationSyntax>())
                    .Where(m => m.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()
                        ?.Identifier.ValueText == functionsClass)
                    .ToLookup(m => m.Identifier.ValueText, StringComparer.Ordinal);

                foreach (var fn in module.Declarations.OfType<FunctionDecl>())
                {
                    var candidates = methodsByName[fn.Name]
                        .Where(m => m.ParameterList.Parameters.Count > 0)
                        .ToList();

                    // A function with no parameters emits no receiver at all;
                    // it still has to be OBSERVED, or the zero-param branch of
                    // the predicate would never be compared to anything.
                    var emittedCarriesThis = candidates.Count > 0
                        && candidates.Any(m => m.ParameterList.Parameters[0].Modifiers
                            .Any(t => t.IsKind(SyntaxKind.ThisKeyword)));

                    // An extern emits a public wrapper AND a host-bound impl;
                    // a divergence BETWEEN them would make "the emitted
                    // signature" ambiguous, so require agreement first.
                    var carrying = candidates.Count(m => m.ParameterList.Parameters[0].Modifiers
                        .Any(t => t.IsKind(SyntaxKind.ThisKeyword)));
                    Assert.True(
                        carrying == 0 || carrying == candidates.Count,
                        $"{module.Name}.{fn.Name}: emitted overloads disagree about `this` "
                        + $"({carrying} of {candidates.Count} carry it)");

                    observations.Add(new Observation(
                        module.Name,
                        fn.Name,
                        fn.Kind,
                        FunctionEmitter.EmitsAsExtensionMethod(fn, context),
                        emittedCarriesThis));
                }
            }
        }

        Assert.NotEmpty(observations);
        return observations;
    }

    /// <summary>
    /// A corpus directory, resolved from the REPOSITORY ROOT rather than from
    /// the first match walking up. Some corpora are content-copied next to the
    /// test assembly and some are not, so a first-match walk would silently
    /// read a stale copy for one and the working tree for another.
    /// </summary>
    private static string CorpusDir(string relative)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir, "src")) && Directory.Exists(Path.Combine(dir, "docs")))
            {
                var candidate = Path.Combine(dir, relative);
                if (Directory.Exists(candidate)) return candidate;
                throw new DirectoryNotFoundException($"Corpus directory '{relative}' not found under repository root {dir}");
            }
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException($"Repository root not found from {AppContext.BaseDirectory}");
    }
}
