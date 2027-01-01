using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Docs;

/// <summary>One-line canonical spelling of a bound expression, pattern or tag for generated documentation,
/// with redacted subtrees replaced by <see cref="DocRedaction.Placeholder"/>. Uses <see cref="SyntaxSpelling"/>
/// on the lossless CST when available and unredacted, and spells directly from HIR otherwise.</summary>
internal static class DocBoundSpelling
{
    public static string Format(BoundNode node, ISet<SyntaxNode>? redacted = null)
    {
        if (IsRedacted(node, redacted))
            return DocRedaction.Placeholder;
        var core = node is BoundExpr boundExpr ? HirBinder.Unwrap(boundExpr) : node;
        if (IsRedacted(core, redacted))
            return DocRedaction.Placeholder;
        if ((redacted is null || redacted.Count == 0) && TrySpellSyntax(core) is { } spelled)
            return spelled;
        return FormatCore(core, redacted);
    }

    public static string FormatTag(BoundTag tag, ISet<SyntaxNode>? redacted = null)
    {
        if ((redacted is null || redacted.Count == 0) && TrySpellSyntax(tag) is { } spelled)
            return spelled;
        if (tag.Arguments.Length == 0)
            return "@" + tag.Name;
        var args = string.Join(", ", tag.Arguments.Select(a => Format(a, redacted)));
        return "@" + tag.Name + "(" + args + ")";
    }

    private static bool IsRedacted(BoundNode node, ISet<SyntaxNode>? redacted) =>
        redacted is not null
        && !node.Synthesized
        && (redacted.Contains(node.Syntax)
            || (node is BoundExpr expr && redacted.Contains(HirBinder.Unwrap(expr).Syntax)));

    private static string? TrySpellSyntax(BoundNode node) =>
        !node.Synthesized
        && !ReferenceEquals(node.Syntax, Synthesis.NoSyntax)
        && SyntaxSpelling.Spells(node.Syntax.Kind)
            ? SyntaxSpelling.Spell(node.Syntax)
            : null;

    private static string FormatCore(BoundNode core, ISet<SyntaxNode>? redacted) => core switch
    {
        BoundLiteral lit => lit.Kind switch
        {
            LiteralKind.String => "\"" + CSharpSpelling.EscapeStringLiteral(lit.Value) + "\"",
            LiteralKind.None => "None",
            _ => lit.Value,
        },
        BoundIt => "it",
        BoundReference { SelfObject: { } self } reference =>
            FormatMemberObject(self, redacted) + "." + reference.Name,
        BoundFieldReference { WrittenWithSelf: true, Name: "self" } => "self",
        BoundFieldReference { WrittenWithSelf: true } field => "self." + field.Name,
        BoundReference reference => reference.WrittenPath is { Count: > 0 } parts
            ? string.Join(".", parts)
            : reference.Name,
        BoundPath path => TrySpellSyntax(path) ?? string.Join(".", path.Parts),
        BoundBinary bin => FormatBinary(bin, redacted),
        BoundUnary un => FormatUnary(un, redacted),
        BoundRounded rounded => FormatRounded(rounded, redacted),
        BoundCall call => Format(call.Callee, redacted)
            + "(" + string.Join(", ", call.WrittenArguments.Where(a => a.Syntax.Kind != SyntaxKind.HistoryState).Select(a => Format(a, redacted))) + ")",
        BoundMemberAccess member => FormatMemberObject(member.Object, redacted) + "." + member.Member,
        BoundIndex idx => FormatMemberObject(idx.Collection, redacted) + "[" + Format(idx.Index, redacted) + "]",
        BoundWith with => FormatWithBase(with.Base, redacted)
            + " with { " + string.Join(", ", with.Updates.Select(u => Format(u, redacted))) + " }",
        BoundConditional cond => FormatConditional(cond, redacted),
        BoundRecord record => FormatRecord(record, redacted),
        BoundMap mapExpr => FormatMap(mapExpr, redacted),
        BoundSome some => "Some(" + Format(some.Value, redacted) + ")",
        BoundNone => "None",
        BoundSet set => set.Written.Spelling + " { " + string.Join(", ", set.Elements.Select(e => Format(e, redacted))) + " }",
        BoundList list => "[" + string.Join(", ", list.Elements.Select(e => Format(e, redacted))) + "]",
        BoundLambda lambda => SyntaxSpelling.LambdaHead([.. lambda.ParameterNames]) + " => "
            + (lambda.HasBlockBody ? "{ … }" : Format(lambda.Body, redacted)),
        BoundFieldInit fa => fa.Key is { } key
            ? Format(key, redacted) + ": " + Format(fa.Value, redacted)
            : string.Join(".", fa.Path) + ": " + Format(fa.Value, redacted),
        BoundIndexedFieldUpdate ifa => FormatIndexedFieldUpdate(ifa, redacted),
        BoundTag tag => FormatTag(tag, redacted),
        BoundTypeRef typeRef => typeRef.Spelling,
        BoundWildcardPattern => "_",
        BoundBinderPattern binder => binder.Name,
        BoundNonePattern => "None",
        BoundSomePattern some => IsNoPayloadSome(some)
            ? "Some"
            : "Some(" + Format(some.Value, redacted) + ")",
        BoundLiteralPattern lit => Format(lit.Value, redacted),
        BoundComparisonPattern cmp => Format(cmp.Subject, redacted) + " " + cmp.Operator + " "
            + FormatWithBinaryWrap(cmp.Operand, Precedence(cmp.Operator), isRightChild: true, redacted),
        BoundEnumPattern en => TrySpellSyntax(en)
            ?? (en.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : en.Member),
        BoundVariantPattern variant => variant.Head is null
            ? TrySpellSyntax(variant)
                ?? (variant.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : variant.Variant)
            : Format(variant.Head, redacted)
                + "(" + string.Join(", ", variant.Payload.Select(p => Format(p, redacted))) + ")",
        BoundRecordPattern record => (record.Head is null ? "" : record.Head.Spelling + " ")
            + FormatRecordPatternFields(record, redacted),
        BoundRecordPatternField field => string.Join(".", field.Path) + ": " + Format(field.Pattern, redacted),
        BoundAsPattern asPattern => asPattern.Inner switch
        {
            BoundWildcardPattern => asPattern.Name,
            BoundVariantPattern { Head: { } head } v => Format(head, redacted) + " " + asPattern.Name
                + "(" + string.Join(", ", v.Payload.Select(p => Format(p, redacted))) + ")",
            BoundRecordPattern { Head: { } head } r => head.Spelling + " " + asPattern.Name + " "
                + FormatRecordPatternFields(r, redacted),
            _ => Format(asPattern.Inner, redacted) + " " + asPattern.Name,
        },
        BoundTypeCasePattern typeCase => typeCase.CaseType.Spelling,
        BoundValuePattern value => Format(value.Value, redacted),
        _ => "<" + core.FormName + ">",
    };

    private static bool IsNoPayloadSome(BoundSomePattern some) =>
        !some.Synthesized
        && some.View is SomePatternSyntax { NoPayload: true };

    private static string FormatRecordPatternFields(BoundRecordPattern record, ISet<SyntaxNode>? redacted) =>
        record.Fields.Length == 0
            ? "{}"
            : "{ " + string.Join(", ", record.Fields.Select(f => Format(f, redacted))) + " }";

    private static string FormatMemberObject(BoundExpr obj, ISet<SyntaxNode>? redacted)
    {
        if (IsRedacted(obj, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(obj);
        if (IsRedacted(unwrapped, redacted))
            return DocRedaction.Placeholder;
        return unwrapped is BoundBinary or BoundUnary or BoundRounded or BoundWith or BoundLambda
            or BoundConditional { View: TernaryExpressionSyntax }
            ? "(" + FormatCore(unwrapped, redacted) + ")"
            : Format(unwrapped, redacted);
    }

    private static string FormatWithBase(BoundExpr baseExpr, ISet<SyntaxNode>? redacted)
    {
        if (IsRedacted(baseExpr, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(baseExpr);
        if (IsRedacted(unwrapped, redacted))
            return DocRedaction.Placeholder;
        return unwrapped is BoundLambda or BoundConditional { View: TernaryExpressionSyntax }
            ? "(" + FormatCore(unwrapped, redacted) + ")"
            : Format(unwrapped, redacted);
    }

    private static string FormatConditional(BoundConditional cond, ISet<SyntaxNode>? redacted)
    {
        return FormatTernaryPart(cond.Condition, redacted) + " ? "
                + FormatTernaryPart(cond.Then, redacted) + " : "
                + FormatTernaryPart(cond.Else, redacted);
    }

    private static string FormatTernaryPart(BoundExpr part, ISet<SyntaxNode>? redacted)
    {
        if (IsRedacted(part, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(part);
        if (IsRedacted(unwrapped, redacted))
            return DocRedaction.Placeholder;
        return unwrapped is BoundConditional { View: TernaryExpressionSyntax } or BoundRounded or BoundLambda
            ? "(" + FormatCore(unwrapped, redacted) + ")"
            : Format(unwrapped, redacted);
    }

    private static int Precedence(string op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        "*" or "/" or "%" => 6,
        _ => 0,
    };

    private static string FormatBinary(BoundBinary bin, ISet<SyntaxNode>? redacted)
    {
        var parentPrec = Precedence(bin.Operator);
        var leftText = FormatWithBinaryWrap(bin.Left, parentPrec, isRightChild: false, redacted);
        var rightText = FormatWithBinaryWrap(bin.Right, parentPrec, isRightChild: true, redacted);
        return leftText + " " + bin.Operator + " " + rightText;
    }

    private static string FormatWithBinaryWrap(
        BoundExpr child, int parentPrec, bool isRightChild, ISet<SyntaxNode>? redacted)
    {
        if (IsRedacted(child, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(child);
        if (IsRedacted(unwrapped, redacted))
            return DocRedaction.Placeholder;
        // A `rounded` term parses beside `+` and `-` only in parentheses (TRULIC1012).
        if (unwrapped is BoundRounded && parentPrec >= Precedence("+"))
            return "(" + FormatCore(unwrapped, redacted) + ")";
        if (unwrapped is BoundConditional { View: TernaryExpressionSyntax } or BoundWith or BoundLambda)
            return "(" + FormatCore(unwrapped, redacted) + ")";
        if (unwrapped is not BoundBinary childBin)
            return Format(unwrapped, redacted);

        var childPrec = Precedence(childBin.Operator);
        var needsParens = isRightChild ? childPrec <= parentPrec : childPrec < parentPrec;
        var text = FormatBinary(childBin, redacted);
        return needsParens ? "(" + text + ")" : text;
    }

    private static string FormatRounded(BoundRounded rounded, ISet<SyntaxNode>? redacted)
    {
        var unwrapped = HirBinder.Unwrap(rounded.Operand);
        var redactedOperand = IsRedacted(rounded.Operand, redacted) || IsRedacted(unwrapped, redacted);
        var operand = redactedOperand ? DocRedaction.Placeholder : Format(unwrapped, redacted);
        if (!redactedOperand
            && (unwrapped is BoundBinary bin && Precedence(bin.Operator) < Precedence("*")
                || unwrapped is BoundRounded or BoundWith or BoundLambda
                || unwrapped is BoundConditional { View: TernaryExpressionSyntax }))
        {
            operand = "(" + operand + ")";
        }
        var target = rounded.Increment is null
            ? "to " + rounded.DecimalPlaces.ToString(CultureInfo.InvariantCulture)
            : "by " + Format(rounded.Increment, redacted);
        return operand + " rounded " + rounded.Mode + " " + target;
    }

    private static string FormatUnary(BoundUnary un, ISet<SyntaxNode>? redacted)
    {
        var unwrapped = HirBinder.Unwrap(un.Operand);
        var redactedOperand = IsRedacted(un.Operand, redacted) || IsRedacted(unwrapped, redacted);
        var inner = redactedOperand ? DocRedaction.Placeholder : Format(unwrapped, redacted);
        if (!redactedOperand && (unwrapped is BoundBinary or BoundRounded or BoundUnary or BoundWith or BoundLambda
            || unwrapped is BoundConditional { View: TernaryExpressionSyntax }))
            inner = "(" + inner + ")";
        return un.Operator + inner;
    }

    private static string FormatRecord(BoundRecord record, ISet<SyntaxNode>? redacted)
    {
        var typeName = record.Bare || record.Written.Spelling.Length == 0 ? "" : record.Written.Spelling + " ";
        if (record.Fields.Length == 0 && record.Items.Length == 0)
            return typeName + "{}";
        var entries = record.Fields.Select(field => (Node: (BoundNode)field, Text: Format(field, redacted)))
            .Concat(record.Items.Select(item => (Node: (BoundNode)item, Text: FormatItem(item, redacted))))
            .OrderBy(entry => entry.Node.Location.Line)
            .ThenBy(entry => entry.Node.Location.Column);
        return typeName + "{ " + string.Join(", ", entries.Select(entry => entry.Text)) + " }";
    }

    /// <summary>An <c>is { … }</c> item of an expected payload. A predicate that reads a hidden value is hidden whole,
    /// after the field it tests.</summary>
    private static string FormatItem(BoundExpectationItem item, ISet<SyntaxNode>? redacted)
    {
        if (item.Field is { } field)
            return Format(field, redacted);
        var path = item.WrittenSyntax?.Path is { Count: > 0 } written ? string.Join(".", written) + ": " : "";
        if (item.Predicate is not { } predicate)
            return path + DocRedaction.Placeholder;
        if (redacted is not null && HirWalk.DescendantsAndSelf(predicate).Any(node => IsRedacted(node, redacted)))
            return path + DocRedaction.Placeholder;
        return TrySpellSyntax(item) ?? path + Format(predicate, redacted);
    }

    private static string FormatMap(BoundMap mapExpr, ISet<SyntaxNode>? redacted)
    {
        var typeName = mapExpr.Written.Spelling.Length == 0 ? "" : mapExpr.Written.Spelling + " ";
        if (mapExpr.Entries.Length == 0)
            return typeName + "{}";
        var entries = string.Join(", ", mapExpr.Entries.Select(e => Format(e, redacted)));
        return typeName + "{ " + entries + " }";
    }

    private static string FormatIndexedFieldUpdate(BoundIndexedFieldUpdate ifa, ISet<SyntaxNode>? redacted)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < ifa.Segments.Length; i++)
        {
            if (i > 0) sb.Append('.');
            var seg = ifa.Segments[i];
            sb.Append(seg.Field);
            if (seg.Index is not null)
                sb.Append('[').Append(Format(seg.Index, redacted)).Append(']');
        }
        sb.Append(": ").Append(Format(ifa.Value, redacted));
        return sb.ToString();
    }
}
