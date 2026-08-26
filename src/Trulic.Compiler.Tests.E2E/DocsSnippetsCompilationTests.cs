using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The docs-snippets gate (ADR-0017): every fenced <c>```trulic</c> block in
/// <c>docs/**</c> and the top-level <c>README.md</c> must parse and pass
/// semantic analysis. This is the mechanical enforcement of "nothing is
/// documented as shipped unless it is implemented" — a documented construct that
/// does not exist fails to parse or fails to resolve, and this test goes red.
///
/// A block that is a deliberately-invalid example, an illustrative fragment, or
/// pseudo-code opts out with an <c>ignore</c> flag on its info string
/// (<c>```trulic ignore</c>).
/// <para>
/// A block that is a complete, copy-pasteable module opts IN to the stronger
/// contract with an <c>emit</c> flag: its emitted C# must also compile. Semantic
/// analysis cannot see a codegen defect, so a documented example can pass
/// <c>compile check</c> and still fail to build — which is how #586 shipped a
/// language-reference guard example whose generated pattern Roslyn rejected.
/// </para>
/// <para>
/// A block that SHOWS a refused program inverts the gate with a
/// <c>fails &lt;CODE&gt;</c> flag: it must raise that code, and a block that
/// analyses clean fails here. That is how a doc demonstrates a rule the build
/// enforces instead of asserting it in prose nothing re-reads (#859).
/// </para>
/// <para>
/// An <c>emit</c>-gated block's <c>verify</c> rows are also EXECUTED, and a row
/// that does not hold fails the gate (#866). Compilation cannot reach a row's
/// verdict — a row asserts a value — so without this the language's own
/// verification vocabulary sat in the reference manual unable to report a
/// failure. A block whose rows are not executed says so with a
/// <c>no-verify</c> flag.
/// </para>
/// </summary>
public class DocsSnippetsCompilationTests
{
    [Fact]
    public void EveryDocTrulicSnippet_PassesCompileCheck()
    {
        var root = GoldenFile.RepoRoot();
        var failures = new StringBuilder();
        var checkedCount = 0;
        var ignoredCount = 0;

        foreach (var file in DocMarkdownFiles(root))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var snippets = DocSnippetExtractor.Extract(relative, File.ReadAllText(file));

            foreach (var snippet in snippets)
            {
                if (snippet.IsIgnored)
                {
                    ignoredCount++;
                    continue;
                }

                checkedCount++;
                if (snippet.DemonstratedFailure is { } demonstrated)
                {
                    var raised = DocSnippetChecker.Diagnose(snippet.Code)
                        .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                        .ToList();
                    if (raised.Exists(d => d.Code == demonstrated))
                        continue;

                    failures.AppendLine(
                        $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine}) "
                        + $"claims to demonstrate {demonstrated} and does not raise it.");
                    foreach (var d in raised)
                        failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
                    if (raised.Count == 0)
                        failures.AppendLine("    (the snippet analyses clean)");
                    continue;
                }

                var fatal = DocSnippetChecker.Check(snippet.Code);
                if (fatal.Count == 0)
                    continue;

                failures.AppendLine(
                    $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})");
                foreach (var d in fatal)
                    failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
            }
        }

        Assert.True(
            failures.Length == 0,
            $"Documentation contains ```trulic blocks that do not compile " +
            $"(checked {checkedCount}, ignored {ignoredCount}). Fix the example, or mark " +
            $"an illustrative fragment with ```trulic ignore.\n\n{failures}");
    }

    /// <summary>
    /// The doc locations that carry the <c>emit</c> flag, pinned exactly. The
    /// gate is opt-in per block, so a flag lost to an edit would silently stop
    /// gating the very example it was added for (#586) — and a bare
    /// "at least one" assertion would not notice. Add a line here when a new
    /// block opts in.
    /// </summary>
    private static readonly string[] ExpectedEmitGatedBlocks =
    [
        "docs/design-philosophy.md#Billing.Refusal",
        "docs/getting-started.md#Commerce.Orders",
        "docs/language-reference.md#Billing.Anniversary",
        "docs/language-reference.md#Billing.Windows",
        "docs/language-reference.md#Docs.Booking",
        "docs/language-reference.md#Docs.BookingNow",
        "docs/language-reference.md#Docs.ContextualVerification",
    ];

    [Fact]
    public void EmitGatedBlocks_AreExactlyTheExpectedSet()
    {
        var actual = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.RequiresEmit)
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedEmitGatedBlocks.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    /// <summary>
    /// A flagged block's stable identity: its file plus the MODULE NAME it
    /// declares. Not the ordinal block index — inserting an unrelated fenced
    /// block earlier in the same file renumbers every later one and breaks the
    /// pin for no reason, which is exactly what happened when #588 added
    /// §3.14's examples ahead of §4.7.6. The module name survives both that and
    /// ordinary prose edits inside the block, and it tells a reader which
    /// example is meant.
    /// </summary>
    private static string Identity(DocSnippet snippet)
    {
        var (module, _) = TrulicParser.TryParse(DocSnippetChecker.Prepare(snippet.Code));
        return $"{snippet.RelativePath}#{module?.Name ?? "<unparseable>"}";
    }

    /// <summary>
    /// The doc locations that carry a <c>fails &lt;CODE&gt;</c> flag, pinned
    /// exactly, for the same reason as the emit-gated set: the gate is opt-in
    /// per block, so a flag lost to an edit turns a demonstration back into an
    /// unread assertion without failing anything.
    /// </summary>
    private static readonly string[] ExpectedFailureDemonstrations =
    [
        "docs/language-reference.md#Docs.UndemonstratedRefusal",
    ];

    [Fact]
    public void FailureDemonstratingBlocks_AreExactlyTheExpectedSet()
    {
        var actual = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.DemonstratedFailure is not null)
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedFailureDemonstrations.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void EveryDemonstratedFailure_NamesADeclaredDiagnosticCode()
    {
        // A misspelled code would never be raised, so the block's gate could
        // only ever fail — but a code the compiler has RETIRED reads the same
        // way, and the difference matters to whoever has to fix it. Naming it
        // here separates "the flag is wrong" from "the refusal stopped".
        var declared = typeof(DiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains(DiagnosticCodes.MissingRejectionVerification, declared);

        var unknown = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.DemonstratedFailure is not null && !declared.Contains(s.DemonstratedFailure))
            .Select(s => $"{s.RelativePath}#{s.BlockIndex}: {s.DemonstratedFailure}")
            .ToList();

        Assert.True(unknown.Count == 0,
            "Blocks naming a code no DiagnosticCodes field declares: " + string.Join(", ", unknown));
    }

    [Fact]
    public void NoBlock_IsBothIgnoredAndFailureDemonstrating()
    {
        // `ignore` says "nothing compiles this"; `fails` says "compile this and
        // insist it is refused". A block carrying both would resolve in favour
        // of `ignore` and demonstrate nothing — which is the exact shape the
        // `fails` flag exists to replace.
        var conflicting = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.IsIgnored && s.DemonstratedFailure is not null)
            .Select(s => $"{s.RelativePath}#{s.BlockIndex} (line {s.StartLine})")
            .ToList();

        Assert.True(conflicting.Count == 0,
            "Blocks marked both `ignore` and `fails`: " + string.Join(", ", conflicting));
    }

    [Fact]
    public void NoBlock_IsBothIgnoredAndEmitGated()
    {
        // The two flags contradict: `ignore` says "do not check this", `emit`
        // says "check it harder". A block carrying both is an authoring mistake
        // that would silently resolve in favour of `ignore`.
        var conflicting = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.IsIgnored && s.RequiresEmit)
            .Select(s => $"{s.RelativePath}#{s.BlockIndex} (line {s.StartLine})")
            .ToList();

        Assert.True(conflicting.Count == 0,
            "Blocks marked both `ignore` and `emit`: " + string.Join(", ", conflicting));
    }

    [Fact]
    public void EveryEmitGatedSnippet_EmitsCompilableCSharp()
    {
        // `compile check` proves the SOURCE is true; it says nothing about the
        // C# the compiler generates from it. #586 shipped a documented `match`
        // guard whose emitted pattern Roslyn rejected — analysis was clean, the
        // generated code was not. A block that claims to be a complete,
        // copy-pasteable module is held to the stronger contract.
        var root = GoldenFile.RepoRoot();
        var failures = new StringBuilder();

        foreach (var snippet in AllSnippets(root).Where(s => s.RequiresEmit))
        {
            var where = $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})";

            var fatal = DocSnippetChecker.Check(snippet.Code);
            if (fatal.Count > 0)
            {
                failures.AppendLine($"{where} — failed `compile check`:");
                foreach (var d in fatal)
                    failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
                continue;
            }

            // Parse the SAME source the checker just validated. Parsing
            // `snippet.Code` directly would skip the synthetic-header wrap and
            // throw an unhandled ParseException on a headerless flagged block,
            // replacing this method's actionable report with a stack trace.
            var (module, _) = TrulicParser.TryParse(DocSnippetChecker.Prepare(snippet.Code));
            if (module is null)
            {
                failures.AppendLine($"{where} — could not be parsed for emission.");
                continue;
            }
            // Host code and the verification manifest form one compilation: the
            // manifest's Run delegates reference the emitted functions and types.
            var emitted = CSharpEmitter.Emit(module)
                .Concat(ManifestEmitter.Emit(module))
                .ToList();
            var compilation = CSharpCompilation.Create(
                "DocsSnippetAssembly_" + Guid.NewGuid().ToString("N"),
                emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
                RoslynReferences.Shared,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var errors = compilation.GetDiagnostics()
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count == 0)
                continue;

            failures.AppendLine($"{where} — emitted C# does not compile:");
            foreach (var e in errors)
                failures.AppendLine($"    {e.Id}: {e.GetMessage()}");
        }

        Assert.True(failures.Length == 0,
            "Documentation blocks marked ```trulic emit must emit compilable C#. "
            + "Fix the example, or drop the `emit` flag if the block is an "
            + $"illustrative fragment rather than a complete module.\n\n{failures}");
    }

    /// <summary>
    /// The doc locations whose <c>verify</c> rows are EXECUTED, pinned exactly
    /// for the same reason as <see cref="ExpectedEmitGatedBlocks"/>: the
    /// population is derived from per-block flags, so a block leaving it — a
    /// dropped <c>emit</c>, a <c>no-verify</c> added, a <c>verify</c> block
    /// deleted — must fail here rather than quietly stop being checked.
    /// </summary>
    private static readonly string[] ExpectedVerifyExecutedBlocks =
    [
        "docs/design-philosophy.md#Billing.Refusal",
        "docs/getting-started.md#Commerce.Orders",
        "docs/language-reference.md#Billing.Anniversary",
        "docs/language-reference.md#Billing.Windows",
        "docs/language-reference.md#Docs.Booking",
        "docs/language-reference.md#Docs.ContextualVerification",
    ];

    /// <summary>
    /// The doc locations carrying <c>no-verify</c>. One today:
    /// <c>Docs.BookingNow</c> shows where a capability is bound so a guard can
    /// read it, and deliberately shows no verification, so it declares no rows
    /// to run — which the compiler reports as TRULIC3001, an error that aborts
    /// the verify pipeline before any row executes.
    /// </summary>
    private static readonly string[] ExpectedVerifyExecutionOptOuts =
    [
        "docs/language-reference.md#Docs.BookingNow",
    ];

    [Fact]
    public void VerifyExecutedBlocks_AreExactlyTheExpectedSet()
    {
        var actual = ExecutedSnippets(GoldenFile.RepoRoot())
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedVerifyExecutedBlocks.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void VerifyExecutionOptOuts_AreExactlyTheExpectedSet()
    {
        var actual = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.SkipsVerifyExecution)
            .Select(Identity)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedVerifyExecutionOptOuts.OrderBy(s => s, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void EveryVerifyExecutionOptOut_IsEmitGated()
    {
        // `no-verify` subtracts from the executed set, and only `emit` blocks
        // are in it. On any other block the flag subtracts nothing while
        // reading like a granted exemption — an opt-out that opts out of
        // nothing is the silent skip wearing the explicit flag's clothes. This
        // also refuses `ignore` + `no-verify`, since NoBlock_IsBothIgnoredAndEmitGated
        // already refuses the `ignore` + `emit` half.
        var misplaced = AllSnippets(GoldenFile.RepoRoot())
            .Where(s => s.SkipsVerifyExecution && !s.RequiresEmit)
            .Select(s => $"{s.RelativePath}#{s.BlockIndex} (line {s.StartLine})")
            .ToList();

        Assert.True(misplaced.Count == 0,
            "Blocks marked `no-verify` without `emit`: " + string.Join(", ", misplaced));
    }

    [Fact]
    public void EveryExecutedSnippet_VerifyRowsHold()
    {
        // `compile check` proves the source is well-formed and the emit gate
        // proves the generated C# builds. Neither reaches a `verify` row's
        // VERDICT, because a row asserts a value. So a documented rule could
        // carry rows stating its behaviour, have them compile, and never have
        // them evaluated — the rows were decorative (#866). Running them is
        // what makes the reference manual's own verification vocabulary able to
        // report a failure.
        var root = GoldenFile.RepoRoot();
        var failures = new StringBuilder();
        var executedRows = 0;

        foreach (var snippet in ExecutedSnippets(root))
        {
            var where = $"{snippet.RelativePath}: block #{snippet.BlockIndex} (opens at line {snippet.StartLine})";
            var prepared = DocSnippetChecker.Prepare(snippet.Code);
            var (module, _) = TrulicParser.TryParse(prepared);
            if (module is null)
            {
                failures.AppendLine($"{where} — could not be parsed for verification.");
                continue;
            }

            var run = RunSnippet(module.Name, prepared);

            // Any error diagnostic aborts VerifyRunner before a single row
            // executes, and an aborted run yields zero results — which reads
            // exactly like a snippet with nothing to check. The codes
            // DocSnippetChecker forgives a fragment (TRULIC3001, TRULIC3005, …)
            // are errors too, so they abort as well: an executed block cannot
            // be a fragment.
            var errors = run.Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count > 0)
            {
                failures.AppendLine($"{where} — `compile verify` reported errors, so no row ran:");
                foreach (var d in errors)
                    failures.AppendLine($"    {d.Code} @ {d.Location.Line}:{d.Location.Column}: {d.Message}");
                continue;
            }

            var rows = VerifyRows(run).ToList();
            if (rows.Count == 0)
            {
                failures.AppendLine(
                    $"{where} — is in the executed set and produced no `verify` row. "
                    + "Add rows, or mark the block `no-verify` and enumerate it.");
                continue;
            }

            executedRows += rows.Count;
            foreach (var row in rows.Where(r => r.State != VerificationState.Verified))
            {
                failures.AppendLine(
                    $"{where} — row {row.EntryName} is {row.State}"
                    + (row.Reason is { } reason ? $" ({reason})" : string.Empty) + ".");
                if (row.Expected is not null || row.Actual is not null)
                    failures.AppendLine($"    expected {row.Expected}, actual {row.Actual}");
                if (!string.IsNullOrEmpty(row.Message))
                    failures.AppendLine($"    {row.Message}");
            }
        }

        Assert.True(failures.Length == 0,
            "Documentation blocks marked ```trulic emit must have their `verify` rows hold. "
            + "The prose beside a failing row is describing behaviour the toolchain no longer "
            + $"has.\n\n{failures}");

        // The loop above passes vacuously on an empty executed set, and the set
        // pin counts BLOCKS. A row deleted from a block that still has others
        // is invisible to both. This is the row-level count.
        Assert.True(executedRows == 18,
            $"{executedRows} verify rows executed, expected 18. A documented example "
            + "gained or lost rows: update the number, and check the block still "
            + "demonstrates what the prose beside it claims.");
    }

    [Fact]
    public void VerifyRowsOutsideTheExecutedSet_AreCountedNotHidden()
    {
        // The executed set is the `emit`-gated blocks, and most documented
        // `verify` blocks are not in it: they sit in `ignore`d fragments and in
        // checked-but-not-emit-gated blocks, where nothing evaluates them. That
        // is this issue's own defect, and shipping it unmeasured inside its fix
        // is how it would be rediscovered a sixth time (#864). The number is
        // the record. Precedent: CitationIntegrityTests.Citation_LimitIsRecordedNotHidden.
        var all = AllSnippets(GoldenFile.RepoRoot()).ToList();
        var executed = ExecutedSnippets(all).ToHashSet();
        var unexecuted = all.Where(s => s.DeclaresVerifyRows && !executed.Contains(s)).ToList();

        var ignored = unexecuted.Count(s => s.IsIgnored);
        var demonstratesFailure = unexecuted.Count(s => !s.IsIgnored && s.DemonstratedFailure is not null);
        var checkedOnly = unexecuted.Count - ignored - demonstratesFailure;

        Assert.Equal(26, ignored);
        Assert.Equal(1, demonstratesFailure);
        Assert.Equal(9, checkedOnly);
        Assert.Equal(36, unexecuted.Count);
    }

    /// <summary>
    /// One snippet through the shipped <c>compile verify</c> pipeline. The
    /// runner is path-based, so the snippet is written to a temp file — the
    /// same shape <c>PatternTemplatesTests</c> and <c>ExamplesCorpusTests</c>
    /// use. <c>cacheRoot</c> stays null so nothing is read from or written to a
    /// proof cache and each run discharges from scratch.
    /// </summary>
    private static VerifyRun RunSnippet(string moduleName, string prepared)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-doc-snippet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, moduleName + ".trulic");
            File.WriteAllText(path, prepared);
            return VerifyRunner.RunFiles([path], cacheRoot: null);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The <c>verify</c> rows of a run. A module VC carries a
    /// <see cref="ModuleVcClaim"/>; a proof or conjecture row carries none but
    /// is named by its prefix. What is left is what the doc author wrote.
    /// </summary>
    private static IEnumerable<VerificationResult> VerifyRows(VerifyRun run) =>
        run.Results.Where(r =>
            r.Claim == ModuleVcClaim.None
            && !r.EntryName.StartsWith("proof_", StringComparison.Ordinal)
            && !r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal));

    private static IEnumerable<DocSnippet> ExecutedSnippets(string root) =>
        ExecutedSnippets(AllSnippets(root));

    private static IEnumerable<DocSnippet> ExecutedSnippets(IEnumerable<DocSnippet> snippets) =>
        snippets.Where(s => s.RequiresEmit && !s.SkipsVerifyExecution);

    private static IEnumerable<DocSnippet> AllSnippets(string root) =>
        DocMarkdownFiles(root).SelectMany(file =>
            DocSnippetExtractor.Extract(
                Path.GetRelativePath(root, file).Replace('\\', '/'),
                File.ReadAllText(file)));

    // Filesystem path case behavior: Linux paths are case-sensitive, Windows and
    // macOS are case-insensitive. Match the host so the docs/generated exclusion
    // holds regardless of how the enumerated path's case happens to be reported.
    private static readonly StringComparison PathPrefixComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static IEnumerable<string> DocMarkdownFiles(string root)
    {
        // docs/generated/** is machine-emitted from real .trulic sources that
        // already pass the compiler, and is separately pinned by the docs-drift
        // gate. Its per-declaration pages are fragments by construction (a shape
        // without its dependencies), so exclude it — this gate is for the
        // hand-authored reference and guides.
        var generated = Path.Combine(root, "docs", "generated") + Path.DirectorySeparatorChar;
        var docs = Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(generated, PathPrefixComparison));
        var readme = Path.Combine(root, "README.md");
        return File.Exists(readme) ? docs.Append(readme) : docs;
    }
}
