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
        Because,
        Rejects,
        Capabilities,
        Fulfills,
        Check,
        Verify,
        Forall,
    }

    // -------------------------------------------------------------------------
    // Functions
    // -------------------------------------------------------------------------

    private Doc BuildFunction(FunctionDecl f)
    {
        var prefix = PrivatePrefix(f.Visibility) + f.Kind switch
        {
            FunctionKind.Pure => "pure ",
            FunctionKind.Contextual => "contextual ",
            _ => f.Visibility == Visibility.Public ? "public extern " : "extern ",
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

        if (f.Because is not null)
            AddSpec(f.BecauseClauseLocation?.Line ?? f.Location.Line, FunctionSpecCategory.Because,
                f.BecauseClauseLocation?.Line ?? f.Location.Line, true,
                () => T("because " + Quote(f.Because)));
        if (f.Rejects is not null)
            AddSpec(f.RejectsClauseLocation?.Line ?? f.Rejects.Location.Line, FunctionSpecCategory.Rejects,
                f.RejectsClauseLocation?.Line ?? f.Rejects.Location.Line, true,
                () => T("rejects " + string.Join(" | ", new[] { f.Rejects }.Concat(f.MoreRejects).Select(TypeRefText))));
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
        foreach (var p in f.ForallBlocks)
            AddSpec(p.Location.Line, FunctionSpecCategory.Forall, p.Location.Line, true,
                () => BuildForall(p, VerifyInputStyle.Function));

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

    /// <summary>A verify row as its block prints it: a function's row, or,
    /// with <paramref name="function"/> false, a transition's.</summary>
    internal Doc BuildRowLine(VerifyAssertion a, bool function) =>
        BuildAssertion(a, function ? VerifyInputStyle.Function : VerifyInputStyle.Transition);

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
            // Transition (a call) and fact-row (an event list) inputs render
            // as a single self-delimiting expression; a row of facts that
            // names its starting state follows the list with `from State`.
            inputs = a.Inputs.Count > 0 ? Expr(a.Inputs[0]) : T("()");
            if (Trulic.Compiler.Analysis.TransitionFacts.FromStateOf(a) is { } from)
                inputs = Doc.Concat(inputs, T(" from "), Expr(from));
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

        return Doc.Concat(T(CodeGen.VerifyExpectationFormatter.Keyword(e) + " "), Expr(e.EqualityValue!));
    }

    // -------------------------------------------------------------------------
    // Forall
    // -------------------------------------------------------------------------

    private Doc BuildForall(ForallBlock block, VerifyInputStyle style) =>
        BuildForall(block.Name, block.Bindings, block.Where, block.Assertions, block.Fulfills,
            block.OpeningBraceLocation?.Line ?? block.Location.Line, block.End?.Line ?? block.Location.Line, style);

    private Doc BuildForall(
        string name,
        IReadOnlyList<ForallBinding> bindings,
        AstNode? where,
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyList<string> fulfills,
        int headerLine,
        int closingLine,
        VerifyInputStyle style)
    {
        var sb = new StringBuilder("verify " + Quote(name) + " ");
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
                () => BuildAssertion(a, style)))
            .ToList();
        return BracedMembers(header, headerLine, rows, closingLine);
    }

    // -------------------------------------------------------------------------
    // Transitions
    // -------------------------------------------------------------------------

    private Doc BuildTransitions(TransitionsBlock t)
    {
        var header = T(t.TargetField is null ? "transitions" : "transitions on " + t.TargetField);

        var members = new List<MemberItem>();
        if (t.Capabilities.Count > 0)
            members.Add(new MemberItem(t.Location.Line, t.Location.Line,
                () => T("using [" + string.Join(", ", t.Capabilities) + "]")));
        if (t.InitState is { } init)
        {
            var initLine = t.InitLocation?.Line ?? t.Location.Line;
            members.Add(new MemberItem(initLine, initLine, () => T("init " + init)));
        }
        if (t.InitRecord is { } record)
        {
            var initLine = t.InitLocation?.Line ?? t.Location.Line;
            members.Add(new MemberItem(initLine, initLine,
                () => Doc.Concat(T("init "), BraceFields(record.Select(BuildFieldAssignment).ToList(), forceBreak: false))));
        }
        foreach (var e in t.Entries)
            members.Add(new MemberItem(e.Doc?.Location.Line ?? e.Location.Line, e.Location.Line,
                () => BuildTransitionEntry(e)));
        foreach (var group in t.Handles)
            members.Add(new MemberItem(group.Location.Line, group.Location.Line, () => BuildHandlesGroup(group)));
        // A legacy block of retired claims prints as one `never` line per
        // claim (#744); a claim inside it sits on its own line, so each is a
        // member of the block rather than of the retired header. The header
        // goes away, so a comment after the retired header's `{` moves to the end of the
        // block's first claim. A one-line claim keeps its own comment: the
        // member takes it from the claim's line.
        var takenHeaders = new HashSet<int>();
        foreach (var claim in t.Never)
        {
            var headerComment = claim.HeaderLocation is { } legacyHeader
                && legacyHeader.Line != claim.Location.Line
                && takenHeaders.Add(legacyHeader.Line)
                    ? _trivia.TakeTrailing(legacyHeader.Line)
                    : null;
            members.Add(new MemberItem(claim.Location.Line, claim.Location.Line,
                () => headerComment is null
                    ? BuildNeverClaim(claim)
                    : Doc.Concat(BuildNeverClaim(claim), T("  "), headerComment)));
        }
        foreach (var v in t.VerifyBlocks)
            members.Add(new MemberItem(v.Doc?.Location.Line ?? v.Location.Line, v.Location.Line,
                () => BuildVerifyBlock(v, VerifyInputStyle.Transition)));
        foreach (var p in t.ForallBlocks)
            members.Add(new MemberItem(p.Location.Line, p.Location.Line,
                () => BuildForall(p, VerifyInputStyle.Transition)));
        members.Sort((a, b) => a.TopLine.CompareTo(b.TopLine));
        // Blank lines are the author's (#744): one-line transitions read as a
        // table, so the printer keeps the source's grouping rather than
        // separating every member.
        return BracedMembers(header, t.Location.Line, members, t.End?.Line ?? t.Location.Line);
    }

    /// <summary>
    /// A transition with one arrow prints on one line,
    /// <c>Name(params): From =&gt; To</c>, its clauses indented below; one with
    /// several arrows prints as a block (#744). A parameterless transition
    /// prints no parentheses. A one-arrow block that holds a comment keeps the
    /// block, so the comment keeps its line.
    /// </summary>
    private Doc BuildTransitionEntry(TransitionEntry e)
    {
        // A fact's head is a pattern (#744, #1241 D16), printed as a
        // `match` arm's is.
        var header = e.HeadPattern is { } head ? BuildPattern(head)
            : e.Binding is { } binding ? T(e.Name + " " + binding)
            : e.Params.Count == 0 ? T(e.Name)
            : Doc.Concat(T(e.Name), ParamList(e.Params));
        // The header's `because` (#744) opens a block, so such a transition
        // keeps its block even with one arrow.
        if (e.StatedRationale is { } rationale)
            header = Doc.Concat(header, T(" because " + Quote(rationale)));
        var endLine = e.End?.Line ?? e.Location.Line;
        Doc body;
        if (e.Clauses is { } clauses)
        {
            // A clauses-only transition (#744, Q5): the header, then its
            // clauses indented below it.
            var extras = ClauseDocs(clauses.Checks, clauses.WithUpdates, clauses.WithTrailingComma, clauses.Fulfills);
            body = extras.Count == 0
                ? header
                : Doc.Concat(header, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, extras))));
        }
        else if (e.Arrows.Count == 1 && e.OtherwiseRejects is null && e.StatedRationale is null
            && (endLine == e.Location.Line || !_trivia.HasCommentBetween(e.Location.Line, endLine)))
        {
            body = Doc.Concat(header, T(": "), BuildTransitionArrow(e.Arrows[0]));
        }
        else
        {
            var arrows = e.Arrows
                .Select(a => new MemberItem(a.Location.Line, a.Location.Line, () => BuildTransitionArrow(a)))
                .ToList();
            if (e.OtherwiseRejects is { } otherwise)
                arrows.Add(new MemberItem(otherwise.Location.Line, otherwise.Location.Line,
                    () => Doc.Concat(T("otherwise rejects "), Expr(otherwise))));
            body = BracedMembers(header, e.OpeningBraceLocation?.Line ?? e.Location.Line, arrows, endLine);
        }
        return WithDocAndTags(e.Doc, System.Array.Empty<TagApplication>(), body);
    }

    /// <summary>A group of facts (#744): its union's name and one fact per
    /// member. Its error union is the one its facts' checks name, so the
    /// head writes none.</summary>
    private Doc BuildHandlesGroup(HandlesGroup group)
    {
        var header = T(TypeRefText(group.Union));
        var facts = group.Facts
            .Select(f => new MemberItem(f.Doc?.Location.Line ?? f.Location.Line, f.Location.Line, () => BuildTransitionEntry(f)))
            .ToList();
        return BracedMembers(header, group.Location.Line, facts, group.End?.Line ?? group.Location.Line);
    }

    private Doc BuildTransitionArrow(TransitionArrow arrow)
    {
        var source = arrow.FromAny ? T("_") : SourceDoc(arrow);
        // `=> with { … }` (#744): the updates stand where the target would.
        var head = arrow.TargetOmitted
            ? Doc.Concat(source, T(" => with "),
                BraceFields(arrow.WithUpdates.Select(BuildFieldAssignment).ToList(), arrow.WithTrailingComma))
            : Doc.Concat(
                source, T(" => "),
                arrow.TargetVariant is { } target ? Expr(target) : T("unchanged"));
        if (arrow.Guard is { } guard)
            head = Doc.Concat(head, T(" when "), Expr(guard));

        var extras = ClauseDocs(arrow.Checks, arrow.TargetOmitted ? [] : arrow.WithUpdates, arrow.WithTrailingComma, arrow.Fulfills);
        // The arrow's own `because` (#744) is its first clause: one after a
        // `check` would be that check's.
        if (arrow.StatedRationale is { } rationale)
            extras.Insert(0, T("because " + Quote(rationale)));
        if (extras.Count == 0)
            return head;
        return Doc.Concat(head, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, extras))));
    }

    private List<Doc> ClauseDocs(
        IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldAssignment> withUpdates, bool withTrailingComma,
        IReadOnlyList<string> fulfills)
    {
        var extras = new List<Doc>();
        foreach (var c in checks)
            extras.Add(BuildCheckClause(c));
        if (withUpdates.Count > 0)
        {
            var updates = withUpdates.Select(BuildFieldAssignment).ToList();
            extras.Add(Doc.Concat(T("with "), BraceFields(updates, withTrailingComma)));
        }
        if (fulfills.Count > 0)
            extras.Add(FulfillsClause(fulfills));
        return extras;
    }

    private static Doc BuildNeverClaim(NeverTransitionEntry e)
    {
        var doc = T((e.Ever ? "never ever " : "never ")
            + SourceList(e.SourceVariants, e.FromInit) + " => " + e.TargetVariant);
        if (e.Because is not null)
            return Doc.Concat(doc, T(" because " + Quote(e.Because)));
        return doc;
    }

    /// <summary>An arrow's sources as written: a source that binds is a
    /// pattern (#744, #1241 D16), printed as a <c>match</c> arm's is.</summary>
    private Doc SourceDoc(TransitionArrow arrow)
    {
        if (arrow.SourcePatterns is not { } written)
            return T(SourceList(arrow.SourceVariants, arrow.FromInit));
        var parts = written.Select(BuildPattern).ToList();
        if (arrow.FromInit)
            parts.Insert(0, T("init"));
        return parts.Count == 1
            ? parts[0]
            : Doc.Concat(T("["), Doc.Join(T(", "), parts), T("]"));
    }

    /// <summary>A source list as written: one name bare, several bracketed,
    /// <c>init</c> first when the entry is a source.</summary>
    private static string SourceList(IReadOnlyList<string> sources, bool fromInit)
    {
        var names = fromInit ? sources.Prepend("init").ToList() : sources.ToList();
        return names.Count == 1 ? names[0] : "[" + string.Join(", ", names) + "]";
    }
}
