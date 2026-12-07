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

    private Doc BuildCheckClause(CheckClause c)
    {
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

    private static bool ContinuesTheLabel(AstNode condition)
    {
        var lexed = Lexer.Tokenize(Formatter.FormatExpression(condition));
        return lexed.Diagnostics.Count > 0
            || lexed.Tokens.Count == 0
            || Parser.StringContinuesAsCondition(lexed.Tokens[0]);
    }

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

    internal Doc BuildRowLine(VerifyAssertion a, bool function) =>
        BuildAssertion(a, function ? VerifyInputStyle.Function : VerifyInputStyle.Transition);

    private Doc BuildAssertion(VerifyAssertion a, VerifyInputStyle style)
    {
        Doc inputs;
        if (style == VerifyInputStyle.Function)
        {
            var items = a.Inputs.Select(Expr).ToList();
            var head = a.SubjectExplicit ? T("it(") : T("(");
            inputs = Doc.Concat(head, Doc.Join(T(", "), items), T(")"));
        }
        else
        {
            inputs = a.Inputs.Count > 0 ? Expr(a.Inputs[0]) : T("()");
            if (Trulic.Compiler.Analysis.TransitionFacts.FromStateOf(a) is { } from)
                inputs = Doc.Concat(inputs, T(" from "), Expr(from));
        }

        return Doc.Concat(inputs, T(" "), BuildExpectation(a.Expected));
    }

    private Doc BuildPatternItem(VerifyPatternItem item)
    {
        if (item.Field is not null)
            return BuildFieldAssignment(item.Field);

        if (item.BoundPath is not null
            && ComparisonPatterns.FieldExpectationEntries(item.Predicate!, item.BoundPath) is { } entries)
        {
            return Doc.Concat(T(string.Join(".", item.BoundPath) + ": "), FieldRelative(entries));
        }

        if (item is { ColonBound: true, BoundPath: null }
            && ComparisonPatterns.AsNestedExpectation(item.Predicate!) is { } nested)
        {
            return BuildNestedExpectation(nested);
        }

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

        if (entry.Expectation is [{ Connector: "", Comparison: { Operator: "==" } only }])
            return Doc.Concat(name, Expr(only.Operand));

        return Doc.Concat(name, FieldRelative(entry.Expectation));
    }

    private Doc FieldRelative(IReadOnlyList<ComparisonPatterns.FieldExpectationEntry> entries)
    {
        var parts = new List<Doc>();
        foreach (var entry in entries)
        {
            if (parts.Count > 0)
                parts.Add(T(" " + entry.Connector + " "));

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
        return BracedMembers(header, t.Location.Line, members, t.End?.Line ?? t.Location.Line);
    }

    private Doc BuildTransitionEntry(TransitionEntry e)
    {
        var header = e.HeadPattern is { } head ? BuildPattern(head)
            : e.Binding is { } binding ? T(e.Name + " " + binding)
            : e.Params.Count == 0 ? T(e.Name)
            : Doc.Concat(T(e.Name), ParamList(e.Params));
        if (e.StatedRationale is { } rationale)
            header = Doc.Concat(header, T(" because " + Quote(rationale)));
        var endLine = e.End?.Line ?? e.Location.Line;
        Doc body;
        if (e.Clauses is { } clauses)
        {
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

    private static string SourceList(IReadOnlyList<string> sources, bool fromInit)
    {
        var names = fromInit ? sources.Prepend("init").ToList() : sources.ToList();
        return names.Count == 1 ? names[0] : "[" + string.Join(", ", names) + "]";
    }
}
