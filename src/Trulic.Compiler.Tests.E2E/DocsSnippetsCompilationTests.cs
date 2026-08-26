using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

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
