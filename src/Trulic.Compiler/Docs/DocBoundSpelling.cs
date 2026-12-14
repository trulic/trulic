using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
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
    public static string Format(BoundNode node, ISet<AstNode>? redacted = null, AstSyntaxMap? map = null)
    {
        if (IsRedacted(node, redacted))
            return DocRedaction.Placeholder;
        var core = node is BoundExpr boundExpr ? HirBinder.Unwrap(boundExpr) : node;
        if (IsRedacted(core, redacted))
            return DocRedaction.Placeholder;
        if ((redacted is null || redacted.Count == 0) && TrySpellSyntax(core, map) is { } spelled)
            return spelled;
        return FormatCore(core, redacted, map);
    }

    public static string FormatTag(BoundTag tag, ISet<AstNode>? redacted = null, AstSyntaxMap? map = null)
    {
        if ((redacted is null || redacted.Count == 0) && TrySpellSyntax(tag, map) is { } spelled)
            return spelled;
        if (tag.Arguments.Length == 0)
            return "@" + tag.Name;
        var args = string.Join(", ", tag.Arguments.Select(a => Format(a, redacted, map)));
        return "@" + tag.Name + "(" + args + ")";
    }

    private static bool IsRedacted(BoundNode node, ISet<AstNode>? redacted) =>
        redacted is not null
        && !node.Synthesized
        && (redacted.Contains(node.Syntax)
            || (node is BoundExpr expr && redacted.Contains(HirBinder.Unwrap(expr).Syntax)));

    private static string? TrySpellSyntax(BoundNode node, AstSyntaxMap? map) =>
        map is not null
        && !node.Synthesized
        && map.NodeOf(node.Syntax) is { } syntax
        && !map.IsDesugared(node.Syntax)
        && SyntaxSpelling.Spells(syntax.Kind)
            ? SyntaxSpelling.Spell(syntax)
            : null;

    private static string FormatCore(BoundNode core, ISet<AstNode>? redacted, AstSyntaxMap? map) => core switch
    {
        BoundLiteral lit => lit.Kind switch
        {
            LiteralKind.String => "\"" + CSharpSpelling.EscapeStringLiteral(lit.Value) + "\"",
            LiteralKind.None => "None",
            _ => lit.Value,
        },
        BoundIt => "it",
        BoundReference { SelfObject: { } self } reference =>
            FormatMemberObject(self, redacted, map) + "." + reference.Name,
        BoundFieldReference { WrittenWithSelf: true, Name: "self" } => "self",
        BoundFieldReference { WrittenWithSelf: true } field => "self." + field.Name,
        BoundReference reference => reference.WrittenPath is { Count: > 0 } parts
            ? string.Join(".", parts)
            : reference.Name,
        BoundPath path => TrySpellSyntax(path, map) ?? string.Join(".", path.Parts),
        BoundBinary bin => FormatBinary(bin, redacted, map),
        BoundUnary un => FormatUnary(un, redacted, map),
        BoundRounded rounded => FormatRounded(rounded, redacted, map),
        BoundCall call => Format(call.Callee, redacted, map)
            + "(" + string.Join(", ", call.Arguments.Select(a => Format(a, redacted, map))) + ")",
        BoundMemberAccess member => FormatMemberObject(member.Object, redacted, map) + "." + member.Member,
        BoundIndex idx => Format(idx.Collection, redacted, map) + "[" + Format(idx.Index, redacted, map) + "]",
        BoundWith with => Format(with.Base, redacted, map)
            + " with { " + string.Join(", ", with.Updates.Select(u => Format(u, redacted, map))) + " }",
        BoundRecord record => FormatRecord(record, redacted, map),
        BoundMap mapExpr => FormatMap(mapExpr, redacted, map),
        BoundSome some => "Some(" + Format(some.Value, redacted, map) + ")",
        BoundNone => "None",
        BoundList list => "[" + string.Join(", ", list.Elements.Select(e => Format(e, redacted, map))) + "]",
        BoundLambda lambda => lambda.Parameter + " => " + Format(lambda.Body, redacted, map),
        BoundFieldInit fa => fa.Key is { } key
            ? Format(key, redacted, map) + ": " + Format(fa.Value, redacted, map)
            : string.Join(".", fa.Path) + ": " + Format(fa.Value, redacted, map),
        BoundIndexedFieldUpdate ifa => FormatIndexedFieldUpdate(ifa, redacted, map),
        BoundTag tag => FormatTag(tag, redacted, map),
        BoundTypeRef typeRef => typeRef.Spelling,
        BoundWildcardPattern => "_",
        BoundBinderPattern binder => binder.Name,
        BoundNonePattern => "None",
        BoundSomePattern some => IsNoPayloadSome(some, map)
            ? "Some"
            : "Some(" + Format(some.Value, redacted, map) + ")",
        BoundLiteralPattern lit => Format(lit.Value, redacted, map),
        BoundComparisonPattern cmp => Format(cmp.Subject, redacted, map) + " " + cmp.Operator + " "
            + FormatWithBinaryWrap(cmp.Operand, Precedence(cmp.Operator), isRightChild: true, redacted, map),
        BoundEnumPattern en => TrySpellSyntax(en, map)
            ?? (en.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : en.Member),
        BoundVariantPattern variant => variant.Head is null
            ? TrySpellSyntax(variant, map)
                ?? (variant.WrittenPath is { Count: > 0 } parts ? string.Join(".", parts) : variant.Variant)
            : Format(variant.Head, redacted, map)
                + "(" + string.Join(", ", variant.Payload.Select(p => Format(p, redacted, map))) + ")",
        BoundRecordPattern record => (record.Head is null ? "" : record.Head.Spelling + " ")
            + FormatRecordPatternFields(record, redacted, map),
        BoundRecordPatternField field => string.Join(".", field.Path) + ": " + Format(field.Pattern, redacted, map),
        BoundAsPattern asPattern => asPattern.Inner switch
        {
            BoundWildcardPattern => asPattern.Name,
            BoundVariantPattern { Head: { } head } v => Format(head, redacted, map) + " " + asPattern.Name
                + "(" + string.Join(", ", v.Payload.Select(p => Format(p, redacted, map))) + ")",
            BoundRecordPattern { Head: { } head } r => head.Spelling + " " + asPattern.Name + " "
                + FormatRecordPatternFields(r, redacted, map),
            _ => Format(asPattern.Inner, redacted, map) + " " + asPattern.Name,
        },
        BoundTypeCasePattern typeCase => typeCase.CaseType.Spelling,
        BoundValuePattern value => Format(value.Value, redacted, map),
        _ => "<" + core.FormName + ">",
    };

    private static bool IsNoPayloadSome(BoundSomePattern some, AstSyntaxMap? map) =>
        map is not null
        && !some.Synthesized
        && map.NodeOf(some.Syntax) is { } syntax
        && SyntaxView.Of(syntax) is SomePatternSyntax { NoPayload: true };

    private static string FormatRecordPatternFields(BoundRecordPattern record, ISet<AstNode>? redacted, AstSyntaxMap? map) =>
        record.Fields.Length == 0
            ? "{}"
            : "{ " + string.Join(", ", record.Fields.Select(f => Format(f, redacted, map))) + " }";

    private static string FormatMemberObject(BoundExpr obj, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        if (IsRedacted(obj, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(obj);
        if (IsRedacted(unwrapped, redacted))
            return DocRedaction.Placeholder;
        return unwrapped is BoundBinary or BoundUnary or BoundRounded or BoundWith or BoundLambda
            ? "(" + FormatCore(unwrapped, redacted, map) + ")"
            : Format(unwrapped, redacted, map);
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

    private static string FormatBinary(BoundBinary bin, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        var parentPrec = Precedence(bin.Operator);
        var leftText = FormatWithBinaryWrap(bin.Left, parentPrec, isRightChild: false, redacted, map);
        var rightText = FormatWithBinaryWrap(bin.Right, parentPrec, isRightChild: true, redacted, map);
        return leftText + " " + bin.Operator + " " + rightText;
    }

    private static string FormatWithBinaryWrap(
        BoundExpr child, int parentPrec, bool isRightChild, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        if (IsRedacted(child, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(child);
        if (IsRedacted(unwrapped, redacted))
            return DocRedaction.Placeholder;
        // A `rounded` term parses beside `+` and `-` only in parentheses (TRULIC1012).
        if (unwrapped is BoundRounded && parentPrec >= Precedence("+"))
            return "(" + FormatCore(unwrapped, redacted, map) + ")";
        if (unwrapped is not BoundBinary childBin)
            return Format(unwrapped, redacted, map);

        var childPrec = Precedence(childBin.Operator);
        var needsParens = isRightChild ? childPrec <= parentPrec : childPrec < parentPrec;
        var text = FormatBinary(childBin, redacted, map);
        return needsParens ? "(" + text + ")" : text;
    }

    private static string FormatRounded(BoundRounded rounded, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        var unwrapped = HirBinder.Unwrap(rounded.Operand);
        var redactedOperand = IsRedacted(rounded.Operand, redacted) || IsRedacted(unwrapped, redacted);
        var operand = redactedOperand ? DocRedaction.Placeholder : Format(unwrapped, redacted, map);
        if (!redactedOperand
            && (unwrapped is BoundBinary bin && Precedence(bin.Operator) < Precedence("*")
                || unwrapped is BoundRounded))
        {
            operand = "(" + operand + ")";
        }
        var target = rounded.Increment is null
            ? "to " + rounded.DecimalPlaces.ToString(CultureInfo.InvariantCulture)
            : "by " + Format(rounded.Increment, redacted, map);
        return operand + " rounded " + rounded.Mode + " " + target;
    }

    private static string FormatUnary(BoundUnary un, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        var unwrapped = HirBinder.Unwrap(un.Operand);
        var redactedOperand = IsRedacted(un.Operand, redacted) || IsRedacted(unwrapped, redacted);
        var inner = redactedOperand ? DocRedaction.Placeholder : Format(unwrapped, redacted, map);
        if (!redactedOperand && unwrapped is BoundBinary or BoundRounded or BoundUnary)
            inner = "(" + inner + ")";
        return un.Operator + inner;
    }

    private static string FormatRecord(BoundRecord record, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        var typeName = record.Bare || record.Written.Spelling.Length == 0 ? "" : record.Written.Spelling + " ";
        if (record.Fields.Length == 0)
            return typeName + "{}";
        var fields = string.Join(", ", record.Fields.Select(f => Format(f, redacted, map)));
        return typeName + "{ " + fields + " }";
    }

    private static string FormatMap(BoundMap mapExpr, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        var typeName = mapExpr.Written.Spelling.Length == 0 ? "" : mapExpr.Written.Spelling + " ";
        if (mapExpr.Entries.Length == 0)
            return typeName + "{}";
        var entries = string.Join(", ", mapExpr.Entries.Select(e => Format(e, redacted, map)));
        return typeName + "{ " + entries + " }";
    }

    private static string FormatIndexedFieldUpdate(BoundIndexedFieldUpdate ifa, ISet<AstNode>? redacted, AstSyntaxMap? map)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < ifa.Segments.Length; i++)
        {
            if (i > 0) sb.Append('.');
            var seg = ifa.Segments[i];
            sb.Append(seg.Field);
            if (seg.Index is not null)
                sb.Append('[').Append(Format(seg.Index, redacted, map)).Append(']');
        }
        sb.Append(": ").Append(Format(ifa.Value, redacted, map));
        return sb.ToString();
    }
}
