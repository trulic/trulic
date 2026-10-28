using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A fact's head written in the retired spelling (#744 with #1241, D16):
/// <c>Captured(c)</c> bound the whole value before a head was a pattern, and
/// a pattern reads it as a positional binding of the payload. Where that
/// reading fails or means something else, the head is
/// <see cref="DiagnosticCodes.RetiredTransitionSpelling"/>, analysis reads it
/// as the whole-value binding it meant (<c>Captured c</c>), so no error
/// follows from it, and <c>compile fix</c> rewrites it to that spelling:
/// <list type="bullet">
/// <item>the case is a type case, whose value a positional pattern does not
/// bind;</item>
/// <item>the case has no payload field, or two or more, where one binder
/// cannot stand by position;</item>
/// <item>the case has one payload field, and the arrows read a payload field
/// of the name (<c>c.Amount</c>) that the field's value does not have, so
/// only the whole value reads it.</item>
/// </list>
/// A head of one payload field whose arrows read the name as a value of the
/// field's type is the positional binding it now spells, and so is one whose
/// field is a record that has every field the arrows read
/// (<c>Captured(Amount: Payload)</c> reading <c>c.Amount</c> of a
/// <c>Payload</c> with an <c>Amount</c>): the positional reading holds, and
/// a rewrite would change what the arrows read.
/// <para>
/// A read counts only where the name is the head's binding: under a lambda
/// parameter, a match arm or a <c>let</c> that rebinds it
/// (<c>Items.map(c =&gt; c.Amount)</c>), the read is that binder's, as the
/// shared binder (<see cref="BoundSites"/>) scopes it.
/// </para>
/// <para>
/// A head of one payload field whose positional reading is ill-typed where
/// the whole-value reading fits is retired too: a read of the name, or of a
/// field of it, at a slot its positional type does not convert to and its
/// whole-value type does (<c>Last: c.Amount</c> at a <c>Payload</c> field,
/// <c>Big(c)</c> of an <c>Ev</c> parameter). It compiled before D16, so
/// the whole value is what it meant. The typed tables of the two readings
/// decide it, built only for a head whose arrows read its name.
/// </para>
/// </summary>
public static class RetiredFactBindings
{
    /// <summary>The retired head of <paramref name="fact"/>, its case and
    /// the name it binds, or null when the head is not the retired
    /// spelling. <paramref name="analysisOf"/> gives the analysis of the
    /// fact's module as written, which the binder scopes a read against and
    /// which types the positional reading; <paramref name="wholeAnalysisOf"/>
    /// the analysis of the module with this head read as the whole value.
    /// Each is built only for a head whose arrows read its name.</summary>
    internal static (CallExpr Head, string Case, IdentifierExpr Name)? Of(
        TransitionEntry fact, HandlesGroup group, Func<string, UnionDecl?> unionNamed,
        Func<string, IReadOnlyList<FieldDecl>?> fieldsOf, Func<ModuleAnalysis> analysisOf,
        Func<CallExpr, IdentifierExpr, ModuleAnalysis> wholeAnalysisOf)
    {
        if (fact.HeadPattern is not CallExpr { Arguments.Count: 1 } call
            || call.Arguments[0] is not IdentifierExpr binder
            || !ExpressionTypes.IsBinder(binder)
            || TransitionPatterns.StateName(call) is not { } caseName
            || unionNamed(group.Union.Name) is not { } union)
            return null;
        if (union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal)))
            return (call, caseName, binder);
        if (union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) is not { } variant)
            return null;
        if (variant.Fields.Count != 1)
            return (call, caseName, binder);
        // A payload field the arrows read of the name, which the field's own
        // value does not have: the positional reading fails there.
        var held = fieldsOf(variant.Fields[0].Type.Name)?.Select(f => f.Name) ?? [];
        var fields = new HashSet<string>(variant.Fields.Select(f => f.Name), StringComparer.Ordinal);
        fields.ExceptWith(held);
        if (fields.Count > 0 && fact.Arrows.SelectMany(Roots).Any(root => ReadsPayloadField(root, binder.Name, fields, analysisOf)))
            return (call, caseName, binder);
        return PositionalReadingIllTyped(fact, binder.Name, analysisOf, () => wholeAnalysisOf(call, binder))
            ? (call, caseName, binder)
            : null;
    }

    /// <summary>
    /// Whether a read of the head's binding <paramref name="name"/>, or of a
    /// field of it, fills a slot its positional type does not convert to,
    /// while under the whole-value reading every such read fits its slot.
    /// The reads are the name and each member access over it, outside a
    /// binder that rebinds the name.
    /// </summary>
    private static bool PositionalReadingIllTyped(
        TransitionEntry fact, string name, Func<ModuleAnalysis> positional, Func<ModuleAnalysis> whole)
    {
        var reads = fact.Arrows.SelectMany(Roots).SelectMany(root => ReadChains(root, name, positional)).ToList();
        if (reads.Count == 0)
            return false;
        var asWritten = positional();
        if (!reads.Any(read => asWritten.Typed.MisfitSlotAt(read) is not null))
            return false;
        var asWhole = whole();
        return reads.All(read => asWhole.Typed.MisfitSlotAt(read) is null);
    }

    /// <summary>Each read of <paramref name="name"/> under
    /// <paramref name="root"/> that is the head's binding, with every member
    /// access over it (<c>c</c>, <c>c.Amount</c>, <c>c.Amount.Amount</c>).</summary>
    private static List<AstNode> ReadChains(AstNode root, string name, Func<ModuleAnalysis> analysisOf)
    {
        bool Names(AstNode node) => node switch
        {
            IdentifierExpr id => id.Name == name,
            QualifiedIdentifierExpr path => path.Parts.Count >= 2 && path.Parts[0] == name,
            _ => false,
        };
        var found = new List<(AstNode Read, List<AstNode> Chain)>();
        void Walk(AstNode node, List<AstNode> ancestors)
        {
            if (Names(node))
            {
                var chain = new List<AstNode> { node };
                var inner = node;
                for (var i = ancestors.Count - 1; i >= 0 && ancestors[i] is MemberAccessExpr access && ReferenceEquals(access.Object, inner); i--)
                {
                    chain.Add(access);
                    inner = access;
                }
                found.Add((node, chain));
                return;
            }
            ancestors.Add(node);
            foreach (var child in AstWalk.EvaluatedChildren(node))
                Walk(child, ancestors);
            ancestors.RemoveAt(ancestors.Count - 1);
        }
        Walk(root, []);
        if (found.Count == 0)
            return [];
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = BoundSites.Collect(root, noScope, analysisOf(), Array.Empty<PathGuard>(), Names);
        return found
            .Where(read => !sites.Any(site => ReferenceEquals(site.Node, read.Read) && site.Binders.Contains(name)))
            .SelectMany(read => read.Chain)
            .ToList();
    }

    private static IEnumerable<AstNode> Roots(TransitionArrow arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        if (arrow.TargetVariant is { } target) yield return target;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
        foreach (var update in arrow.WithUpdates)
            yield return update.Value;
    }

    /// <summary>Whether <paramref name="root"/> reads one of
    /// <paramref name="fields"/> of the head's binding
    /// <paramref name="name"/>. A read under a binder that rebinds the name
    /// is that binder's; a read the binder reaches no site for counts, as
    /// the read it is written as.</summary>
    private static bool ReadsPayloadField(
        AstNode root, string name, HashSet<string> fields, Func<ModuleAnalysis> analysisOf)
    {
        bool Reads(AstNode node) => node switch
        {
            MemberAccessExpr { Object: IdentifierExpr id } access => id.Name == name && fields.Contains(access.MemberName),
            QualifiedIdentifierExpr path => path.Parts.Count >= 2 && path.Parts[0] == name && fields.Contains(path.Parts[1]),
            _ => false,
        };
        var reads = new List<AstNode>();
        void Find(AstNode node)
        {
            if (Reads(node))
                reads.Add(node);
            foreach (var child in AstWalk.Children(node))
                Find(child);
        }
        Find(root);
        if (reads.Count == 0)
            return false;
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = BoundSites.Collect(root, noScope, analysisOf(), Array.Empty<PathGuard>(), Reads);
        return reads.Any(read => !sites.Any(site => ReferenceEquals(site.Node, read) && site.Binders.Contains(name)));
    }

    /// <summary>
    /// Each retired head of <paramref name="module"/> reported, and read as
    /// the whole-value binding it meant. The module is returned as it is
    /// when none is retired.
    /// </summary>
    internal static (ModuleDecl Module, List<Diagnostic> Diagnostics) Normalize(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var unionNamed = TransitionFacts.UnionsIn(module, modules);
        var fieldsOf = TransitionFacts.RecordFieldsIn(module, modules);
        var analysis = new Lazy<ModuleAnalysis>(() => ModuleAnalysis.Build(module, modules));
        var diagnostics = new List<Diagnostic>();
        var normalized = WithWholeBindings(module, (fact, group) =>
        {
            if (Of(fact, group, unionNamed, fieldsOf, () => analysis.Value,
                    (head, name) => WholeAnalysis(module, modules, head, name)) is not { } retired)
                return null;
            diagnostics.Add(Diagnostic(retired.Head, retired.Case, retired.Name, unionNamed(group.Union.Name)!));
            return retired.Name;
        });
        return (normalized, diagnostics);
    }

    /// <summary>The analysis of <paramref name="module"/> with
    /// <paramref name="head"/> read as the whole-value binding
    /// <paramref name="name"/>.</summary>
    private static ModuleAnalysis WholeAnalysis(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules, CallExpr head, IdentifierExpr name) =>
        ModuleAnalysis.Build(
            WithWholeBindings(module, (fact, _) => ReferenceEquals(fact.HeadPattern, head) ? name : null),
            modules);

    /// <summary><paramref name="module"/> with each fact whose head
    /// <paramref name="retire"/> names a binding for read as that whole-value
    /// binding; the module as it is when it names none. The arrows are kept
    /// as they are, so a node of them is the same in both.</summary>
    private static ModuleDecl WithWholeBindings(
        ModuleDecl module, Func<TransitionEntry, HandlesGroup, IdentifierExpr?> retire)
    {
        var any = false;
        TransitionsBlock? Rewrite(TransitionsBlock? block)
        {
            if (block is null || block.Handles.Count == 0)
                return block;
            var changed = false;
            var groups = block.Handles.Select(group =>
            {
                var facts = group.Facts.Select(fact =>
                {
                    if (fact.HeadPattern is not CallExpr head || retire(fact, group) is not { } name)
                        return fact;
                    changed = true;
                    return fact with
                    {
                        Binding = name.Name,
                        HeadPattern = new BindingPattern(head.Target, name, head.Location),
                    };
                }).ToList();
                return group with { Facts = facts };
            }).ToList();
            any |= changed;
            return changed ? block with { Handles = groups } : block;
        }
        var declarations = module.Declarations.Select(declaration => declaration switch
        {
            ShapeDecl shape when Rewrite(shape.Transitions) is var t && !ReferenceEquals(t, shape.Transitions) =>
                shape with { Transitions = t },
            EntityDecl entity when Rewrite(entity.Transitions) is var t && !ReferenceEquals(t, entity.Transitions) =>
                entity with { Transitions = t },
            UnionDecl union when Rewrite(union.Transitions) is var t && !ReferenceEquals(t, union.Transitions) =>
                union with { Transitions = t },
            _ => declaration,
        }).ToList();
        return any ? module with { Declarations = declarations } : module;
    }

    private static Diagnostic Diagnostic(CallExpr head, string caseName, IdentifierExpr name, UnionDecl union)
    {
        var written = $"{caseName}({name.Name})";
        var why = union.TypeCases.Any(t => UnionCases.NameOf(t) == caseName)
            ? $"`{caseName}` is a type case, and a positional pattern binds the fields of its value, not the value"
            : union.Variants.First(v => v.Name == caseName).Fields.Count switch
            {
                0 => $"`{caseName}` carries no payload for a positional pattern to bind",
                1 => $"a positional pattern binds `{caseName}`'s payload field, and the arrows read `{name.Name}` as the whole value",
                var n => $"`{caseName}` carries {n} payload fields, which a pattern binds by name",
            };
        return new Diagnostic(
            DiagnosticCodes.RetiredTransitionSpelling,
            $"A fact's head is a pattern now, so `{written}` no longer binds the whole value: {why}. "
                + $"Write `{caseName} {name.Name}` to bind it",
            DiagnosticSeverity.Error,
            head.Location)
        {
            Help = "run `trulic compile fix` to rewrite it",
        };
    }

    /// <summary>The outcome of one source: the rewritten text, or the input
    /// unchanged when nothing applied.</summary>
    public sealed record RewriteResult(string Output, int Applied);

    /// <summary>
    /// The <c>compile fix</c> rewrite over a system: each retired head
    /// becomes <c>Case name</c>. The heads are found by the rule analysis
    /// reports by, over the system's declarations, so a union of another
    /// module is read where it is declared. A source that does not parse
    /// leaves the system as it is.
    /// </summary>
    public static IReadOnlyList<RewriteResult> Rewrite(IReadOnlyList<string> sources)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();
        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null)
                return unchanged;
            modules.Add(module);
        }
        var results = new List<RewriteResult>();
        for (var i = 0; i < modules.Count; i++)
        {
            var unionNamed = TransitionFacts.UnionsIn(modules[i], modules);
            var fieldsOf = TransitionFacts.RecordFieldsIn(modules[i], modules);
            var module = modules[i];
            var analysis = new Lazy<ModuleAnalysis>(() => ModuleAnalysis.Build(module, modules));
            var heads = TransitionPatterns.Facts(modules[i])
                .Select(pair => Of(pair.Fact, pair.Group, unionNamed, fieldsOf, () => analysis.Value,
                    (head, name) => WholeAnalysis(module, modules, head, name)))
                .OfType<(CallExpr Head, string Case, IdentifierExpr Name)>()
                .ToList();
            results.Add(heads.Count == 0 ? unchanged[i] : Apply(sources[i], heads));
        }
        return results;
    }

    private static RewriteResult Apply(string source, IReadOnlyList<(CallExpr Head, string Case, IdentifierExpr Name)> heads)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);
        var edits = new SortedDictionary<int, (int Length, string Text)>();
        foreach (var (head, _, name) in heads)
        {
            if (head.Location.Line < 1 || head.Location.Line > lineStarts.Count)
                continue;
            var start = lineStarts[head.Location.Line - 1] + head.Location.Column - 1;
            var match = Regex.Match(source.Substring(start),
                $@"^([A-Za-z_][A-Za-z0-9_.]*(?:<[^()\n]*>)?)\s*\(\s*{Regex.Escape(name.Name)}\s*\)");
            if (match.Success)
                edits[start] = (match.Length, $"{match.Groups[1].Value} {name.Name}");
        }
        if (edits.Count == 0)
            return new RewriteResult(source, 0);
        var builder = new StringBuilder(source);
        foreach (var edit in edits.Reverse())
            builder.Remove(edit.Key, edit.Value.Length).Insert(edit.Key, edit.Value.Text);
        return new RewriteResult(builder.ToString(), edits.Count);
    }
}
