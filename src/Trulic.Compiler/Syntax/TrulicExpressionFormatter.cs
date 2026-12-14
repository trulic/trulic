using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Syntax;

internal static class TrulicExpressionFormatter
{
    public static string Format(AstNode? node, ISet<AstNode>? redacted = null)
    {
        if (node is null) return "";
        if (redacted is not null && redacted.Contains(node)) return DocRedaction.Placeholder;
        return node switch
        {
            LiteralExpr lit => FormatLiteral(lit),
            IdentifierExpr id => id.Name,
            ItExpr => "it",
            QualifiedIdentifierExpr qid => qid.Spelling(),
            BinaryExpr bin => FormatBinary(bin, redacted),
            UnaryExpr un => FormatUnary(un, redacted),
            RoundedExpr rounded => FormatRounded(rounded, redacted),
            CallExpr call => FormatCall(call, redacted),
            MemberAccessExpr ma => $"{FormatMemberObject(ma.Object, redacted)}.{ma.MemberName}",
            IndexExpr idx => $"{Format(idx.Collection, redacted)}[{Format(idx.Index, redacted)}]",
            WithExpr with => FormatWith(with, redacted),
            ConstructExpr ctor => FormatConstruct(ctor, redacted),
            SomeExpr { NoPayload: true } => "Some",
            SomeExpr some => $"Some({Format(some.Value, redacted)})",
            BindingPattern { Case: IdentifierExpr { Name: "_" } } binding => binding.Name.Name,
            BindingPattern { Case: CallExpr call } binding =>
                $"{Format(call.Target, redacted)} {binding.Name.Name}({string.Join(", ", call.Arguments.Select(a => Format(a, redacted)))})",
            BindingPattern { Case: ConstructExpr { Bare: false } construct } binding =>
                $"{construct.Type.Format()} {binding.Name.Name} {FormatConstructFields(construct, redacted)}",
            BindingPattern binding => $"{Format(binding.Case, redacted)} {binding.Name.Name}",
            TypeCasePattern typeCase => typeCase.Type.Format(),
            LambdaExpr lambda => $"{lambda.Parameter} => {Format(lambda.Body, redacted)}",
            NoneExpr => "None",
            ListExpr list => $"[{string.Join(", ", list.Elements.Select(e => Format(e, redacted)))}]",
            FieldAssignment fa => fa.Key is { } key
                ? $"{Format(key, redacted)}: {Format(fa.Value, redacted)}"
                : $"{string.Join(".", fa.Path)}: {Format(fa.Value, redacted)}",
            IndexedFieldAssignment ifa => FormatIndexedFieldAssignment(ifa, redacted),
            _ => $"<{node.GetType().Name}>",
        };
    }

    private static string FormatMemberObject(AstNode obj, ISet<AstNode>? redacted)
    {
        if (redacted is not null && redacted.Contains(obj))
            return DocRedaction.Placeholder;
        return obj switch
        {
            BinaryExpr or UnaryExpr or RoundedExpr or WithExpr or LambdaExpr => $"({Format(obj, redacted)})",
            _ => Format(obj, redacted),
        };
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

    private static string FormatBinary(BinaryExpr bin, ISet<AstNode>? redacted)
    {
        var parentPrec = Precedence(bin.Operator);
        var leftText = FormatWithBinaryWrap(bin.Left, parentPrec, isRightChild: false, redacted);
        var rightText = FormatWithBinaryWrap(bin.Right, parentPrec, isRightChild: true, redacted);
        return $"{leftText} {bin.Operator} {rightText}";
    }

    private static string FormatWithBinaryWrap(AstNode child, int parentPrec, bool isRightChild, ISet<AstNode>? redacted)
    {
        if (redacted is not null && redacted.Contains(child))
            return DocRedaction.Placeholder;
        // A `rounded` term parses beside `+` and `-` only in parentheses (TRULIC1012).
        if (child is RoundedExpr && parentPrec >= Precedence("+"))
            return $"({Format(child, redacted)})";
        if (child is not BinaryExpr childBin)
            return Format(child, redacted);

        var childPrec = Precedence(childBin.Operator);
        var needsParens = isRightChild ? childPrec <= parentPrec : childPrec < parentPrec;
        var text = FormatBinary(childBin, redacted);
        return needsParens ? $"({text})" : text;
    }

    private static string FormatRounded(RoundedExpr rounded, ISet<AstNode>? redacted)
    {
        var operand = Format(rounded.Operand, redacted);
        if ((redacted is null || !redacted.Contains(rounded.Operand))
            && (rounded.Operand is BinaryExpr bin && Precedence(bin.Operator) < Precedence("*")
                || rounded.Operand is RoundedExpr))
        {
            operand = $"({operand})";
        }
        var target = rounded.Increment is null
            ? $"to {rounded.DecimalPlaces}"
            : $"by {Format(rounded.Increment, redacted)}";
        return $"{operand} rounded {rounded.RoundingMode} {target}";
    }

    private static string FormatUnary(UnaryExpr un, ISet<AstNode>? redacted)
    {
        var inner = Format(un.Operand, redacted);
        if ((redacted is null || !redacted.Contains(un.Operand))
            && un.Operand is BinaryExpr or RoundedExpr or UnaryExpr)
            inner = $"({inner})";
        return $"{un.Operator}{inner}";
    }

    private static string FormatLiteral(LiteralExpr lit) => lit.Kind switch
    {
        LiteralKind.String => $"\"{CSharpSpelling.EscapeStringLiteral(lit.RawValue)}\"",
        LiteralKind.None => "None",
        // Integer, Decimal, Boolean, HexByte render as their raw source form.
        _ => lit.RawValue,
    };

    private static string FormatCall(CallExpr call, ISet<AstNode>? redacted)
    {
        var target = Format(call.Target, redacted);
        var args = string.Join(", ", call.Arguments.Select(a => Format(a, redacted)));
        return $"{target}({args})";
    }

    private static string FormatWith(WithExpr with, ISet<AstNode>? redacted)
    {
        var baseText = Format(with.Base, redacted);
        var assignments = string.Join(", ", with.Assignments.Select(a => Format(a, redacted)));
        return $"{baseText} with {{ {assignments} }}";
    }

    private static string FormatConstruct(ConstructExpr ctor, ISet<AstNode>? redacted)
    {
        // A bare `{ … }` names no type; the slot it fills gives it one.
        var typeName = ctor.Type.Name.Length == 0 ? "" : ctor.Type.Format() + " ";
        return typeName + FormatConstructFields(ctor, redacted);
    }

    private static string FormatConstructFields(ConstructExpr ctor, ISet<AstNode>? redacted)
    {
        var written = ctor.WrittenAssignments ?? ctor.Assignments;
        if (written.Count == 0)
            return "{}";
        var assignments = string.Join(", ", written.Select(a => Format(a, redacted)));
        return $"{{ {assignments} }}";
    }

    private static string FormatIndexedFieldAssignment(IndexedFieldAssignment ifa, ISet<AstNode>? redacted)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < ifa.Segments.Count; i++)
        {
            if (i > 0) sb.Append('.');
            var seg = ifa.Segments[i];
            sb.Append(seg.FieldName);
            if (seg.Index is not null)
                sb.Append('[').Append(Format(seg.Index, redacted)).Append(']');
        }
        sb.Append(": ").Append(Format(ifa.Value, redacted));
        return sb.ToString();
    }

    public static string FormatTag(TagApplication tag, ISet<AstNode>? redacted = null)
    {
        if (tag.Args.Count == 0)
            return $"@{tag.Name}";
        var args = string.Join(", ", tag.Args.Select(a => Format(a, redacted)));
        return $"@{tag.Name}({args})";
    }
}
