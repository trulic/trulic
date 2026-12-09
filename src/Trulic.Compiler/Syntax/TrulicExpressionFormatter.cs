using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Syntax;

internal static class TrulicExpressionFormatter
{
    public static string Format(AstNode? node) => node switch
    {
        null => "",
        LiteralExpr lit => FormatLiteral(lit),
        IdentifierExpr id => id.Name,
        ItExpr => "it",
        QualifiedIdentifierExpr qid => qid.Spelling(),
        BinaryExpr bin => FormatBinary(bin),
        UnaryExpr un => FormatUnary(un),
        RoundedExpr rounded => FormatRounded(rounded),
        CallExpr call => FormatCall(call),
        MemberAccessExpr ma => $"{FormatMemberObject(ma.Object)}.{ma.MemberName}",
        IndexExpr idx => $"{Format(idx.Collection)}[{Format(idx.Index)}]",
        WithExpr with => FormatWith(with),
        ConstructExpr ctor => FormatConstruct(ctor),
        SomeExpr { NoPayload: true } => "Some",
        SomeExpr some => $"Some({Format(some.Value)})",
        BindingPattern { Case: IdentifierExpr { Name: "_" } } binding => binding.Name.Name,
        BindingPattern { Case: CallExpr call } binding =>
            $"{Format(call.Target)} {binding.Name.Name}({string.Join(", ", call.Arguments.Select(Format))})",
        BindingPattern { Case: ConstructExpr { Bare: false } construct } binding =>
            $"{construct.Type.Format()} {binding.Name.Name} {Format(construct with { Type = construct.Type with { Name = "" }, Bare = true })}",
        BindingPattern binding => $"{Format(binding.Case)} {binding.Name.Name}",
        TypeCasePattern typeCase => typeCase.Type.Format(),
        LambdaExpr lambda => $"{lambda.Parameter} => {Format(lambda.Body)}",
        NoneExpr => "None",
        ListExpr list => $"[{string.Join(", ", list.Elements.Select(Format))}]",
        FieldAssignment fa => fa.Key is { } key
            ? $"{Format(key)}: {Format(fa.Value)}"
            : $"{string.Join(".", fa.Path)}: {Format(fa.Value)}",
        IndexedFieldAssignment ifa => FormatIndexedFieldAssignment(ifa),
        _ => $"<{node.GetType().Name}>",
    };

    private static string FormatMemberObject(AstNode obj) => obj switch
    {
        BinaryExpr or UnaryExpr or RoundedExpr or WithExpr or LambdaExpr => $"({Format(obj)})",
        _ => Format(obj),
    };

    private static int Precedence(string op) => op switch
    {
        "||" or "or" => 1,
        "&&" or "and" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        "*" or "/" or "%" => 6,
        _ => 0,
    };

    private static string FormatBinary(BinaryExpr bin)
    {
        var parentPrec = Precedence(bin.Operator);
        var leftText = FormatWithBinaryWrap(bin.Left, parentPrec, isRightChild: false);
        var rightText = FormatWithBinaryWrap(bin.Right, parentPrec, isRightChild: true);
        return $"{leftText} {bin.Operator} {rightText}";
    }

    private static string FormatWithBinaryWrap(AstNode child, int parentPrec, bool isRightChild)
    {
        // A `rounded` term parses beside `+` and `-` only in parentheses (TRULIC1012).
        if (child is RoundedExpr && parentPrec >= Precedence("+"))
            return $"({Format(child)})";
        if (child is not BinaryExpr childBin)
            return Format(child);

        var childPrec = Precedence(childBin.Operator);
        var needsParens = isRightChild ? childPrec <= parentPrec : childPrec < parentPrec;
        var text = FormatBinary(childBin);
        return needsParens ? $"({text})" : text;
    }

    private static string FormatRounded(RoundedExpr rounded)
    {
        var operand = Format(rounded.Operand);
        if (rounded.Operand is BinaryExpr bin && Precedence(bin.Operator) < Precedence("*")
            || rounded.Operand is RoundedExpr)
        {
            operand = $"({operand})";
        }
        var target = rounded.Increment is null
            ? $"to {rounded.DecimalPlaces}"
            : $"by {Format(rounded.Increment)}";
        return $"{operand} rounded {rounded.RoundingMode} {target}";
    }

    private static string FormatUnary(UnaryExpr un)
    {
        var inner = Format(un.Operand);
        if (un.Operand is BinaryExpr or RoundedExpr or UnaryExpr)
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

    private static string FormatCall(CallExpr call)
    {
        var target = Format(call.Target);
        var args = string.Join(", ", call.Arguments.Select(Format));
        return $"{target}({args})";
    }

    private static string FormatWith(WithExpr with)
    {
        var baseText = Format(with.Base);
        var assignments = string.Join(", ", with.Assignments.Select(Format));
        return $"{baseText} with {{ {assignments} }}";
    }

    private static string FormatConstruct(ConstructExpr ctor)
    {
        // A bare `{ … }` names no type until the rewrite writes its slot's in.
        var typeName = ctor.Type.Name.Length == 0 ? "" : ctor.Type.Format() + " ";
        var written = ctor.WrittenAssignments ?? ctor.Assignments;
        if (written.Count == 0)
            return $"{typeName}{{}}";
        var assignments = string.Join(", ", written.Select(a => Format(a)));
        return $"{typeName}{{ {assignments} }}";
    }

    private static string FormatIndexedFieldAssignment(IndexedFieldAssignment ifa)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < ifa.Segments.Count; i++)
        {
            if (i > 0) sb.Append('.');
            var seg = ifa.Segments[i];
            sb.Append(seg.FieldName);
            if (seg.Index is not null)
                sb.Append('[').Append(Format(seg.Index)).Append(']');
        }
        sb.Append(": ").Append(Format(ifa.Value));
        return sb.ToString();
    }

    public static string FormatTag(TagApplication tag)
    {
        if (tag.Args.Count == 0)
            return $"@{tag.Name}";
        var args = string.Join(", ", tag.Args.Select(Format));
        return $"@{tag.Name}({args})";
    }
}
