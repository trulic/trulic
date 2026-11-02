using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> for the retired <c>projection</c> (#744, D4 A): a
/// projection merges into the shape of its name in the same module, as that
/// shape's whole-record <c>transitions</c> block. Its <c>init</c> becomes the
/// block's record seed, each handler a fact of the group <c>E { … }</c>, and its
/// verify blocks move with it. A handler becomes an arrow only when its
/// body is <c>return state;</c> (<c>_ =&gt; unchanged</c>) or
/// <c>return state with { … };</c> (<c>_ =&gt; with { … }</c>, each
/// <c>state.Field</c> read as <c>Field</c>). Only a read of the accumulator
/// is rewritten: the shared binder tells it from a lambda parameter or a
/// match binding named <c>state</c>, whose reads stay as written.
/// <para>
/// A fact group names a union itself (an alias is
/// <c>TRULIC2004</c>), so a projection over an alias of a union is merged
/// as a group of the union the alias renames, found through
/// <see cref="TransitionAnalyzer.ResolveThroughAliases"/> over every
/// module's table. A type reference takes no module qualifier, so when the
/// union lives in another module and its name is not in scope here, the
/// merge lists it in this module's import of that module, or adds
/// <c>import M { Union }</c> when there is none. The fix never writes a
/// group the next compile refuses.
/// </para>
/// <para>
/// A projection is left as written, and named in
/// <see cref="RewriteResult.Refused"/>, when the module declares no shape of
/// its name, when that shape already has a <c>transitions</c> block, when a
/// handler's body is anything else, when a comment outside its verify
/// blocks would be lost, when its events are not a union or an alias of
/// one, when the union's name means something else in this module, or when
/// the merged module adds an error to the system's analysis, which is the
/// reason given: a fact is not a handler, so a rejecting call in a
/// <c>with</c> (TRULIC2141) or a moving fact no row takes (TRULIC3001) is
/// refused after the merge though the projection was accepted. The analysis
/// error on <c>projection</c> stays on it.
/// </para>
/// <para>
/// A surgical text edit, like <see cref="VerifyGrammarRewriter"/>: the
/// projection's text is removed and the block is written before the shape's
/// closing brace; the formatter that runs after it prints the result.
/// </para>
/// </summary>
public static class ProjectionMergeRewriter
{
    /// <summary>The outcome of one file: <see cref="Output"/> is null only on
    /// a lex or parse failure; <see cref="Refused"/> names each projection
    /// left as written, with the reason.</summary>
    public sealed record RewriteResult(
        string? Output, int Applied, IReadOnlyList<string> Refused, IReadOnlyList<Diagnostic> Diagnostics);

    private readonly record struct Edit(int Start, int End, string NewText);

    /// <summary>The merge over a system of one module.</summary>
    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    /// <summary>
    /// The merge over a whole system, one result per source in order. The
    /// other sources are read only to resolve an alias a projection handles
    /// (<paramref name="config"/>, <paramref name="paths"/> and
    /// <paramref name="configDirectory"/> give module identity in folder
    /// mode, as a system build passes them).
    /// </summary>
    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null) =>
        Rewrite(sources, config, paths, configDirectory, analysed: null);

    /// <summary>The merge, telling <paramref name="analysed"/> each system
    /// it analyses to decide a merge (the tests read what each check
    /// saw).</summary>
    internal static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory,
        Action<IReadOnlyList<ModuleDecl>>? analysed)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var results = new RewriteResult?[sources.Count];
        var parsed = new List<(int Index, ModuleDecl Module)>();
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i] ?? throw new ArgumentNullException(nameof(sources));
            var lex = Lexer.Tokenize(source);
            if (lex.Diagnostics.Count > 0)
            {
                results[i] = new RewriteResult(null, 0, [], lex.Diagnostics);
                continue;
            }
            var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
            if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                results[i] = new RewriteResult(null, 0, [], parseDiagnostics);
                continue;
            }
            parsed.Add((i, module));
        }

        // Module identity, then each module's table with its imports, as
        // SemanticAnalyzer builds them: the alias walk answers each hop in
        // the scope of the module that wrote it.
        var parsedPaths = paths is not null && paths.Count == sources.Count
            ? parsed.Select(p => paths[p.Index]).ToList()
            : [];
        var (modules, _) = ModuleIdentityResolver.Resolve(
            parsed.Select(p => p.Module).ToList(), parsedPaths, config, configDirectory);
        var tables = new Dictionary<string, SymbolTable>(StringComparer.Ordinal);
        var injectedErrors = ExternContracts.InjectedErrors(modules);
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.ShareInjectedErrors(injectedErrors);
            table.Register(module);
            tables[module.Name] = table;
        }
        foreach (var module in modules)
            foreach (var import in module.Imports)
                if (!string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    && tables.TryGetValue(import.ModulePath, out var imported))
                    tables[module.Name].ImportFrom(imported, import);

        // The merge is accepted only when the merged module adds no error to
        // the system's analysis: a fact is not a handler, and what a handler
        // could do a fact may not (a rejecting call in a `with` is TRULIC2141,
        // a moving fact owes a row TRULIC3001). The errors are compared as a
        // multiset of code and message, so the projection's own TRULIC2160,
        // which the merge removes, is never new. Each check reads the system
        // with every merge accepted so far written in, in this module and in
        // the modules before it, so it is the next compile's analysis by
        // construction; an accepted merge's errors become the baseline.
        Dictionary<(string Code, string Message), int>? baseline = null;
        var current = parsed.Select(p => p.Module).ToList();
        string? Refusal(int k, string merged)
        {
            var (candidate, parseDiagnostics) = TrulicParser.TryParse(merged);
            if (candidate is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return "merged, it would not parse; write the `transitions` block by hand";
            if (baseline is null)
            {
                analysed?.Invoke(current);
                baseline = Errors(SemanticAnalyzer.Analyze(current, config, parsedPaths, configDirectory));
            }
            var system = current.ToList();
            system[k] = candidate;
            analysed?.Invoke(system);
            var after = SemanticAnalyzer.Analyze(system, config, parsedPaths, configDirectory);
            var left = baseline.ToDictionary(entry => entry.Key, entry => entry.Value);
            foreach (var error in after.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                var key = (error.Code, error.Message);
                if (left.TryGetValue(key, out var count) && count > 0)
                {
                    left[key] = count - 1;
                    continue;
                }
                return $"merged, the next compile would refuse it: {error.Code} {error.Message}; "
                    + "change the projection so its merge compiles, then run `compile fix` again, or write the `transitions` block by hand";
            }
            current = system;
            baseline = Errors(after);
            return null;
        }

        for (var k = 0; k < parsed.Count; k++)
        {
            var module = modules[k];
            var at = k;
            var analysis = new Lazy<ModuleAnalysis>(() => ModuleAnalysis.BuildWithoutCallReturnTypes(module, modules));
            results[parsed[k].Index] = RewriteModule(
                sources[parsed[k].Index], module, tables.TryGetValue(module.Name, out var own) ? own : null, tables,
                analysis, merged => Refusal(at, merged));
        }
        return results!;
    }

    private static Dictionary<(string Code, string Message), int> Errors(AnalysisResult analysis) =>
        analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .GroupBy(d => (d.Code, d.Message))
            .ToDictionary(group => group.Key, group => group.Count());

    private static RewriteResult RewriteModule(
        string source, ModuleDecl module, SymbolTable? table, IReadOnlyDictionary<string, SymbolTable> tables,
        Lazy<ModuleAnalysis> analysis, Func<string, string?> refusal)
    {
        var lineStarts = LineStartOffsets(source);
        var edits = new List<Edit>();
        var refused = new List<string>();
        var merged = 0;
        var imported = new HashSet<string>(StringComparer.Ordinal);
        var shapes = module.Declarations.OfType<ShapeDecl>()
            .GroupBy(shape => shape.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var projection in module.Declarations.OfType<ProjectionDecl>())
        {
            if (!shapes.TryGetValue(projection.Name, out var shape))
            {
                refused.Add($"projection '{projection.Name}': this module declares no `shape {projection.Name}` to merge it into");
                continue;
            }
            if (shape.Transitions is not null)
            {
                refused.Add($"projection '{projection.Name}': `shape {projection.Name}` already has a `transitions` block");
                continue;
            }
            if (Handles(source, lineStarts, module, projection, table, tables, imported, out var import, out var events)
                is not { } handles)
            {
                refused.Add($"projection '{projection.Name}': {events}");
                continue;
            }
            if (Merge(source, lineStarts, projection, handles, analysis, out var block, out var reason) is not { } removal)
            {
                refused.Add($"projection '{projection.Name}': {reason}");
                continue;
            }
            if (shape.End is not { } shapeEnd)
            {
                refused.Add($"projection '{projection.Name}': the end of `shape {projection.Name}` is unknown");
                continue;
            }
            var close = Offset(lineStarts, source.Length, shapeEnd.Line, shapeEnd.Column) - 1;
            var these = new List<Edit> { new(close, close, block), removal };
            if (import is { } importEdit)
                these.Add(importEdit);
            if (refusal(Apply(source, [.. edits, .. these])) is { } why)
            {
                refused.Add($"projection '{projection.Name}': {why}");
                continue;
            }
            edits.AddRange(these);
            if (import is not null)
                imported.Add(handles);
            merged++;
        }

        if (edits.Count == 0)
            return new RewriteResult(source, 0, refused, []);
        return new RewriteResult(Apply(source, edits), merged, refused, []);
    }

    private static string Apply(string source, IEnumerable<Edit> edits)
    {
        var output = new StringBuilder(source);
        foreach (var edit in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
        {
            output.Remove(edit.Start, edit.End - edit.Start);
            output.Insert(edit.Start, edit.NewText);
        }
        return output.ToString();
    }

    /// <summary>The <c>transitions</c> block a projection becomes, and the
    /// edit that removes it; null, with the reason, when it cannot.</summary>
    private static Edit? Merge(
        string source, int[] lineStarts, ProjectionDecl projection, string handles, Lazy<ModuleAnalysis> analysis,
        out string block, out string reason)
    {
        block = "";
        reason = "";
        if (projection.End is not { } end)
        {
            reason = "its end is unknown";
            return null;
        }
        var start = Offset(lineStarts, source.Length, projection.Location.Line, projection.Location.Column);
        var stop = Offset(lineStarts, source.Length, end.Line, end.Column);

        // The verify blocks move as written, comments and all, from the
        // first one's doc comment to the last one's brace.
        var verifyStart = stop;
        var verifyEnd = stop;
        var lastMember = projection.Handlers.Count > 0 ? projection.Handlers[^1].End : projection.InitBlock.End;
        if (projection.VerifyBlocks.Count > 0 && lastMember is { } memberEnd
            && projection.VerifyBlocks[^1].End is { } lastVerify)
        {
            verifyStart = Offset(lineStarts, source.Length, memberEnd.Line, memberEnd.Column);
            while (verifyStart < source.Length && char.IsWhiteSpace(source[verifyStart]))
                verifyStart++;
            verifyEnd = Offset(lineStarts, source.Length, lastVerify.Line, lastVerify.Column);
        }
        if (source.IndexOf("//", start, verifyStart - start, StringComparison.Ordinal) >= 0
            || source.IndexOf("//", verifyEnd, stop - verifyEnd, StringComparison.Ordinal) >= 0)
        {
            reason = "a comment outside its verify blocks would be lost; move it, then run `compile fix` again";
            return null;
        }

        var sb = new StringBuilder();
        sb.Append("\n  transitions {\n");
        if (projection.InitBlock.TrailingExpr is ConstructExpr { Assignments: var seed })
        {
            sb.Append("    init { ");
            sb.Append(string.Join(", ", seed.Select(field => Text(source, lineStarts, field))));
            sb.Append(" }\n");
        }
        // A group of facts is headed by its union's name. A projection's
        // `rejects` has no head to move to: a fact is refused only through
        // its own `check`, and a merged handler carries none.
        sb.Append("    ").Append(handles).Append(" {\n");
        foreach (var handler in projection.Handlers)
        {
            if (Fact(source, lineStarts, handler, analysis, out var why) is not { } fact)
            {
                reason = why ?? $"the handler for '{handler.EventVariantName}' is not `return state;` or `return state with {{ ... }};`, " +
                    "so it has no arrow to become; write it as a fact by hand";
                return null;
            }
            sb.Append("      ").Append(fact).Append('\n');
        }
        sb.Append("    }\n");
        if (verifyStart < verifyEnd)
            sb.Append('\n').Append("    ").Append(source, verifyStart, verifyEnd - verifyStart).Append('\n');
        sb.Append("  }\n");
        block = sb.ToString();

        // The projection goes with the blank line after it.
        while (stop < source.Length && source[stop] is ' ' or '\t')
            stop++;
        if (stop < source.Length && source[stop] == '\n')
            stop++;
        if (stop < source.Length && source[stop] == '\n' && (start == 0 || source[start - 1] == '\n'))
            stop++;
        return new Edit(start, stop, "");
    }

    /// <summary>
    /// The union the merged group names: the projection's own event type when
    /// it is a union, else the union its alias renames. When that union's
    /// name is not in scope here, <paramref name="import"/> is the edit that
    /// brings it in. Null, with the reason in <paramref name="reason"/>, when
    /// no group this module can write names it.
    /// </summary>
    private static string? Handles(
        string source, int[] lineStarts, ModuleDecl module, ProjectionDecl projection, SymbolTable? table,
        IReadOnlyDictionary<string, SymbolTable> tables, HashSet<string> imported, out Edit? import, out string reason)
    {
        import = null;
        reason = "";
        var written = projection.EventUnion.Format();
        if (table is null || table.ResolveType(projection.EventUnion.Name)?.Declaration is UnionDecl)
            return written;
        if (TransitionAnalyzer.ResolveThroughAliases(projection.EventUnion.Name, table, tables) is not { } union)
        {
            reason = $"its events, `{written}`, are not a union or an alias of one, and a `handles` group names a union";
            return null;
        }
        var home = tables.Values.FirstOrDefault(t =>
            ReferenceEquals(t.ResolveOwnType(union.Name)?.Declaration, union))?.ModuleName;
        var here = table.ResolveType(union.Name);
        if (ReferenceEquals(here?.Declaration, union) || imported.Contains(union.Name))
            return union.Name;
        if (here is not null || home is null)
        {
            reason = $"its events are union '{(home is null ? "" : home + ".")}{union.Name}', which `{union.Name}` here does not name; "
                + $"rename what this module calls `{union.Name}`, then run `compile fix` again";
            return null;
        }

        // A type is never written with a module qualifier: the union's name
        // joins this module's import of its module, or a new import.
        var listed = module.Imports
            .Where(i => string.Equals(i.ModulePath, home, StringComparison.Ordinal) && i.TypeList.Count > 0)
            .OrderBy(i => (i.Location.Line, i.Location.Column))
            .FirstOrDefault();
        if (listed is not null)
        {
            var at = Offset(lineStarts, source.Length, listed.Location.Line, listed.Location.Column);
            var open = source.IndexOf('{', at);
            var close = open < 0 ? -1 : source.IndexOf('}', open);
            if (close < 0)
            {
                reason = $"the import of `{home}` has no list to add `{union.Name}` to";
                return null;
            }
            var end = close;
            while (end > open + 1 && char.IsWhiteSpace(source[end - 1]))
                end--;
            import = new Edit(end, end, $", {union.Name}");
            return union.Name;
        }
        var after = module.Imports.Count > 0
            ? module.Imports.OrderBy(i => (i.Location.Line, i.Location.Column)).Last().Location
            : module.Location;
        var lineEnd = source.IndexOf('\n', Offset(lineStarts, source.Length, after.Line, after.Column));
        if (lineEnd < 0)
            lineEnd = source.Length;
        import = new Edit(lineEnd, lineEnd,
            (module.Imports.Count > 0 ? "\n" : "\n\n") + $"import {home} {{ {union.Name} }}");
        return union.Name;
    }

    /// <summary>A handler as a fact line, or null when its body is not one
    /// of the two forms an arrow says. <paramref name="reason"/> is set when
    /// the body is one of them but its <c>state.Field</c> reads cannot be
    /// rewritten as they mean.</summary>
    private static string? Fact(
        string source, int[] lineStarts, WhenHandler handler, Lazy<ModuleAnalysis> analysis, out string? reason)
    {
        reason = null;
        if (handler.Body is not { Statements: [ReturnStatement { Value: var value }], TrailingExpr: null })
            return null;
        var head = handler.EventVariantName;
        switch (value)
        {
            case IdentifierExpr { Name: "state" }:
                return $"{head}: _ => unchanged";
            case WithExpr { Base: IdentifierExpr { Name: "state" }, Assignments: var assignments } update:
            {
                if (AccumulatorReads(update, handler, analysis.Value, out reason) is not { } reads)
                    return null;
                var fields = assignments.Select(assignment => Text(source, lineStarts, assignment, reads));
                var bound = assignments.Any(assignment => Names(assignment, handler.BindingName));
                return $"{head}{(bound ? $" {handler.BindingName}" : "")}: _ => with {{ {string.Join(", ", fields)} }}";
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Each <c>state.Field</c> under a handler's <c>with</c> that reads the
    /// accumulator, which the fact writes <c>Field</c>. The shared binder
    /// (<see cref="BoundSites"/>) says which <c>state</c> each is: a lambda
    /// parameter or a match binding named <c>state</c> shadows the
    /// accumulator, and a read of it is left as written. Null when
    /// <c>state</c> is the accumulator read some other way (no arrow says
    /// it; <paramref name="reason"/> stays null); when a read's field name is
    /// bound at the read, so <c>Field</c> would read the binding; or when the
    /// binder reaches no site for a <c>state</c>, so it cannot tell which it
    /// is. The last two set <paramref name="reason"/>.
    /// </summary>
    private static List<MemberAccessExpr>? AccumulatorReads(
        WithExpr update, WhenHandler handler, ModuleAnalysis analysis, out string? reason)
    {
        reason = null;
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var binders = new Dictionary<(SourceLocation, SourceLocation?), ISet<string>>();
        foreach (var assignment in update.Assignments)
            foreach (var site in BoundSites.Collect(
                assignment, noScope, analysis, Array.Empty<PathGuard>(), node => node is IdentifierExpr { Name: "state" }))
                binders[(site.Node.Location, site.Node.End)] = site.Binders;

        var reads = new List<MemberAccessExpr>();
        string? why = null;
        bool Visit(AstNode node, AstNode? parent)
        {
            if (node is IdentifierExpr { Name: "state" } state)
            {
                if (!binders.TryGetValue((state.Location, state.End), out var bound))
                {
                    why = $"in the handler for '{handler.EventVariantName}', the binder cannot tell whether `state` at "
                        + $"{state.Location.Line}:{state.Location.Column} is the record or a binding named `state`; write it as a fact by hand";
                    return false;
                }
                if (bound.Contains("state"))
                    return true;
                if (parent is not MemberAccessExpr read || !ReferenceEquals(read.Object, state))
                    return false;
                if (bound.Contains(read.MemberName)
                    || string.Equals(read.MemberName, handler.BindingName, StringComparison.Ordinal))
                {
                    why = $"in the handler for '{handler.EventVariantName}', `state.{read.MemberName}` would become "
                        + $"`{read.MemberName}`, which a binding at that read names; rename the binding, then run `compile fix` again";
                    return false;
                }
                reads.Add(read);
                return true;
            }
            return AstWalk.EvaluatedChildren(node).All(child => Visit(child, node));
        }

        if (!update.Assignments.All(assignment => Visit(assignment, null)))
        {
            reason = why;
            return null;
        }
        return reads;
    }

    private static bool Names(AstNode node, string name) =>
        node is IdentifierExpr id && string.Equals(id.Name, name, StringComparison.Ordinal)
        || AstWalk.Children(node).Any(child => Names(child, name));

    /// <summary>A node's text, with each <c>state.Field</c> in it written
    /// <c>Field</c>.</summary>
    private static string Text(string source, int[] lineStarts, AstNode node, IReadOnlyList<MemberAccessExpr>? reads = null)
    {
        var start = Offset(lineStarts, source.Length, node.Location.Line, node.Location.Column);
        var end = node.End is { } e ? Offset(lineStarts, source.Length, e.Line, e.Column) : start;
        var text = new StringBuilder(source, start, end - start, end - start);
        foreach (var read in (reads ?? []).OrderByDescending(r => (r.Location.Line, r.Location.Column)))
        {
            var at = Offset(lineStarts, source.Length, read.Location.Line, read.Location.Column);
            if (at < start || at >= end || read.End is not { } readEnd)
                continue;
            var to = Offset(lineStarts, source.Length, readEnd.Line, readEnd.Column);
            text.Remove(at - start, to - at);
            text.Insert(at - start, read.MemberName);
        }
        return text.ToString();
    }

    private static int[] LineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n') starts.Add(i + 1);
        return [.. starts];
    }

    private static int Offset(int[] lineStarts, int length, int line, int column)
    {
        if (line < 1 || line > lineStarts.Length) return length;
        return Math.Min(Math.Max(lineStarts[line - 1] + (column - 1), 0), length);
    }
}
