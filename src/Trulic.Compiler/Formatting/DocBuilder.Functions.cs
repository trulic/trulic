using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Formatting;

internal sealed partial class DocBuilder
{
    // -------------------------------------------------------------------------
    // Functions
    // -------------------------------------------------------------------------

    private Doc BuildFunction(FunctionDecl f)
    {
        var prefix = f.Kind switch
        {
            FunctionKind.Pure => "pure ",
            FunctionKind.Contextual => "contextual ",
            _ => f.IsPublic ? "public extern " : "extern ",
        };

        var returnTags = string.Concat(f.ReturnTags.Select(t => "@" + t.Name + " "));
        var header = Doc.Concat(
            T(prefix + f.Name),
            ParamList(f.Params),
            T(": " + returnTags + TypeRefText(f.ReturnType)));

        var spec = new List<Doc>();
        if (f.Rejects is not null)
            spec.Add(T("rejects " + TypeRefText(f.Rejects)));
        if (f.Capabilities.Count > 0)
            spec.Add(T("using [" + string.Join(", ", f.Capabilities) + "]"));
        if (f.Fulfills.Count > 0)
            spec.Add(FulfillsClause(f.Fulfills));
        foreach (var c in f.Checks)
            spec.Add(BuildCheckClause(c));
        foreach (var v in f.VerifyBlocks)
            spec.Add(BuildVerifyBlock(v, VerifyInputStyle.Function));
        foreach (var p in f.ProofBlocks)
            spec.Add(BuildQuantified("proof", p.Name, p.Bindings, p.Where, p.Assertions, p.Fulfills));
        foreach (var cj in f.ConjectureBlocks)
            spec.Add(BuildQuantified("conjecture", cj.Name, cj.Bindings, cj.Where, cj.Assertions, cj.Fulfills));

        var doc = header;
        if (spec.Count > 0)
            doc = Doc.Concat(doc, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, spec))));
        if (f.Body is not null)
            doc = Doc.Concat(doc, Doc.Hardline, BuildBlock(f.Body));

        return WithDocAndTags(f.Doc, System.Array.Empty<TagApplication>(), doc);
    }

    private Doc ParamList(IReadOnlyList<ParamDecl> parameters)
    {
        if (parameters.Count == 0)
            return T("()");
        var items = parameters.Select(BuildParam).ToList();
        var inner = Doc.Concat(
            T("("),
            Doc.Indent(Doc.Concat(Doc.Softline, Doc.Join(Doc.Concat(T(","), Doc.Line), items))),
            Doc.Softline,
            T(")"));
        return Doc.Group(inner);
    }

    private Doc BuildParam(ParamDecl p)
    {
        var tags = string.Concat(p.Tags.Select(t => "@" + t.Name + " "));
        return T(p.Name + ": " + tags + TypeRefText(p.Type));
    }

    private static Doc FulfillsClause(IReadOnlyList<string> refs) =>
        T("fulfills(" + string.Join(", ", refs.Select(Quote)) + ")");

    // -------------------------------------------------------------------------
    // Check clauses
    // -------------------------------------------------------------------------

    private Doc BuildCheckClause(CheckClause c)
    {
        // The optional label (#210) renders as a leading string literal between
        // `check` and the condition so `compile format` round-trips it.
        var head = c.Label is null ? T("check ") : T("check " + Quote(c.Label) + " ");
        var main = Doc.Group(Doc.Concat(
            head,
            Expr(c.Condition),
            Doc.Indent(Doc.Concat(Doc.Line, T("rejects "), Expr(c.RejectsExpr)))));

        if (c.Because is null)
            return main;

        return Doc.Concat(main, Doc.Indent(Doc.Concat(Doc.Hardline, T("because " + Quote(c.Because)))));
    }

    // -------------------------------------------------------------------------
    // Verify blocks
    // -------------------------------------------------------------------------

    private enum VerifyInputStyle { Function, Transition, Projection }

    private Doc BuildVerifyBlock(VerifyBlock v, VerifyInputStyle style)
    {
        var header = T("verify " + Quote(v.Name));
        if (v.Assertions.Count == 0)
            return Doc.Concat(header, T(" { }"));
        var assertions = v.Assertions.Select(a => BuildAssertion(a, style)).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, assertions)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    private Doc BuildAssertion(VerifyAssertion a, VerifyInputStyle style)
    {
        Doc inputs;
        if (style == VerifyInputStyle.Function)
        {
            var items = a.Inputs.Select(Expr).ToList();
            // The leading subject application (ADR-0012): render the explicit
            // `it(args)` when the author wrote it, else the terse `(args)` sugar.
            var head = a.SubjectExplicit ? T("it(") : T("(");
            inputs = Doc.Concat(head, Doc.Join(T(", "), items), T(")"));
        }
        else
        {
            // Transition (a call) and projection (an event list) inputs render
            // as a single self-delimiting expression.
            inputs = a.Inputs.Count > 0 ? Expr(a.Inputs[0]) : T("()");
        }

        return Doc.Concat(inputs, T(" "), BuildExpectation(a.Expected));
    }

    /// <summary>
    /// Renders one <c>is { … }</c> entry: a <c>Field: value</c> equality, a
    /// colon-bound comparison chain (<c>Total: &gt; 30.00 &amp;&amp; &lt; 100.00</c>,
    /// factoring the bound field back out of the desugared conjunction), or a
    /// bare whole-subject predicate (<c>Items.contains(x)</c>).
    /// </summary>
    private Doc BuildPatternItem(VerifyPatternItem item)
    {
        if (item.Field is not null)
            return BuildFieldAssignment(item.Field);

        if (item.BoundPath is not null)
            return Doc.Concat(T(string.Join(".", item.BoundPath) + ": "), FieldRelative(item.Predicate!, item.BoundPath));

        return Expr(item.Predicate!);
    }

    /// <summary>Renders a colon-bound comparison chain relative to its field:
    /// <c>Field &gt; 30 &amp;&amp; Field &lt; 100</c> becomes <c>&gt; 30 &amp;&amp; &lt; 100</c>
    /// by dropping the repeated field operand from each comparison.</summary>
    private Doc FieldRelative(AstNode predicate, IReadOnlyList<string> path)
    {
        if (predicate is BinaryExpr { Operator: "&&" or "||" } chain)
            return Doc.Concat(FieldRelative(chain.Left, path), T(" " + chain.Operator + " "), FieldRelative(chain.Right, path));
        // ParseOneFieldComparison reads the operand with ParseAddSub, thus an
        // operand below the additive level needs its parentheses:
        // `Flag: > (a && b)` prints `> a && b`, which the chain loop reads as
        // `(Flag > a) && b`. Snapshots/precedence-parens/bound-field-chain pins
        // each form.
        if (predicate is BinaryExpr cmp)
            return Doc.Concat(T(cmp.Operator + " "), ParenIf(cmp.Right, Prec(cmp.Right) < AdditiveLevel));
        // Defensive: a shape the parser never produces for a bound path.
        return Expr(predicate);
    }

    private Doc BuildExpectation(VerifyExpectation e)
    {
        if (e.PatternItems is not null)
        {
            var items = e.PatternItems.Select(BuildPatternItem).ToList();
            return Doc.Concat(T("is "), BraceFields(items, e.TrailingComma));
        }

        if (e.TaggedWith is not null)
        {
            var not = e.NotTagged ? " not" : string.Empty;
            var tags = "[" + string.Join(", ", e.TaggedWith.Select(t => "@" + t.Name)) + "]";
            return Doc.Concat(T("is "), Expr(e.EqualityValue!), T(not + " tagged " + tags));
        }

        if (e.RejectsValue is not null)
            return Doc.Concat(T("rejects "), Expr(e.RejectsValue));

        if (e.EmitsValues is not null)
        {
            var events = e.EmitsValues.Select(Expr).ToList();
            return Doc.Concat(
                T("== "), Expr(e.EqualityValue!),
                T(" emits "), DelimitedList("[", "]", events, e.TrailingComma, spaceWhenInline: false));
        }

        return Doc.Concat(T(e.ComparisonOp + " "), Expr(e.EqualityValue!));
    }

    // -------------------------------------------------------------------------
    // Proof / conjecture
    // -------------------------------------------------------------------------

    private Doc BuildQuantified(
        string keyword,
        string name,
        IReadOnlyList<ForallBinding> bindings,
        AstNode? where,
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyList<string> fulfills)
    {
        var sb = new StringBuilder(keyword + " " + Quote(name) + " ");
        if (fulfills.Count > 0)
            sb.Append("fulfills(").Append(string.Join(", ", fulfills.Select(Quote))).Append(") ");
        sb.Append("forall (");
        sb.Append(string.Join(", ", bindings.Select(b => b.Type is null ? b.Name : b.Name + ": " + TypeRefText(b.Type))));
        sb.Append(')');

        Doc header = T(sb.ToString());
        if (where is not null)
            header = Doc.Concat(header, T(" where "), Expr(where));

        if (assertions.Count == 0)
            return Doc.Concat(header, T(" { }"));

        var rows = assertions.Select(a => BuildAssertion(a, VerifyInputStyle.Function)).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, rows)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    // -------------------------------------------------------------------------
    // Transitions
    // -------------------------------------------------------------------------

    private Doc BuildTransitions(TransitionsBlock t)
    {
        var header = T("transitions on " + t.TargetField);

        var members = new List<Doc>();
        if (t.Capabilities.Count > 0)
            members.Add(T("using [" + string.Join(", ", t.Capabilities) + "]"));
        foreach (var e in t.Entries)
            members.Add(BuildTransitionEntry(e));
        if (t.Forbidden.Count > 0)
            members.Add(BuildForbiddenBlock(t.Forbidden));
        foreach (var v in t.VerifyBlocks)
            members.Add(BuildVerifyBlock(v, VerifyInputStyle.Transition));

        // One blank line between transition members.
        var entries = new List<Doc>();
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0)
                entries.Add(Doc.Nil);
            entries.Add(members[i]);
        }

        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, entries)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    private Doc BuildTransitionEntry(TransitionEntry e)
    {
        var header = Doc.Concat(T(e.Name), ParamList(e.Params));
        var arrows = e.Arrows.Select(BuildTransitionArrow).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, arrows)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    private Doc BuildTransitionArrow(TransitionArrow arrow)
    {
        var sources = arrow.SourceVariants.Count == 1
            ? arrow.SourceVariants[0]
            : "[" + string.Join(", ", arrow.SourceVariants) + "]";
        var head = Doc.Concat(T(sources + " => "), Expr(arrow.TargetVariant));

        var extras = new List<Doc>();
        foreach (var c in arrow.Checks)
            extras.Add(BuildCheckClause(c));
        if (arrow.WithUpdates.Count > 0)
        {
            var updates = arrow.WithUpdates.Select(BuildFieldAssignment).ToList();
            extras.Add(Doc.Concat(T("with "), BraceFields(updates, arrow.WithTrailingComma)));
        }
        if (arrow.Fulfills.Count > 0)
            extras.Add(FulfillsClause(arrow.Fulfills));

        if (extras.Count == 0)
            return head;
        return Doc.Concat(head, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, extras))));
    }

    private Doc BuildForbiddenBlock(IReadOnlyList<ForbiddenTransitionEntry> forbidden)
    {
        var rows = forbidden.Select(BuildForbiddenEntry).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, rows)));
        return Doc.Concat(T("forbidden {"), body, Doc.Hardline, T("}"));
    }

    private Doc BuildForbiddenEntry(ForbiddenTransitionEntry e)
    {
        var sources = e.SourceVariants.Count == 1
            ? e.SourceVariants[0]
            : "[" + string.Join(", ", e.SourceVariants) + "]";
        var doc = T(sources + " => " + e.TargetVariant);
        if (e.Because is not null)
            return Doc.Concat(doc, T(" because " + Quote(e.Because)));
        return doc;
    }
}
