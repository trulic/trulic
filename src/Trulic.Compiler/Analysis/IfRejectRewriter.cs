using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Applies the auto-applicable <c>if</c>-reject → <c>check</c> rewrites found by
/// <see cref="IfRejectPreconditionAnalyzer"/> (#209). Each rewrite removes the
/// guard (and any leading <c>let</c>s it consumed) from the function body and
/// adds the synthesized <c>check</c> to the function header; the whole file is
/// then reprinted through the canonical <see cref="Formatter"/>, so the output
/// is always canonically formatted (the same contract <c>compile format</c>
/// enforces).
///
/// <para>
/// Advisory-only findings (conjunctions, chains) carry no rewrite and are left
/// untouched. If reprinting would drop a comment the formatter refuses
/// (TRULIC9002) and this returns that diagnostic with a null output rather than
/// shipping lossy source — the caller leaves the file unchanged.
/// </para>
/// </summary>
public static class IfRejectRewriter
{
    /// <summary>
    /// The outcome of rewriting one source file. <see cref="Output"/> is the
    /// rewritten (and reformatted) text, or the unchanged input when nothing
    /// matched; it is null only when a lex/parse failure or the formatter's
    /// comment-drop guard prevented a safe rewrite.
    /// </summary>
    public sealed record RewriteResult(string? Output, int Applied, IReadOnlyList<Diagnostic> Diagnostics)
    {
        public bool Changed => Output is not null && Applied > 0;
    }

    /// <summary>
    /// Rewrites <paramref name="source"/>. When <paramref name="onlyGuardLine"/>
    /// is set, only the guard whose <c>if</c> starts on that 1-based line is
    /// rewritten — the entry point the LSP "Convert to precondition check" code
    /// action uses to scope a single-guard fix. When null, every auto-applicable
    /// guard in the file is rewritten (the <c>compile fix</c> path).
    /// </summary>
    public static RewriteResult Rewrite(string source, FormattingOptions? options = null, int? onlyGuardLine = null)
    {
        if (source == null) throw new System.ArgumentNullException(nameof(source));
        options ??= FormattingOptions.Default;

        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new RewriteResult(null, 0, lex.Diagnostics);

        var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new RewriteResult(null, 0, parseDiagnostics);

        var rewrites = IfRejectPreconditionAnalyzer.Collect(module)
            .Where(f => f.Rewrite is not null)
            .Select(f => f.Rewrite!)
            .Where(r => onlyGuardLine is null || r.Guard.Location.Line == onlyGuardLine)
            .ToList();

        if (rewrites.Count == 0)
            return new RewriteResult(source, 0, System.Array.Empty<Diagnostic>());

        var rewritten = ApplyAll(module, rewrites);
        var formatted = Formatter.FormatParsed(source, lex, rewritten, options);
        if (formatted.Output is null)
            return new RewriteResult(null, 0, formatted.Diagnostics); // comment-drop guard: leave untouched.

        return new RewriteResult(formatted.Output, rewrites.Count, formatted.Diagnostics);
    }

    private static ModuleDecl ApplyAll(ModuleDecl module, IReadOnlyList<PreconditionRewrite> rewrites)
    {
        // Group rewrites by the function they target (reference identity — the
        // analyzer hands back the same FunctionDecl instances this module holds).
        var byFunction = new List<(FunctionDecl Function, List<PreconditionRewrite> Rewrites)>();
        foreach (var rw in rewrites)
        {
            var bucket = byFunction.FirstOrDefault(b => ReferenceEquals(b.Function, rw.Function));
            if (bucket.Function is null)
            {
                bucket = (rw.Function, new List<PreconditionRewrite>());
                byFunction.Add(bucket);
            }
            bucket.Rewrites.Add(rw);
        }

        var newDeclarations = module.Declarations
            .Select(d =>
            {
                if (d is FunctionDecl f)
                {
                    var bucket = byFunction.FirstOrDefault(b => ReferenceEquals(b.Function, f));
                    if (bucket.Function is not null)
                        return ApplyToFunction(f, bucket.Rewrites);
                }
                return d;
            })
            .ToList();

        return module with { Declarations = newDeclarations };
    }

    private static FunctionDecl ApplyToFunction(FunctionDecl func, IReadOnlyList<PreconditionRewrite> rewrites)
    {
        var removed = rewrites.SelectMany(r => r.StatementsToRemove).ToList();

        var newStatements = func.Body!.Statements
            .Where(s => !removed.Any(r => ReferenceEquals(r, s)))
            .ToList();

        // Source order is preserved: the analyzer reports guards top-down, and
        // the new checks land after any existing ones, before the verify block.
        var newChecks = func.Checks.Concat(rewrites.Select(r => r.NewCheck)).ToList();

        return func with
        {
            Checks = newChecks,
            Body = func.Body with { Statements = newStatements },
        };
    }
}
