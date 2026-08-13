using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip for ADR-0021: the manifest's <c>ClaimDescriptors</c> field must
/// not merely be emitted as text — it must compile, load, and hand a consumer
/// real <see cref="ClaimDescriptor"/> records. The unit-level pins in
/// <c>ManifestClaimDescriptorTests</c> compare emitted source; this compares
/// the values a consumer actually reads back through reflection, which is the
/// only tier that can catch an emitted literal that parses but binds to the
/// wrong member (a swapped <c>Line</c>/<c>Column</c>, an unresolvable
/// <c>ClaimKind</c>).
/// </summary>
public class ManifestClaimDescriptorE2ETests
{
    [Fact]
    public void ProofAndConjectureClaims_RoundTripAsDescriptorRecords()
    {
        var (entries, descriptors) = CompileManifest("""
            module Probe.Claims

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
              proof "doubling equals self addition" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
              conjecture "grows on positives" forall (n) where n > 0 {
                (n) > n
              }
            {
              return n * 2;
            }
            """);

        // Record value equality compares every component at once, so an
        // emitted field that drifted in any position fails here.
        Assert.Equal(
            [
                new ClaimDescriptor(
                    Name: "proof_Double_doubling_equals_self_addition",
                    SourceFile: "Claims.trulic",
                    Line: 7,
                    Column: 3,
                    Block: "doubling equals self addition",
                    Kind: ClaimKind.Proof,
                    TargetFunction: "Probe.Claims.Double"),
                new ClaimDescriptor(
                    Name: "conjecture_Double_grows_on_positives",
                    SourceFile: "Claims.trulic",
                    Line: 10,
                    Column: 3,
                    Block: "grows on positives",
                    Kind: ClaimKind.Conjecture,
                    TargetFunction: "Probe.Claims.Double"),
            ],
            descriptors);

        // The verify tier is untouched: one row, still runnable.
        Assert.Single(entries);
        Assert.Equal("Double_doubles", entries[0].Name);
        Assert.NotNull(entries[0].Run);
    }

    /// <summary>
    /// The additive-ABI guarantee (ADR-0021, P3). <see cref="ManifestLoader"/>
    /// is written against the old manifest shape — it reads
    /// <c>VerifyEntries</c> by name and knows nothing about descriptors — and
    /// must keep discovering exactly the same rows from a manifest that now
    /// carries a second field.
    /// </summary>
    [Fact]
    public void ManifestLoader_WrittenAgainstTheOldShape_StillDiscoversEveryVerifyRow()
    {
        var assembly = CompileToAssembly("""
            module Probe.AbiCompat

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
                (3) == 6
              }
              proof "doubles universally" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var discovered = ManifestLoader.DiscoverEntries(assembly);

        Assert.Equal(
            ["Double_doubles_Case1", "Double_doubles_Case2"],
            discovered.Select(e => e.Name).ToArray());
    }

    /// <summary>
    /// A module whose only obligations are claims emits a manifest whose
    /// <c>VerifyEntries</c> is empty and whose descriptors are not — the shape
    /// that must compile and load, since before ADR-0021 no manifest was
    /// emitted for such a module at all.
    /// <para>
    /// A claim-only function trips TRULIC3001 (missing happy-path
    /// verification) by default, so this shape reaches emission only in a
    /// project that downgrades it. TRULIC3001 sits in the overridable band 3
    /// (<c>ConfigSeverityPolicy.IsOverridable</c>), so that project is legal
    /// and supported — and it is exactly the project whose proof tier a
    /// manifest consumer would otherwise never learn about. The override is
    /// applied here rather than asserted away, so the fixture stays a program
    /// the pipeline would really verify.
    /// </para>
    /// </summary>
    [Fact]
    public void ClaimOnlyModule_CompilesToAManifestWithNoRowsAndItsClaims()
    {
        var (entries, descriptors) = CompileManifest("""
            module Probe.ClaimsOnly

            pure Double(n: Integer): Integer
              proof "doubles" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """,
            DowngradeMissingHappyPath);

        Assert.Empty(entries);
        Assert.Equal(
            new ClaimDescriptor(
                Name: "proof_Double_doubles",
                SourceFile: "Claims.trulic",
                Line: 4,
                Column: 3,
                Block: "doubles",
                Kind: ClaimKind.Proof,
                TargetFunction: "Probe.ClaimsOnly.Double"),
            Assert.Single(descriptors));
    }

    /// <summary>
    /// The descriptor's <c>Name</c> must equal the entry name the verifier
    /// reports the same claim under, or a consumer cannot tell that the row it
    /// listed as skipped is the row a later <c>trulic compile verify</c>
    /// discharged. One side comes from the emitted manifest, the other from
    /// running the real verification pipeline over the same file.
    /// </summary>
    [Fact]
    public void DescriptorNames_MatchTheEntryNamesTheVerifierReports()
    {
        const string Source = """
            module Probe.NameAgreement

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
              proof "doubling equals self addition" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
              conjecture "grows on positives" forall (n) where n > 0 {
                (n) > n
              }
            {
              return n * 2;
            }
            """;

        var dir = Path.Combine(Path.GetTempPath(), "trulic-claims-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "NameAgreement.trulic");
            File.WriteAllText(path, Source);

            var run = VerifyRunner.RunFiles([path], cacheRoot: null);
            var claimResults = run.Results
                .Where(r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal)
                         || r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal))
                .Select(r => r.EntryName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            var (_, descriptors) = CompileManifest(Source);
            var descriptorNames = descriptors
                .Select(d => d.Name)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(
                ["conjecture_Double_grows_on_positives", "proof_Double_doubling_equals_self_addition"],
                claimResults);
            Assert.Equal(claimResults, descriptorNames);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// A <c>trulic.json</c> that downgrades TRULIC3001 to a warning — the
    /// supported configuration under which a function may carry claims and no
    /// <c>verify</c> row. Pinned as a config object rather than a filtered
    /// assertion so the "fixture is analysis-clean" gate stays real.
    /// </summary>
    private static readonly TrulicProjectConfig DowngradeMissingHappyPath =
        TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, ConfigSeverityOverride>(StringComparer.Ordinal)
            {
                [DiagnosticCodes.MissingHappyPathVerification] = ConfigSeverityOverride.Warning,
            },
        };

    private static (IReadOnlyList<VerifyEntry> Entries, IReadOnlyList<ClaimDescriptor> Descriptors)
        CompileManifest(string source, TrulicProjectConfig? config = null)
    {
        var assembly = CompileToAssembly(source, config);
        var manifestType = assembly.GetTypes()
            .Single(t => t.Name == "__TrulicVerificationManifest");

        var entriesField = manifestType.GetField(
            "VerifyEntries", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(entriesField);
        var descriptorsField = manifestType.GetField(
            "ClaimDescriptors", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(descriptorsField);

        return (
            (IReadOnlyList<VerifyEntry>)entriesField!.GetValue(null)!,
            (IReadOnlyList<ClaimDescriptor>)descriptorsField!.GetValue(null)!);
    }

    private static Assembly CompileToAssembly(string source, TrulicProjectConfig? config = null)
    {
        var module = TrulicParser.Parse(source);

        // Severity overrides are applied exactly as the CLI applies them, so a
        // downgraded code is genuinely not an error here rather than filtered
        // out of the gate.
        var diagnostics = SemanticAnalyzer.Analyze([module], config).Diagnostics;
        if (config is not null)
            diagnostics = TrulicProjectConfigLoader.ApplyOverrides(diagnostics, config);

        var analysisErrors = diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module, [], sourceFile: "Claims.trulic"))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "ClaimDescriptors_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "Manifest carrying ClaimDescriptors emitted C# that does not compile");
        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }
}
