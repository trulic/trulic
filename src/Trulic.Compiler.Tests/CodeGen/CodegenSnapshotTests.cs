using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Golden-file snapshot tests that pin the host-facing C# ABI emitted for
/// every code-generated Trulic form. Each <c>Snapshots/&lt;form&gt;.trulic</c>
/// fixture is run through the emission pipeline and its full output compared
/// byte-for-byte against the committed <c>Snapshots/&lt;form&gt;.cs</c> golden.
/// <para>
/// A diff in any field name, property order, marker interface, nullability
/// annotation, or attribute is a host-ABI change: every consumer's C# code,
/// persisted events, and pattern matches depend on it. Such a change must be
/// an explicit, reviewed golden update — never a silent regression.
/// </para>
/// <para>
/// To refresh the goldens after an intentional output change, set the
/// <c>UPDATE_GOLDENS</c> environment variable to a truthy value and run the
/// tests once. The test overwrites the committed files in place; they live
/// under <c>CopyToOutputDirectory="PreserveNewest"</c> in the test project,
/// which copies the refreshed files back on the next build.
/// </para>
/// </summary>
public class CodegenSnapshotTests
{
    // Project-relative path from the repo root to the checked-in snapshots.
    // Hoisted to a constant so a future rename surfaces as a single-line diff.
    private const string ProjectRelativeSnapshotsPath =
        "src/Trulic.Compiler.Tests/CodeGen/Snapshots";

    // Fixtures and goldens are copied as Content preserving their relative
    // path under the project — read from that location under the test bin.
    private static readonly string SnapshotsDir =
        Path.Combine(AppContext.BaseDirectory, "CodeGen", "Snapshots");

    // UPDATE_GOLDENS writes back to the source-controlled directory so the
    // developer sees the diff; AppContext.BaseDirectory only receives copies.
    private static readonly string SourceSnapshotsDir = LocateSourceSnapshotsDir();

    private static string LocateSourceSnapshotsDir()
    {
        // Walk up to the repo root, identified by a `src` directory next to a
        // `docs` directory, so the search is not coupled to any one checkout.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "docs")))
            {
                return Path.Combine(
                    dir.FullName,
                    ProjectRelativeSnapshotsPath.Replace('/', Path.DirectorySeparatorChar));
            }
            dir = dir.Parent;
        }
        // Fall back to the bin copy; regen mode writes there for manual copy.
        return SnapshotsDir;
    }

    private static bool UpdateGoldens =>
        Environment.GetEnvironmentVariable("UPDATE_GOLDENS") is { } v
        && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Every emitted C# code-gen form. One fixture per form; the golden pins
    /// the concatenated output of all files <see cref="CSharpEmitter"/> emits.
    /// </summary>
    [Theory]
    [InlineData("shape")]
    [InlineData("union")]
    [InlineData("enum")]
    [InlineData("type")]
    [InlineData("function-plain")]
    [InlineData("function-rejects")]
    [InlineData("function-emits")]
    [InlineData("function-rejects-emits")]
    [InlineData("emits-outcomes")]
    [InlineData("capabilities")]
    [InlineData("example")]
    [InlineData("tag")]
    [InlineData("parser")]
    [InlineData("entity")]
    [InlineData("expressions")]
    [InlineData("table-union")]
    [InlineData("branch-instrumentation")]
    [InlineData("match-guard")]
    [InlineData("readmodel-total")]
    [InlineData("readmodel-rejects")]
    [InlineData("readmodel-match")]
    [InlineData("alias-union-check")]
    [InlineData("alias-chain-local")]
    [InlineData("transition-pattern-shadow")]
    [InlineData("transition-nested-pattern-shadow")]
    [InlineData("ufcs-emit-target")]
    [InlineData("match-destructure")]
    [InlineData("match-arm-shadow")]
    [InlineData("match-boolean-exhaustive")]
    [InlineData("match-ufcs-subject")]
    [InlineData("record-entry-check")]
    public void CodegenForm_MatchesGolden(string form)
    {
        var module = ParseAndAnalyze(ReadFixture(form));
        var emitted = Format(CSharpEmitter.Emit(module));
        CompareOrUpdate(emitted, form + ".cs");
    }

    // VerifyBlock_TestClass_MatchesGolden snapshot was tied to the
    // removed XUnitTestEmitter (ADR-0002 amendment). The ManifestEmitter
    // golden is exercised by Trulic.Compiler.Tests.CodeGen.ManifestEmitterTests
    // and by the end-to-end VerifyRunnerTests; no separate snapshot
    // pin is needed here.

    /// <summary>
    /// <c>module X.Y</c> → C# namespace is a structural mapping rule rather
    /// than an emitted "form" — a parameterised assertion is the right
    /// granularity, not a <c>.cs</c> golden.
    /// </summary>
    [Theory]
    [InlineData("Commerce")]
    [InlineData("Commerce.Orders")]
    [InlineData("Acme.Billing.Invoicing")]
    public void ModuleName_MapsToNamespace(string moduleName)
    {
        var module = ParseAndAnalyze($"module {moduleName}\ntype Marker: String\n");
        // A type alias now also emits its parser and the per-module parse-support
        // file; every emitted file lands in the module's namespace.
        var emitted = string.Concat(CSharpEmitter.Emit(module).Select(e => e.SourceText));
        Assert.Contains($"namespace {moduleName};", emitted, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------

    private static string ReadFixture(string form)
    {
        var path = Path.Combine(SnapshotsDir, form + ".trulic");
        Assert.True(File.Exists(path), $"Snapshot fixture missing: {path}");
        return File.ReadAllText(path);
    }

    /// <summary>
    /// Parse and run semantic analysis — the snapshot pipeline never bypasses
    /// the analyzer, so a fixture that is not valid Trulic fails loudly here
    /// rather than silently pinning the codegen of an invalid module.
    /// </summary>
    private static ModuleDecl ParseAndAnalyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Snapshot fixture failed semantic analysis:\n" +
            string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));
        return module;
    }

    /// <summary>
    /// Concatenate every emitted (HintName, SourceText) pair into one golden,
    /// each file prefixed with its hint name so file boundaries — and any
    /// change to which files are emitted — show up in the diff.
    /// </summary>
    private static string Format(IEnumerable<(string HintName, string SourceText)> outputs)
    {
        var rule = "// " + new string('=', 74);
        var sb = new StringBuilder();
        foreach (var (hintName, sourceText) in outputs)
        {
            if (sb.Length > 0)
                sb.Append('\n');
            sb.Append(rule).Append('\n');
            sb.Append("// ").Append(hintName).Append('\n');
            sb.Append(rule).Append('\n');
            sb.Append(sourceText.ReplaceLineEndings("\n"));
            if (!sourceText.EndsWith('\n'))
                sb.Append('\n');
        }
        return sb.ToString();
    }

    private static void CompareOrUpdate(string actual, string goldenFileName)
    {
        var binGolden = Path.Combine(SnapshotsDir, goldenFileName);
        var sourceGolden = Path.Combine(SourceSnapshotsDir, goldenFileName);

        if (UpdateGoldens)
        {
            // Write to the source-controlled location (visible diff) and the
            // bin copy (so a later test in this run sees the new value).
            Directory.CreateDirectory(Path.GetDirectoryName(sourceGolden)!);
            File.WriteAllText(sourceGolden, actual);
            if (!string.Equals(Path.GetFullPath(sourceGolden),
                               Path.GetFullPath(binGolden),
                               StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(binGolden)!);
                File.WriteAllText(binGolden, actual);
            }
            return;
        }

        Assert.True(File.Exists(binGolden),
            $"Golden file missing: {binGolden}. " +
            "Run the tests with UPDATE_GOLDENS=1 to create it.");

        // Normalize CRLF → LF on read: a Windows checkout with
        // core.autocrlf=true expands committed LF to CRLF, but the emitters
        // always produce LF. Normalize so the assertion is platform-agnostic.
        var expected = File.ReadAllText(binGolden).ReplaceLineEndings("\n");
        if (expected != actual)
        {
            Assert.Fail(
                $"Codegen ABI drift in {goldenFileName}. The emitted C# no longer " +
                "matches the committed golden — this is a host-facing ABI change. " +
                "Fix the regression, or, if the change is intentional, re-run with " +
                "UPDATE_GOLDENS=1 and review the diff in the committed golden. " +
                $"Expected length: {expected.Length}, actual length: {actual.Length}.");
        }
    }
}
