using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Formatting;

internal sealed partial class DocBuilder
{
    private enum FunctionSpecCategory
    {
        Rejects,
        Capabilities,
        Fulfills,
        Check,
        Verify,
        Proof,
        Conjecture,
    }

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

        var pending = new List<(int SourceLine, FunctionSpecCategory Category, int Sequence,
            int SelfLine, bool TakesTrailing, System.Func<Doc> Build)>();
        var sequence = 0;
        void AddSpec(int sourceLine, FunctionSpecCategory category, int selfLine,
            bool takesTrailing, System.Func<Doc> build) =>
            pending.Add((sourceLine, category, sequence++, selfLine, takesTrailing, build));

        if (f.Rejects is not null)
            AddSpec(f.RejectsClauseLocation?.Line ?? f.Rejects.Location.Line, FunctionSpecCategory.Rejects,
                f.RejectsClauseLocation?.Line ?? f.Rejects.Location.Line, true,
                () => T("rejects " + TypeRefText(f.Rejects)));
        if (f.Capabilities.Count > 0)
            AddSpec(f.CapabilitiesClauseLocation?.Line ?? f.Location.Line, FunctionSpecCategory.Capabilities,
                f.CapabilitiesClauseLocation?.Line ?? f.Location.Line, true,
                () => T("using [" + string.Join(", ", f.Capabilities) + "]"));
        if (f.Fulfills.Count > 0)
            AddSpec(f.FulfillsClauseLocation?.Line ?? f.Location.Line, FunctionSpecCategory.Fulfills,
                f.FulfillsClauseLocation?.Line ?? f.Location.Line, true,
                () => FulfillsClause(f.Fulfills));
        foreach (var c in f.Checks)
            AddSpec(c.Location.Line, FunctionSpecCategory.Check, c.Location.Line, true, () => BuildCheckClause(c));
        foreach (var v in f.VerifyBlocks)
        {
            var topLine = v.Doc?.Location.Line ?? v.Location.Line;
            AddSpec(topLine, FunctionSpecCategory.Verify, v.Location.Line, false,
                () => BuildVerifyBlock(v, VerifyInputStyle.Function));
        }
        foreach (var p in f.ProofBlocks)
            AddSpec(p.Location.Line, FunctionSpecCategory.Proof, p.Location.Line, true,
                () => BuildQuantified("proof", p.Name, p.Bindings, p.Where, p.Assertions, p.Fulfills,
                    p.OpeningBraceLocation?.Line ?? p.Location.Line, p.End?.Line ?? p.Location.Line));
        foreach (var cj in f.ConjectureBlocks)
            AddSpec(cj.Location.Line, FunctionSpecCategory.Conjecture, cj.Location.Line, true,
                () => BuildQuantified("conjecture", cj.Name, cj.Bindings, cj.Where, cj.Assertions, cj.Fulfills,
                    cj.OpeningBraceLocation?.Line ?? cj.Location.Line, cj.End?.Line ?? cj.Location.Line));

        var captured = new List<(FunctionSpecCategory Category, int Sequence, List<LeadingLine> Leading, Doc Content)>();
        foreach (var item in pending.OrderBy(item => item.SourceLine).ThenBy(item => item.Sequence))
        {
            var leading = _trivia.TakeLeadingBefore(item.SourceLine);
            var content = item.Build();
            if (item.TakesTrailing && _trivia.TakeTrailing(item.SelfLine) is { } trailing)
                content = Doc.Concat(content, T("  "), trailing);
            captured.Add((item.Category, item.Sequence, leading, content));
        }

        var spec = new List<Doc>();
        foreach (var item in captured.OrderBy(item => item.Category).ThenBy(item => item.Sequence))
        {
            AppendMemberLeading(spec, item.Leading, isFirst: spec.Count == 0);
            spec.Add(item.Content);
        }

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
        // `check` and the condition. A condition whose first token the parser
        // would read as a continuation of that string takes parentheses, or the
        // re-parse binds it to the label instead.
        var head = c.Label is null ? T("check ") : T("check " + Quote(c.Label) + " ");
        var condition = c.Label is not null && ContinuesTheLabel(c.Condition)
            ? Doc.Concat(T("("), Expr(c.Condition), T(")"))
            : Expr(c.Condition);
        var main = Doc.Group(Doc.Concat(
            head,
            condition,
            Doc.Indent(Doc.Concat(Doc.Line, T("rejects "), Expr(c.RejectsExpr)))));

        if (c.Because is null)
            return main;

        return Doc.Concat(main, Doc.Indent(Doc.Concat(Doc.Hardline, T("because " + Quote(c.Because)))));
    }

    /// <summary>
    /// Whether the first token of the printed condition is one
    /// <see cref="Syntax.Parsing.Parser.StringContinuesAsCondition"/> reads as a
    /// continuation of the label's string literal. The printer asks the parser's
    /// own question, on the bytes it is about to write, rather than keeping a
    /// second list that the two owners could drift apart.
    /// <para>
    /// Text the lexer cannot read answers YES. Parentheses always re-parse as a
    /// labelled check and a bare condition may not, so the answer this method
    /// cannot determine is the one that keeps the program. The input is a render
    /// of an expression the parser already produced, so no source reaches that
    /// branch: it is unreachable rather than conservative, and
    /// <c>CheckLabelContinuationTests</c> covers the determined answers only.
    /// </para>
    /// </summary>
    private static bool ContinuesTheLabel(AstNode condition)
    {
        var lexed = Lexer.Tokenize(Formatter.FormatExpression(condition));
        return lexed.Diagnostics.Count > 0
            || lexed.Tokens.Count == 0
            || Parser.StringContinuesAsCondition(lexed.Tokens[0]);
    }

    // -------------------------------------------------------------------------
    // Verify blocks
    // -------------------------------------------------------------------------

    private enum VerifyInputStyle { Function, Transition, Projection }

    private Doc BuildVerifyBlock(VerifyBlock v, VerifyInputStyle style)
    {
        var header = T("verify " + Quote(v.Name));
        if (v.Fulfills.Count > 0)
            header = Doc.Concat(header, T(" "), FulfillsClause(v.Fulfills));
        var assertions = v.Assertions
            .Select(a => new MemberItem(a.Location.Line, a.Location.Line, () => BuildAssertion(a, style)))
            .ToList();
        return WithDocAndTags(v.Doc, System.Array.Empty<TagApplication>(),
            BracedMembers(header, v.Location.Line, assertions, v.End?.Line ?? v.Location.Line));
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
    /// colon-bound comparison chain (<c>Total: &gt; 30.00 &amp;&amp; &lt; 100.00</c>),
    /// a nested structural block (<c>Line: { Qty: 2 }</c>), or a bare
    /// whole-subject predicate (<c>Items.contains(x)</c>).
    /// <see cref="ComparisonPatterns"/> owns the inverse of each desugaring, so
    /// this method never factors a field out of an entry that does not hold it.
    /// </summary>
    private Doc BuildPatternItem(VerifyPatternItem item)
    {
        if (item.Field is not null)
            return BuildFieldAssignment(item.Field);

        if (item.BoundPath is not null
            && ComparisonPatterns.FieldExpectationEntries(item.Predicate!, item.BoundPath) is { } entries)
        {
            return Doc.Concat(T(string.Join(".", item.BoundPath) + ": "), FieldRelative(entries));
        }

        // A colon-bound item with no path is a nested structural block. The
        // parser keeps no record of where the block was, so the inverse reads
        // it back out of the paths the entries share.
        if (item is { ColonBound: true, BoundPath: null }
            && ComparisonPatterns.AsNestedExpectation(item.Predicate!) is { } nested)
        {
            return BuildNestedExpectation(nested);
        }

        // A predicate the colon form cannot spell prints whole, as the bare
        // pattern item the same braces also accept. That keeps every term.
        return Expr(item.Predicate!);
    }

    private Doc BuildNestedExpectation(ComparisonPatterns.NestedExpectation nested)
    {
        var entries = nested.Entries.Select(BuildNestedEntry).ToList();
        return Doc.Concat(T(string.Join(".", nested.Path) + ": "), BraceFields(entries, forceBreak: false));
    }

    private Doc BuildNestedEntry(ComparisonPatterns.NestedEntry entry)
    {
        var name = T(string.Join(".", entry.Path) + ": ");

        // A lone equality reads back as the plain value form the author most
        // likely wrote, and builds the same comparison the parser synthesized.
        if (entry.Expectation is [{ Connector: "", Comparison: { Operator: "==" } only }])
            return Doc.Concat(name, Expr(only.Operand));

        return Doc.Concat(name, FieldRelative(entry.Expectation));
    }

    /// <summary>Renders a colon-bound comparison chain relative to its field:
    /// <c>Field &gt; 30 &amp;&amp; Field &lt; 100</c> becomes <c>&gt; 30 &amp;&amp; &lt; 100</c>.
    /// <see cref="ComparisonPatterns.FieldExpectationEntries"/> decides which
    /// entries lose the field, so an entry it does not factor keeps both
    /// operands.</summary>
    private Doc FieldRelative(IReadOnlyList<ComparisonPatterns.FieldExpectationEntry> entries)
    {
        var parts = new List<Doc>();
        foreach (var entry in entries)
        {
            if (parts.Count > 0)
                parts.Add(T(" " + entry.Connector + " "));

            // ParseOneFieldComparison reads the operand with ParseAddSub, thus
            // an operand below the additive level needs its parentheses:
            // `Flag: > (a && b)` prints `> a && b`, which the chain loop reads
            // as `(Flag > a) && b`. An unfactored entry is read with ParseExpr,
            // which needs none.
            parts.Add(entry.Comparison is { } cmp
                ? Doc.Concat(T(cmp.Operator + " "), ParenIf(cmp.Operand, Prec(cmp.Operand) < AdditiveLevel))
                : Expr(entry.Whole));
        }

        return Doc.Concat(parts);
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
        IReadOnlyList<string> fulfills,
        int headerLine,
        int closingLine)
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

        var rows = assertions
            .Select(a => new MemberItem(a.Location.Line, a.Location.Line,
                () => BuildAssertion(a, VerifyInputStyle.Function)))
            .ToList();
        return BracedMembers(header, headerLine, rows, closingLine);
    }

    // -------------------------------------------------------------------------
    // Transitions
    // -------------------------------------------------------------------------

    private Doc BuildTransitions(TransitionsBlock t)
    {
        var header = T("transitions on " + t.TargetField);

        var members = new List<MemberItem>();
        if (t.Capabilities.Count > 0)
            members.Add(new MemberItem(t.Location.Line, t.Location.Line,
                () => T("using [" + string.Join(", ", t.Capabilities) + "]")));
        foreach (var e in t.Entries)
            members.Add(new MemberItem(e.Doc?.Location.Line ?? e.Location.Line, e.Location.Line,
                () => BuildTransitionEntry(e)));
        foreach (var group in t.Forbidden.GroupBy(e => e.HeaderLocation?.Line ?? e.Location.Line))
        {
            var entries = group.ToList();
            var headerLine = group.Key;
            members.Add(new MemberItem(headerLine, headerLine,
                () => BuildForbiddenBlock(
                    entries,
                    headerLine,
                    entries[^1].End?.Line ?? entries[^1].Location.Line)));
        }
        foreach (var v in t.VerifyBlocks)
            members.Add(new MemberItem(v.Doc?.Location.Line ?? v.Location.Line, v.Location.Line,
                () => BuildVerifyBlock(v, VerifyInputStyle.Transition)));
        members.Sort((a, b) => a.TopLine.CompareTo(b.TopLine));
        return BracedMembers(header, t.Location.Line, members, t.End?.Line ?? t.Location.Line, blankBetween: true);
    }

    private Doc BuildTransitionEntry(TransitionEntry e)
    {
        var header = Doc.Concat(T(e.Name), ParamList(e.Params));
        var arrows = e.Arrows
            .Select(a => new MemberItem(a.Location.Line, a.Location.Line, () => BuildTransitionArrow(a)))
            .ToList();
        return WithDocAndTags(e.Doc, System.Array.Empty<TagApplication>(),
            BracedMembers(header, e.OpeningBraceLocation?.Line ?? e.Location.Line,
                arrows, e.End?.Line ?? e.Location.Line));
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

    private Doc BuildForbiddenBlock(
        IReadOnlyList<ForbiddenTransitionEntry> forbidden,
        int headerLine,
        int closingLine)
    {
        var rows = forbidden
            .Select(e => new MemberItem(e.Location.Line, e.Location.Line, () => BuildForbiddenEntry(e)))
            .ToList();
        return BracedMembers(T("forbidden"), headerLine, rows, closingLine);
    }

    private static Doc BuildForbiddenEntry(ForbiddenTransitionEntry e)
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
