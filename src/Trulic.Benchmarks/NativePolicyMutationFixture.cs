using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using VerificationPolicy = Trulic.Verification.VerificationPolicy;

namespace Trulic.Benchmarks;

internal sealed record NativeVariantLedger(NativeMutationIdentity Identity, MutationVariantOutcome Outcome,
    int OracleRows, int DisqualifiedRows, int ExecutedRows, bool SiteReached, bool InDenominator,
    string? EquivalenceVerdict, string? EquivalenceCode, string? EquivalenceCause);

internal sealed record NativeMutationLedger(string SourceSha256, string Module, string? Target,
    int ForallBlocks, int EffectiveOracleSize, int RefusedRows, int Denominator, int Distinguished,
    int Indistinguishable, int[] OutcomeCounts, string BaselineRows, NativeVariantLedger[] Variants);

/// <summary>
/// Setup verifies the complete baseline and initializes the compiler/runtime.
/// Measurement assesses all selected variants against that baseline and validates the ledger; it excludes CLI startup.
/// </summary>
internal sealed class NativePolicyMutationFixture
{
    private readonly string _scope;
    private readonly string _sha256;
    private readonly string? _target;
    private readonly MutationBaseline _baseline;
    private readonly BoundModule _baselineBound;
    private readonly NativeMutationIdentity[] _catalog;
    private readonly NativeMutationLedger? _expected;

    private NativePolicyMutationFixture(string scope, string sha256, string? target,
        MutationBaseline baseline, BoundModule baselineBound, NativeMutationIdentity[] catalog, NativeMutationLedger? expected)
    {
        _scope = scope;
        _sha256 = sha256;
        _target = target;
        _baseline = baseline;
        _baselineBound = baselineBound;
        _catalog = catalog;
        _expected = expected;
    }

    public static NativePolicyMutationFixture Create(string scope)
    {
        var (file, moduleName, sha256, target) = scope switch
        {
            "cli" => ("CliPolicy.trulic", "Trulic.Cli.CliPolicy",
                "F09D96E80C8CC9A121CC11456CBB37D2615A9B616729D7D4EBBF306698784444", (string?)null),
            "lsp" => ("LspPolicy.trulic", "Trulic.Lsp.LspPolicy",
                "96CCA99C593EAC86C9858E6DFBFECA07881EE19AC7B23CBE74C3A7B7906B8A8A", (string?)null),
            "worstof" => ("VerificationPolicy.trulic", "Trulic.Verification.VerificationPolicy",
                "D61F3B6231CD108314835FC4687A67FDE60FD4DB20203F9048AAF1AB5E7D1312", "Trulic.Verification.VerificationPolicy.WorstOf"),
            _ => throw new InvalidOperationException("Unknown native mutation fixture."),
        };
        var path = Path.Combine(AppContext.BaseDirectory, "native-policy-corpus", file);
        var source = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal);
        AssertSource(source, sha256);
        AssertSource(source.Replace("\n", "\r\n", StringComparison.Ordinal), sha256);
        var editRejected = false;
        try { AssertSource(source.Replace("pure ", "contextual ", StringComparison.Ordinal), sha256); }
        catch (InvalidOperationException) { editRejected = true; }
        if (!editRejected)
            throw new InvalidOperationException("Native source validation accepted a token edit.");
        var (module, diagnostics) = TrulicParser.TryParse(source);
        if (module is null || diagnostics.Count != 0)
            throw new InvalidOperationException("The native policy fixture has an unfamiliar module or declaration population.");
        var bound = HirBinder.Bind([module])[0];
        if (bound.Name != moduleName || bound.Imports.Length != 0 ||
            bound.Declarations.Any(declaration => declaration is not (BoundFunctionDecl or BoundUnionDecl)
                && !(scope == "worstof" && declaration is BoundShapeDecl { Name: "ReportOutcome", Checks.Length: 0, Transitions: null })))
            throw new InvalidOperationException("The native policy fixture has an unfamiliar module or declaration population.");
        var functions = bound.DeclarationsOf<BoundFunctionDecl>().ToArray();
        if (functions.Any(function => function.Forall.Length != 0))
            throw new InvalidOperationException("These native fixtures have zero `verify … forall` blocks.");
        var result = MutationBaseline.Run([path]);
        if (!result.IsOk)
            throw new InvalidOperationException("The complete native policy baseline is not green: " + result.Error);
        var baseline = result.Value;
        var baselineBound = HirBinder.Bind([baseline.Modules.Single()])[0];
        AssertBaseline(bound, baseline);
        AssertSpecificationControls(baselineBound);
        var catalog = NativePolicyMutationCatalog.Expected(scope, source, moduleName);
        var actualCatalog = CatalogOf(baseline, baselineBound, target);
        if (!actualCatalog.SequenceEqual(catalog))
            throw new InvalidOperationException("The actual native variant catalog differs from the independent source edits.");
        var expectationPath = Path.Combine(AppContext.BaseDirectory, "native-policy-expectations", scope + ".json");
        var expected = File.Exists(expectationPath)
            ? JsonSerializer.Deserialize<NativeMutationLedger>(File.ReadAllText(expectationPath))
            : null;
        var fixture = new NativePolicyMutationFixture(scope, sha256, target, baseline, baselineBound, catalog, expected);
        if (expected is not null)
        {
            fixture.AssertLedger(expected);
            fixture.AssertNegativeControls(expected);
        }
        return fixture;
    }

    public int RunValidated(int degree, string? cacheRoot = null)
    {
        if (_expected is null)
            throw new InvalidOperationException("The native outcome oracle requires a reviewed one-time capture.");
        var ledger = LedgerOf(RunReport(degree, cacheRoot));
        AssertLedger(ledger);
        return ledger.Variants.Length;
    }

    private MutationRunReport RunReport(int degree, string? cacheRoot)
    {
        if (degree < 1 || (_scope == "worstof" && degree != 1))
            throw new InvalidOperationException("Unsupported native benchmark degree.");
        using var runner = new MutationRunner();
        return runner.Run(_baseline, new MutationRunOptions
        {
            MaxDegreeOfParallelism = degree,
            IncludeProofTier = true,
            CheckEquivalence = true,
            VariantWallClock = TimeSpan.FromSeconds(60),
            TargetFqn = _target,
            CacheRoot = cacheRoot,
        });
    }

    private NativeMutationLedger LedgerOf(MutationRunReport report) => new(_sha256,
        _baseline.Modules.Single().Name, _target, 0, report.EffectiveOracleSize, report.RefusedVerifyRowCount,
        report.DenominatorSize, report.DistinguishedCount, report.IndistinguishableCount,
        Enum.GetValues<MutationVariantOutcome>().Select(outcome => report.Variants.Count(variant => variant.Outcome == outcome)).ToArray(),
        BaselineRowsOf(_baseline), report.Variants.Select(variant => new NativeVariantLedger(
            IdentityOf(VariantProperty.GetValue(variant)!, _baselineBound), variant.Outcome, variant.OracleRowCount,
            variant.DisqualifiedRowCount, variant.ExecutedRowCount, variant.SiteReached, variant.CountsInDenominator,
            variant.EquivalenceAssessment?.Verdict.ToString(), variant.EquivalenceAssessment?.DiagnosticCode,
            variant.EquivalenceAssessment?.Cause)).ToArray());

    private void AssertLedger(NativeMutationLedger actual)
    {
        if (actual.SourceSha256 != _sha256 || actual.Module != _baseline.Modules.Single().Name ||
            actual.Target != _target || actual.ForallBlocks != 0 || actual.EffectiveOracleSize != _baseline.EffectiveOracleSize ||
            actual.RefusedRows != 0 || actual.BaselineRows != BaselineRowsOf(_baseline) ||
            !actual.Variants.Select(variant => variant.Identity).SequenceEqual(_catalog))
            throw new InvalidOperationException("Native mutation source, baseline, or complete variant population changed.");
        var variants = actual.Variants;
        var counts = Enum.GetValues<MutationVariantOutcome>().Select(outcome => variants.Count(variant => variant.Outcome == outcome));
        if (!actual.OutcomeCounts.SequenceEqual(counts) || actual.Denominator != variants.Count(variant => variant.InDenominator) ||
            actual.Distinguished != variants.Count(variant => variant.InDenominator && variant.Outcome is
                MutationVariantOutcome.DistinguishedByRowFailure or MutationVariantOutcome.DistinguishedByDefect or MutationVariantOutcome.DistinguishedByProof) ||
            actual.Indistinguishable != variants.Count(variant => variant.Outcome == MutationVariantOutcome.Indistinguishable) ||
            variants.Any(variant => variant.Outcome is MutationVariantOutcome.Unassessed or MutationVariantOutcome.NoIndependentOracle))
            throw new InvalidOperationException("Native mutation counters disagree with their complete result population.");
        if (_expected is null || JsonSerializer.Serialize(actual) != JsonSerializer.Serialize(_expected))
            throw new InvalidOperationException("Native mutation outcomes, row work, reach, denominator, or equivalence assessment changed.");
    }

    private static void AssertBaseline(BoundModule module, MutationBaseline baseline)
    {
        if (baseline.Modules.Count != 1 || baseline.Modules[0].Name != module.Name || baseline.RefusedVerifyRowCount != 0)
            throw new InvalidOperationException("The complete native baseline lost a module or an oracle row.");
        var expected = module.DeclarationsOf<BoundFunctionDecl>()
            .SelectMany(function => function.Verify.Select(block =>
                (Target: module.Name + "." + function.Name, Count: block.Rows.Length)))
            .GroupBy(row => row.Target).ToDictionary(group => group.Key, group => group.Sum(row => row.Count), StringComparer.Ordinal);
        var actual = baseline.OracleRows.GroupBy(row => row.TargetFunction)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        if (!expected.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(actual.OrderBy(pair => pair.Key, StringComparer.Ordinal)) ||
            baseline.OracleRows.Any(row => row.State != VerificationState.Verified) ||
            baseline.Results.Any(row => VerificationStatePolicy.IsForall(row)))
            throw new InvalidOperationException("The native baseline does not execute every source verify row or invents a forall tier.");
        var sourceFile = CorpusPath(baseline.ModulePaths.Single());
        var expectedRows = module.DeclarationsOf<BoundFunctionDecl>()
            .SelectMany(function => function.Verify.SelectMany(block => block.Rows.Select(assertion =>
                (Target: module.Name + "." + function.Name, File: sourceFile,
                    assertion.Location.Line, assertion.Location.Column))))
            .OrderBy(row => row.Target, StringComparer.Ordinal).ThenBy(row => row.Line).ThenBy(row => row.Column).ToArray();
        var actualRows = baseline.OracleRows.Select(row =>
                (Target: row.TargetFunction, File: CorpusPath(row.SourceFile), row.Line, row.Column))
            .OrderBy(row => row.Target, StringComparer.Ordinal).ThenBy(row => row.Line).ThenBy(row => row.Column).ToArray();
        if (!actualRows.SequenceEqual(expectedRows))
            throw new InvalidOperationException("The native baseline omitted, duplicated, or relocated a source assertion.");
    }

    private static void AssertSource(string source, string expectedHash)
    {
        var canonical = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))) != expectedHash)
            throw new InvalidOperationException("The complete native policy source changed without updating its oracle.");
    }

    private static string BaselineRowsOf(MutationBaseline baseline) => JsonSerializer.Serialize(baseline.Results
        .Select(row => row with
        {
            SourceFile = CorpusPath(row.SourceFile),
            ConsumedSymbols = row.ConsumedSymbols?.OrderBy(reference => reference.Symbol, StringComparer.Ordinal)
                .ThenBy(reference => reference.ContentHash).ToArray(),
            ConsumedProofs = row.ConsumedProofs?.OrderBy(reference => reference.Symbol, StringComparer.Ordinal)
                .ThenBy(reference => reference.ContentHash).ToArray(),
        }).ToArray());

    private static string CorpusPath(string sourceFile)
    {
        var relative = Path.GetRelativePath(AppContext.BaseDirectory, sourceFile).Replace('\\', '/');
        if (!relative.StartsWith("native-policy-corpus/", StringComparison.Ordinal))
            throw new InvalidOperationException("A native baseline row escaped its frozen corpus directory.");
        return relative;
    }

    private static NativeMutationIdentity[] CatalogOf(MutationBaseline baseline, BoundModule baselineBound, string? target)
    {
        var source = new GeneratorVariantSource();
        var method = typeof(IMutationVariantSource).GetMethod("VariantsOf")!;
        var variants = (IEnumerable)method.Invoke(source, [baseline.Modules.Single(), baseline.Modules, baseline.SourceOf(baseline.Modules.Single())])!;
        return variants.Cast<object>().Select(variant => IdentityOf(variant, baselineBound))
            .Where(identity => target is null || identity.Target == target)
            .OrderBy(identity => identity.Line).ThenBy(identity => identity.Column).ToArray();
    }

    private static readonly PropertyInfo VariantProperty = typeof(MutationVariantResult).GetProperty("Variant")!;

    private static NativeMutationIdentity IdentityOf(object variant, BoundModule original)
    {
        var type = variant.GetType();
        object? Read(string property) => type.GetProperty(property)!.GetValue(variant);
        var module = (ParsedModule)Read("Module")!;
        var boundModule = HirBinder.Bind([module])[0];
        AssertVariantModule(boundModule, original);
        var target = (string)Read("TargetFqn")!;
        var location = (SourceLocation)Read("Location")!;
        var end = (SourceLocation?)Read("End") ?? throw new InvalidOperationException("A native variant lost its source span.");
        return new NativeMutationIdentity(target, Read("SubjectKind")!.ToString()!, Read("Op")!.ToString()!,
            location.Line, location.Column, end.Line, end.Column, (string)Read("Original")!, (string)Read("Replacement")!,
            LogicHasher.HirModuleHash(boundModule), LogicHasher.ComputeTargetHashes([module])[target]);
    }

    private static void AssertVariantModule(BoundModule module, BoundModule original)
    {
        if (module.Name != original.Name || module.IsExtern != original.IsExtern
            || !module.Imports.Select(i => i.Module).SequenceEqual(original.Imports.Select(i => i.Module), StringComparer.Ordinal)
            || module.Declarations.Length != original.Declarations.Length)
            throw new InvalidOperationException("A native variant changed its module metadata or declaration population.");
        for (var index = 0; index < module.Declarations.Length; index++)
        {
            var actual = module.Declarations[index];
            var expected = original.Declarations[index];
            if (actual is BoundFunctionDecl function && expected is BoundFunctionDecl baselineFunction)
            {
                if (function.Name != baselineFunction.Name
                    || function.Visibility != baselineFunction.Visibility
                    || function.Kind != baselineFunction.Kind
                    || !function.Parameters.Select(p => (p.Name, p.Type.Spelling))
                        .SequenceEqual(baselineFunction.Parameters.Select(p => (p.Name, p.Type.Spelling)))
                    || function.ReturnType.Spelling != baselineFunction.ReturnType.Spelling
                    || function.Checks.Length != baselineFunction.Checks.Length
                    || !function.Checks.Zip(baselineFunction.Checks).All(pair =>
                        LogicHasher.HirStructureHash(pair.First) == LogicHasher.HirStructureHash(pair.Second))
                    || function.Verify.Length != baselineFunction.Verify.Length
                    || !function.Verify.Zip(baselineFunction.Verify).All(pair =>
                        pair.First.Name == pair.Second.Name
                        && LogicHasher.HirStructureHash(pair.First) == LogicHasher.HirStructureHash(pair.Second))
                    || function.Forall.Length != baselineFunction.Forall.Length
                    || !function.Forall.Zip(baselineFunction.Forall).All(pair =>
                        pair.First.Name == pair.Second.Name
                        && LogicHasher.HirStructureHash(pair.First) == LogicHasher.HirStructureHash(pair.Second)))
                    throw new InvalidOperationException("A native variant changed a declaration contract or its specification oracle.");
            }
            else if (actual.GetType() != expected.GetType()
                || actual.Name != expected.Name
                || LogicHasher.HirStructureHash(actual) != LogicHasher.HirStructureHash(expected))
                throw new InvalidOperationException("A native variant changed a non-function declaration.");
        }
    }

    private static void AssertSpecificationControls(BoundModule original)
    {
        var tree = original.Syntax.SyntaxTree!;
        var text = tree.Text;
        var syntax = ModuleSyntax.Of(tree)!;
        var function = syntax.Declarations.OfType<FunctionDeclarationSyntax>().First(declaration => declaration.VerifyBlocks.Count > 0);
        foreach (var changedSource in new[]
        {
            TextChange.Apply(text, [new TextChange(function.VerifyBlocks[0].Node.Span, "")]),
            TextChange.Apply(text, [new TextChange(function.NameToken!.Span, function.Name + "Changed")]),
            text + "\n" + text.Substring(function.Node.Span.Start, function.Node.Span.Length),
            text.Replace("module " + original.Name, "module Changed", StringComparison.Ordinal),
        })
        {
            var changed = HirBinder.Bind([TrulicParser.Parse(changedSource)])[0];
            var rejected = false;
            try { AssertVariantModule(changed, original); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected)
                throw new InvalidOperationException("Native variant validation accepted a changed specification or declaration contract.");
        }
    }

    private void AssertNegativeControls(NativeMutationLedger valid)
    {
        var changed = new List<NativeMutationLedger>
        {
            valid with { SourceSha256 = "stale" }, valid with { Module = "stale" }, valid with { Target = "stale" },
            valid with { ForallBlocks = 1 }, valid with { EffectiveOracleSize = valid.EffectiveOracleSize + 1 },
            valid with { RefusedRows = 1 }, valid with { Denominator = valid.Denominator + 1 },
            valid with { Distinguished = valid.Distinguished + 1 }, valid with { Indistinguishable = valid.Indistinguishable + 1 },
            valid with { BaselineRows = "[]" }, valid with { OutcomeCounts = [] },
            valid with { Variants = valid.Variants.Skip(1).ToArray() },
            valid with { Variants = [.. valid.Variants, valid.Variants[0]] },
        };
        if (valid.Variants.Length > 1)
        {
            changed.Add(valid with { Variants = valid.Variants.Reverse().ToArray() });
            var identities = valid.Variants.ToArray();
            identities[0] = identities[0] with { Identity = valid.Variants[1].Identity };
            identities[1] = identities[1] with { Identity = valid.Variants[0].Identity };
            changed.Add(valid with { Variants = identities });
        }
        for (var index = 0; index < valid.Variants.Length; index++)
        {
            var row = valid.Variants[index];
            var identities = new[]
            {
                row.Identity with { Target = "stale" }, row.Identity with { SubjectKind = "stale" },
                row.Identity with { Operator = "stale" }, row.Identity with { Line = row.Identity.Line + 1 },
                row.Identity with { Column = row.Identity.Column + 1 }, row.Identity with { EndLine = row.Identity.EndLine + 1 },
                row.Identity with { EndColumn = row.Identity.EndColumn + 1 }, row.Identity with { Original = "stale" },
                row.Identity with { Replacement = "stale" }, row.Identity with { VariantModuleHash = row.Identity.VariantModuleHash ^ 1 },
                row.Identity with { VariantLogicHash = row.Identity.VariantLogicHash ^ 1 },
            };
            foreach (var identity in identities)
                changed.Add(Replace(valid, index, row with { Identity = identity }));
            foreach (var outcome in Enum.GetValues<MutationVariantOutcome>().Where(outcome => outcome != row.Outcome))
                changed.Add(Replace(valid, index, row with { Outcome = outcome }));
            changed.Add(Replace(valid, index, row with { OracleRows = row.OracleRows + 1 }));
            changed.Add(Replace(valid, index, row with { DisqualifiedRows = row.DisqualifiedRows + 1 }));
            changed.Add(Replace(valid, index, row with { ExecutedRows = row.ExecutedRows + 1 }));
            changed.Add(Replace(valid, index, row with { SiteReached = !row.SiteReached }));
            changed.Add(Replace(valid, index, row with { InDenominator = !row.InDenominator }));
            changed.Add(Replace(valid, index, row with { EquivalenceVerdict = "stale" }));
            changed.Add(Replace(valid, index, row with { EquivalenceCode = "stale" }));
            changed.Add(Replace(valid, index, row with { EquivalenceCause = "stale" }));
        }
        foreach (var ledger in changed)
        {
            var rejected = false;
            try { AssertLedger(ledger); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected)
                throw new InvalidOperationException("Native ledger validation accepted changed or missing assessment work.");
        }
    }

    private static NativeMutationLedger Replace(NativeMutationLedger ledger, int index, NativeVariantLedger replacement)
    {
        var variants = ledger.Variants.ToArray();
        variants[index] = replacement;
        return ledger with { Variants = variants };
    }
}
