using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Renders a Trulic AST expression back to source-like text for the
/// documentation emitters. This is a best-effort, lossy-but-readable
/// formatter: it covers the common shapes that appear in <c>check</c>
/// clauses, <c>example</c> block assignments, and simple value expressions.
/// Complex nodes (<c>match</c>, <c>if</c>, <c>table</c>) fall through to a bracketed placeholder so the emitter output
/// is still valid Markdown/JSON and the reader can see that something was
/// elided.
/// </summary>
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
        // A map entry carries its key as an expression and leaves `Path` empty
        // (#729), so joining the path alone renders `{ : 1 }` — a map with its
        // keys deleted, in the XML summary and in the rendered docs alike. The
        // formatter and DocBuilder already read `Key`; this renderer did not.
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

    /// <summary>
    /// Returns the precedence of a binary operator on a 1..6 scale matching
    /// the C-family convention used by the Trulic parser. Higher binds
    /// tighter. Unknown operators return <c>0</c> so they always receive
    /// parentheses — conservative but never wrong.
    /// </summary>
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

    /// <summary>
    /// Formats a binary expression, inserting parentheses around children
    /// whose precedence would otherwise be lost. The parser discards source
    /// parentheses, so we reconstruct them from the AST shape. Rule for the
    /// left-associative operators Trulic supports:
    /// <list type="bullet">
    /// <item>Left child wraps iff its operator precedence is strictly lower.</item>
    /// <item>Right child wraps iff its operator precedence is lower or equal
    /// (because <c>a - b - c</c> groups left, so <c>a - (b - c)</c> needs the
    /// paren to be distinguishable).</item>
    /// </list>
    /// Non-binary children are left as-is — they're already self-delimiting.
    /// </summary>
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

    /// <summary>
    /// Formats a <c>rounded</c> term. It binds at the <c>*</c> <c>/</c> level,
    /// so an operand below that level is parenthesised.
    /// </summary>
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

    /// <summary>
    /// Formats a unary expression. Wraps the operand in parentheses when it
    /// is itself a <see cref="BinaryExpr"/>, because otherwise
    /// <c>!(a &amp;&amp; b)</c> would collapse to <c>!a &amp;&amp; b</c> — a
    /// completely different expression.
    /// </summary>
    private static string FormatUnary(UnaryExpr un)
    {
        var inner = Format(un.Operand);
        if (un.Operand is BinaryExpr or RoundedExpr or UnaryExpr)
            inner = $"({inner})";
        return $"{un.Operator}{inner}";
    }

    private static string FormatLiteral(LiteralExpr lit) => lit.Kind switch
    {
        // The lexer stores string token values with escape sequences already
        // unescaped — embedded quotes, backslashes, tabs, and newlines become
        // their raw characters. We have to re-escape them before re-wrapping
        // in quotes; otherwise a value like `a"b` would emit `"a"b"` which
        // is invalid Trulic source.
        LiteralKind.String => $"\"{CommonEmitter.EscapeStringLiteral(lit.RawValue)}\"",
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

    /// <summary>
    /// Renders a <see cref="TagApplication"/> back to source-like text —
    /// <c>@Name</c> for a plain tag, <c>@Name(Field: value, ...)</c> for a
    /// parameterized tag. Shared between the JSON emitter and the Markdown
    /// "Verified behavior" formatter so tag arguments are never silently
    /// dropped.
    /// </summary>
    public static string FormatTag(TagApplication tag)
    {
        if (tag.Args.Count == 0)
            return $"@{tag.Name}";
        var args = string.Join(", ", tag.Args.Select(Format));
        return $"@{tag.Name}({args})";
    }
}
