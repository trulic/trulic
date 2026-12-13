using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Formatting;

/// <summary>Builds the <see cref="Doc"/> of an Ast fragment: an expression, a pattern, a block, a match arm,
/// a table row, or a verify row. Code that writes new source text builds such nodes, so they have no
/// trivia: this builder writes no comments. <see cref="TreeDocBuilder"/> formats a whole module.</summary>
internal sealed partial class AstFragmentDocBuilder
{
    public Doc BuildExpr(AstNode expr) => Expr(expr);

    public Doc BuildArmLine(MatchArm arm)
    {
        var guard = arm.Guard is null ? Doc.Nil : Doc.Concat(T(" when "), Expr(arm.Guard));
        var body = arm.Body is Block ? T(" { … }") : Doc.Concat(T(" "), BuildStatement(arm.Body, semicolon: false));
        return Doc.Concat(BuildPattern(arm.Pattern), guard, T(" =>"), body);
    }

    public Doc BuildPatternDoc(AstNode pattern) => BuildPattern(pattern);

    public Doc BuildBlockDoc(Block block) => BuildBlock(block);

    public Doc BuildArmBodyDoc(AstNode body) => body is Block block ? BuildBlock(block) : BuildStatement(body, semicolon: false);

    private static Doc T(string s) => Doc.Text(s);

    private static Doc BracedMembers(Doc header, List<Doc> members, bool spaceBeforeBrace = true)
    {
        if (members.Count == 0)
            return Doc.Concat(header, T(spaceBeforeBrace ? " { }" : "{ }"));
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, members)));
        return Doc.Concat(header, T(spaceBeforeBrace ? " {" : "{"), body, Doc.Hardline, T("}"));
    }

    private enum VerifyInputStyle { Function, Transition }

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

        return Doc.Concat(T(Syntax.VerifyExpectationFormatter.Keyword(e) + " "), Expr(e.EqualityValue!));
    }

    internal static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
