using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>Compares two trees by structure: the same kinds, names, operators and values, with no regard to where they
/// are written. A mutation variant's new parse is checked with <see cref="BoundDifference"/> against the
/// <see cref="BoundNode"/> the operator means to write (<see cref="MutationTextEdit"/>).</summary>
internal static class AstShape
{
    /// <summary>Null when <paramref name="expected"/> and <paramref name="actual"/> have one structure, else where they
    /// first differ. Places (<see cref="SourceLocation"/>, <see cref="NameSpan"/>) compare as no difference, also
    /// where one side has none. A list compares by its items, as two parses can build one list as two collection
    /// types.</summary>
    public static string? Difference(object? expected, object? actual, string path = "node")
    {
        if (expected is BoundNode expectedBound && actual is BoundNode actualBound)
            return BoundDifference(expectedBound, actualBound, path);
        if (expected is ParsedModule expectedMod && actual is ParsedModule actualMod)
        {
            if (!string.Equals(expectedMod.Name, actualMod.Name, StringComparison.Ordinal))
                return $"{path}.Name: {actualMod.Name}, expected {expectedMod.Name}";
            if (expectedMod.IsExtern != actualMod.IsExtern)
                return $"{path}.IsExtern: {actualMod.IsExtern}, expected {expectedMod.IsExtern}";
            if (StringListDifference(expectedMod.ImplPaths, actualMod.ImplPaths, $"{path}.ImplPaths") is { } implDiff)
                return implDiff;
            return SyntaxDifference(expectedMod.SyntaxTree?.Root, actualMod.SyntaxTree?.Root, path);
        }
        if (expected is SyntaxView expectedView && actual is SyntaxView actualView)
            return SyntaxDifference(expectedView.Node, actualView.Node, path);
        if (expected is SyntaxNode expectedNode && actual is SyntaxNode actualNode)
            return SyntaxDifference(expectedNode, actualNode, path);
        if (expected is SyntaxToken expectedToken && actual is SyntaxToken actualToken)
        {
            if (expectedToken.Kind != actualToken.Kind)
                return $"{path}: {actualToken.Kind}, expected {expectedToken.Kind}";
            return string.Equals(expectedToken.Value, actualToken.Value, StringComparison.Ordinal)
                ? null
                : $"{path}: {actualToken.Value}, expected {expectedToken.Value}";
        }
        if (expected is SourceLocation or NameSpan || actual is SourceLocation or NameSpan)
            return null;
        if (expected is null || actual is null)
            return expected is null && actual is null ? null : $"{path}: {Describe(actual)}, expected {Describe(expected)}";
        if (expected is IEnumerable expectedItems and not string && actual is IEnumerable actualItems and not string)
        {
            var left = expectedItems.Cast<object?>().ToList();
            var right = actualItems.Cast<object?>().ToList();
            if (left.Count != right.Count)
                return $"{path}: {right.Count} items, expected {left.Count}";
            for (var i = 0; i < left.Count; i++)
                if (Difference(left[i], right[i], $"{path}[{i}]") is { } difference)
                    return difference;
            return null;
        }
        var type = expected.GetType();
        if (type != actual.GetType())
            return $"{path}: {Describe(actual)}, expected {Describe(expected)}";
        if (expected is string || type.IsPrimitive || type.IsEnum)
            return Equals(expected, actual) ? null : $"{path}: {actual}, expected {expected}";
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name == "EqualityContract")
                continue;
            if (Difference(property.GetValue(expected), property.GetValue(actual), $"{path}.{property.Name}") is { } difference)
                return difference;
        }
        return null;
    }

    /// <summary>Null when <paramref name="expected"/> and <paramref name="actual"/> have one CST structure, ignoring
    /// trivia, layout, parentheses around a value or pattern, and trailing commas.</summary>
    public static string? SyntaxDifference(SyntaxNode? expected, SyntaxNode? actual, string path = "node")
    {
        expected = UnwrapParens(expected);
        actual = UnwrapParens(actual);
        if (expected is null || actual is null)
            return expected is null && actual is null ? null : $"{path}: {Describe(actual)}, expected {Describe(expected)}";
        if (expected.Kind != actual.Kind)
            return $"{path}: {Describe(actual)}, expected {Describe(expected)}";

        var left = SignificantChildren(expected);
        var right = SignificantChildren(actual);
        if (left.Count != right.Count)
            return $"{path}: {right.Count} children, expected {left.Count}";
        for (var i = 0; i < left.Count; i++)
        {
            switch (left[i], right[i])
            {
                case (SyntaxNode ln, SyntaxNode rn):
                    if (SyntaxDifference(ln, rn, $"{path}.{ln.Kind}[{i}]") is { } nodeDiff)
                        return nodeDiff;
                    break;
                case (SyntaxToken lt, SyntaxToken rt):
                    if (lt.Kind != rt.Kind)
                        return $"{path}[{i}]: {rt.Kind}, expected {lt.Kind}";
                    if (!string.Equals(lt.Value, rt.Value, StringComparison.Ordinal))
                        return $"{path}[{i}]: {rt.Value}, expected {lt.Value}";
                    break;
                default:
                    return $"{path}[{i}]: {Describe(right[i])}, expected {Describe(left[i])}";
            }
        }
        return null;
    }

    private static SyntaxNode? UnwrapParens(SyntaxNode? node)
    {
        while (node is { Kind: SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern })
        {
            SyntaxNode? inner = null;
            var count = 0;
            var children = node.ChildrenArray;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is SyntaxNode child)
                {
                    inner = child;
                    count++;
                }
            }
            if (count != 1 || inner is null)
                break;
            node = inner;
        }
        return node;
    }

    private static List<SyntaxElement> SignificantChildren(SyntaxNode node)
    {
        var children = node.ChildrenArray;
        var result = new List<SyntaxElement>(children.Length);
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxToken token)
            {
                if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                    continue;
                if (token.Kind == TokenKind.Comma && IsTrailingComma(children, i))
                    continue;
            }
            result.Add(children[i]);
        }
        return result;
    }

    private static bool IsTrailingComma(SyntaxElement[] children, int commaIndex)
    {
        for (var j = commaIndex + 1; j < children.Length; j++)
        {
            if (children[j] is SyntaxNode)
                return false;
            if (children[j] is SyntaxToken next)
            {
                if (next.Kind is TokenKind.Newline or TokenKind.DocComment)
                    continue;
                return next.Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace;
            }
        }
        return false;
    }

    /// <summary>Null when <paramref name="expected"/> and <paramref name="actual"/> have one HIR structure, else where
    /// they first differ. Semantic wrappers (<see cref="BoundConversion"/>, <see cref="BoundLanding"/>,
    /// <see cref="BoundPresentRead"/>), types, symbols and places are ignored so a typed <see cref="BoundNode"/>
    /// compares cleanly against an untyped HIR binding of the edited source.</summary>
    public static string? BoundDifference(BoundNode? expected, BoundNode? actual, string path = "node")
    {
        if (expected is BoundExpr expectedExpr) expected = HirBinder.Unwrap(expectedExpr);
        if (actual is BoundExpr actualExpr) actual = HirBinder.Unwrap(actualExpr);

        if (expected is null || actual is null)
            return expected is null && actual is null ? null : $"{path}: {Describe(actual)}, expected {Describe(expected)}";

        // Normalize a dotted receiver call that HirBinder split into BoundMemberAccess back to its written path so it
        // matches an untyped BoundPath; a synthesized BoundMemberAccess keeps its member-access shape.
        var expectedPath = DottedPathOf(expected);
        var actualPath = DottedPathOf(actual);
        if (expectedPath is not null || actualPath is not null)
        {
            if (expectedPath is null || actualPath is null)
                return $"{path}: {Describe(actual)}, expected {Describe(expected)}";
            return StringListDifference(expectedPath, actualPath, $"{path}.Parts");
        }

        // Normalize bare references across BoundReference subclasses; keep `self.Field` distinct from bare names.
        if (expected is BoundReference expectedRef && actual is BoundReference actualRef)
        {
            var expectedSelf = IsSelfReference(expectedRef);
            var actualSelf = IsSelfReference(actualRef);
            if (expectedSelf != actualSelf)
                return $"{path}: {Describe(actual)}, expected {Describe(expected)}";
            return string.Equals(expectedRef.Name, actualRef.Name, StringComparison.Ordinal)
                ? null
                : $"{path}.Name: {actualRef.Name}, expected {expectedRef.Name}";
        }

        // Normalize enum patterns (BoundEnumPattern in typed HIR vs BoundVariantPattern in untyped HIR).
        if (IsCasePattern(expected) && IsCasePattern(actual))
            return CasePatternDifference(expected, actual, path);

        switch (expected, actual)
        {
            case (BoundLiteral l, BoundLiteral r):
                if (l.Kind != r.Kind) return $"{path}.Kind: {r.Kind}, expected {l.Kind}";
                return string.Equals(l.Value, r.Value, StringComparison.Ordinal)
                    ? null
                    : $"{path}.Value: {r.Value}, expected {l.Value}";

            case (BoundIt, BoundIt):
            case (BoundNone, BoundNone):
            case (BoundWildcardPattern, BoundWildcardPattern):
            case (BoundNonePattern, BoundNonePattern):
                return null;

            case (BoundMemberAccess l, BoundMemberAccess r):
                return string.Equals(l.Member, r.Member, StringComparison.Ordinal)
                    ? BoundDifference(l.Object, r.Object, $"{path}.Object")
                    : $"{path}.Member: {r.Member}, expected {l.Member}";

            case (BoundBinary l, BoundBinary r):
                if (!string.Equals(l.Operator, r.Operator, StringComparison.Ordinal))
                    return $"{path}.Operator: {r.Operator}, expected {l.Operator}";
                return BoundDifference(l.Left, r.Left, $"{path}.Left")
                    ?? BoundDifference(l.Right, r.Right, $"{path}.Right");

            case (BoundUnary l, BoundUnary r):
                if (!string.Equals(l.Operator, r.Operator, StringComparison.Ordinal))
                    return $"{path}.Operator: {r.Operator}, expected {l.Operator}";
                return BoundDifference(l.Operand, r.Operand, $"{path}.Operand");

            case (BoundCall l, BoundCall r):
                return BoundDifference(l.Callee, r.Callee, $"{path}.Callee")
                    ?? ArrayDifference(l.WrittenArguments, r.WrittenArguments, $"{path}.Arguments");

            case (BoundIndex l, BoundIndex r):
                return BoundDifference(l.Collection, r.Collection, $"{path}.Collection")
                    ?? BoundDifference(l.Index, r.Index, $"{path}.Index");

            case (BoundFieldInit l, BoundFieldInit r):
                return StringListDifference(l.Path, r.Path, $"{path}.Path")
                    ?? BoundDifference(l.Key, r.Key, $"{path}.Key")
                    ?? BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundPathSegment l, BoundPathSegment r):
                if (!string.Equals(l.Field, r.Field, StringComparison.Ordinal))
                    return $"{path}.Field: {r.Field}, expected {l.Field}";
                return BoundDifference(l.Index, r.Index, $"{path}.Index");

            case (BoundIndexedFieldUpdate l, BoundIndexedFieldUpdate r):
                return ArrayDifference(l.Segments, r.Segments, $"{path}.Segments")
                    ?? BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundWith l, BoundWith r):
                return BoundDifference(l.Base, r.Base, $"{path}.Base")
                    ?? ArrayDifference(l.Updates, r.Updates, $"{path}.Updates");

            case (BoundMatch l, BoundMatch r):
                if (l.IsFold != r.IsFold) return $"{path}.IsFold";
                return BoundDifference(l.Subject, r.Subject, $"{path}.Subject")
                    ?? ArrayDifference(l.Arms, r.Arms, $"{path}.Arms");

            case (BoundMatchArm l, BoundMatchArm r):
                return BoundDifference(l.Pattern, r.Pattern, $"{path}.Pattern")
                    ?? BoundDifference(l.Guard, r.Guard, $"{path}.Guard")
                    ?? BoundDifference(l.Body, r.Body, $"{path}.Body");

            case (BoundTable l, BoundTable r):
                return ArrayDifference(l.Inputs, r.Inputs, $"{path}.Inputs")
                    ?? ArrayDifference(l.Rows, r.Rows, $"{path}.Rows");

            case (BoundTableRow l, BoundTableRow r):
                return ArrayDifference(l.Patterns, r.Patterns, $"{path}.Patterns")
                    ?? BoundDifference(l.Result, r.Result, $"{path}.Result");

            case (BoundRecord l, BoundRecord r):
                if (l.Bare != r.Bare) return $"{path}.Bare: {r.Bare}, expected {l.Bare}";
                return BoundDifference(l.Written, r.Written, $"{path}.Written")
                    ?? ArrayDifference(l.Fields, r.Fields, $"{path}.Fields");

            case (BoundMap l, BoundMap r):
                return BoundDifference(l.Written, r.Written, $"{path}.Written")
                    ?? ArrayDifference(l.Entries, r.Entries, $"{path}.Entries");

            case (BoundSome l, BoundSome r):
                return BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundConditional l, BoundConditional r):
                return BoundDifference(l.Condition, r.Condition, $"{path}.Condition")
                    ?? BoundDifference(l.Then, r.Then, $"{path}.Then")
                    ?? BoundDifference(l.Else, r.Else, $"{path}.Else");

            case (BoundSet l, BoundSet r):
                return BoundDifference(l.Written, r.Written, $"{path}.Written")
                    ?? ArrayDifference(l.Elements, r.Elements, $"{path}.Elements");

            case (BoundList l, BoundList r):
                return ArrayDifference(l.Elements, r.Elements, $"{path}.Elements");

            case (BoundLambda l, BoundLambda r):
                if (!l.ParameterNames.SequenceEqual(r.ParameterNames, StringComparer.Ordinal))
                    return $"{path}.Parameters: {string.Join(", ", r.ParameterNames)}, expected {string.Join(", ", l.ParameterNames)}";
                return BoundDifference(l.Body, r.Body, $"{path}.Body");

            case (BoundRounded l, BoundRounded r):
                if (!string.Equals(l.Mode, r.Mode, StringComparison.Ordinal))
                    return $"{path}.Mode: {r.Mode}, expected {l.Mode}";
                if (l.DecimalPlaces != r.DecimalPlaces)
                    return $"{path}.DecimalPlaces: {r.DecimalPlaces}, expected {l.DecimalPlaces}";
                return BoundDifference(l.Operand, r.Operand, $"{path}.Operand")
                    ?? BoundDifference(l.Increment, r.Increment, $"{path}.Increment");

            case (BoundBlock l, BoundBlock r):
                return ArrayDifference(l.Statements, r.Statements, $"{path}.Statements")
                    ?? BoundDifference(l.Result, r.Result, $"{path}.Result");

            case (BoundErrorExpr l, BoundErrorExpr r):
                return ArrayDifference(l.Children, r.Children, $"{path}.Children");

            case (BoundLet l, BoundLet r):
                if (!string.Equals(l.Name, r.Name, StringComparison.Ordinal))
                    return $"{path}.Name: {r.Name}, expected {l.Name}";
                return BoundDifference(l.Annotation, r.Annotation, $"{path}.Annotation")
                    ?? BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundReturn l, BoundReturn r):
                return BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundReject l, BoundReject r):
                return BoundDifference(l.Error, r.Error, $"{path}.Error");

            case (BoundEmit l, BoundEmit r):
                return BoundDifference(l.Event, r.Event, $"{path}.Event");

            case (BoundIf l, BoundIf r):
                return BoundDifference(l.Condition, r.Condition, $"{path}.Condition")
                    ?? BoundDifference(l.Then, r.Then, $"{path}.Then")
                    ?? BoundDifference(l.Else, r.Else, $"{path}.Else");

            case (BoundExpressionStatement l, BoundExpressionStatement r):
                return BoundDifference(l.Expression, r.Expression, $"{path}.Expression");

            case (BoundBinderPattern l, BoundBinderPattern r):
                return string.Equals(l.Name, r.Name, StringComparison.Ordinal)
                    ? null
                    : $"{path}.Name: {r.Name}, expected {l.Name}";

            case (BoundAsPattern l, BoundAsPattern r):
                return BoundDifference(l.Inner, r.Inner, $"{path}.Inner")
                    ?? BoundDifference(l.Binder, r.Binder, $"{path}.Binder");

            case (BoundLiteralPattern l, BoundLiteralPattern r):
                return BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundRecordPattern l, BoundRecordPattern r):
                return BoundDifference(l.Head, r.Head, $"{path}.Head")
                    ?? ArrayDifference(l.Fields, r.Fields, $"{path}.Fields");

            case (BoundRecordPatternField l, BoundRecordPatternField r):
                return StringListDifference(l.Path, r.Path, $"{path}.Path")
                    ?? BoundDifference(l.Pattern, r.Pattern, $"{path}.Pattern");

            case (BoundSomePattern l, BoundSomePattern r):
                return BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundComparisonPattern l, BoundComparisonPattern r):
                if (!string.Equals(l.Operator, r.Operator, StringComparison.Ordinal))
                    return $"{path}.Operator: {r.Operator}, expected {l.Operator}";
                return BoundDifference(l.Operand, r.Operand, $"{path}.Operand");

            case (BoundTypeCasePattern l, BoundTypeCasePattern r):
                return BoundDifference(l.CaseType, r.CaseType, $"{path}.CaseType");

            case (BoundValuePattern l, BoundValuePattern r):
                return BoundDifference(l.Value, r.Value, $"{path}.Value");

            case (BoundTypeRef l, BoundTypeRef r):
                return string.Equals(l.Spelling, r.Spelling, StringComparison.Ordinal)
                    || (l.Synthesized && r.Synthesized
                        && (l.Spelling.EndsWith("." + r.Spelling, StringComparison.Ordinal)
                            || r.Spelling.EndsWith("." + l.Spelling, StringComparison.Ordinal)))
                    ? null
                    : $"{path}.Spelling: {r.Spelling}, expected {l.Spelling}";

            case (BoundCheck l, BoundCheck r):
                if (!string.Equals(l.Label, r.Label, StringComparison.Ordinal))
                    return $"{path}.Label: {r.Label}, expected {l.Label}";
                if (!string.Equals(l.Because, r.Because, StringComparison.Ordinal))
                    return $"{path}.Because: {r.Because}, expected {l.Because}";
                return BoundDifference(l.Condition, r.Condition, $"{path}.Condition")
                    ?? BoundDifference(l.Rejects, r.Rejects, $"{path}.Rejects");

            case (BoundTransitions l, BoundTransitions r):
                if (l.InitRecord.HasValue != r.InitRecord.HasValue)
                    return $"{path}.InitRecord: {(r.InitRecord.HasValue ? "present" : "none")}, expected {(l.InitRecord.HasValue ? "present" : "none")}";
                if (l.InitRecord is { } li && r.InitRecord is { } ri
                    && ArrayDifference(li, ri, $"{path}.InitRecord") is { } initDiff)
                    return initDiff;
                return ArrayDifference(l.Entries, r.Entries, $"{path}.Entries")
                    ?? ArrayDifference(l.Handles, r.Handles, $"{path}.Handles");

            case (BoundTransitionEntry l, BoundTransitionEntry r):
                if (!string.Equals(l.Name, r.Name, StringComparison.Ordinal))
                    return $"{path}.Name: {r.Name}, expected {l.Name}";
                return ArrayDifference(l.Arrows, r.Arrows, $"{path}.Arrows")
                    ?? BoundDifference(l.Clauses, r.Clauses, $"{path}.Clauses")
                    ?? BoundDifference(l.OtherwiseRejects, r.OtherwiseRejects, $"{path}.OtherwiseRejects");

            case (BoundTransitionArrow l, BoundTransitionArrow r):
                if (l.FromInit != r.FromInit) return $"{path}.FromInit: {r.FromInit}, expected {l.FromInit}";
                if (l.FromAny != r.FromAny) return $"{path}.FromAny: {r.FromAny}, expected {l.FromAny}";
                return StringListDifference(l.Sources, r.Sources, $"{path}.Sources")
                    ?? ArrayDifference(l.SourcePatterns, r.SourcePatterns, $"{path}.SourcePatterns")
                    ?? BoundDifference(l.Target, r.Target, $"{path}.Target")
                    ?? BoundDifference(l.Guard, r.Guard, $"{path}.Guard")
                    ?? ArrayDifference(l.Checks, r.Checks, $"{path}.Checks")
                    ?? ArrayDifference(l.Events, r.Events, $"{path}.Events")
                    ?? ArrayDifference(l.Updates, r.Updates, $"{path}.Updates");

            case (BoundHandlesGroup l, BoundHandlesGroup r):
                return BoundDifference(l.Union, r.Union, $"{path}.Union")
                    ?? ArrayDifference(l.Facts, r.Facts, $"{path}.Facts");

            default:
                return $"{path}: {Describe(actual)}, expected {Describe(expected)}";
        }
    }

    private static bool IsSelfReference(BoundReference reference) =>
        reference is BoundFieldReference { WrittenWithSelf: true }
        || reference.SelfObject is not null
        || !reference.Synthesized && reference.WrittenPath is ["self", _];

    private static IReadOnlyList<string>? DottedPathOf(BoundNode node) => node switch
    {
        BoundPath path => path.Parts,
        BoundMemberAccess { Synthesized: false, WrittenPath: { } parts } => parts,
        BoundConstReference { Synthesized: false, WrittenPath: { Count: > 1 } parts } => parts,
        _ => null,
    };

    private static bool IsCasePattern(BoundNode node) => node is BoundVariantPattern or BoundEnumPattern;

    private static string? CasePatternDifference(BoundNode expected, BoundNode actual, string path)
    {
        var (expectedName, expectedHead, expectedPayload) = CasePatternParts(expected);
        var (actualName, actualHead, actualPayload) = CasePatternParts(actual);
        if (!string.Equals(expectedName, actualName, StringComparison.Ordinal))
            return $"{path}.Variant: {actualName}, expected {expectedName}";
        if (expectedPayload.IsEmpty && actualPayload.IsEmpty)
        {
            var expectedWritten = expected.WrittenPath;
            var actualWritten = actual.WrittenPath;
            if (expectedWritten is not null && actualWritten is not null)
                return StringListDifference(expectedWritten, actualWritten, $"{path}.Path");
            if ((expectedWritten is null) != (actualWritten is null))
                return $"{path}: {Describe(actual)}, expected {Describe(expected)}";
            return null;
        }
        return BoundDifference(expectedHead, actualHead, $"{path}.Head")
            ?? ArrayDifference(expectedPayload, actualPayload, $"{path}.Payload");
    }

    private static (string Name, BoundExpr? Head, ImmutableArray<BoundPattern> Payload) CasePatternParts(BoundNode node) => node switch
    {
        BoundVariantPattern variant => (variant.Variant, variant.Head, variant.Payload),
        BoundEnumPattern member => (member.Member, null, ImmutableArray<BoundPattern>.Empty),
        _ => ("", null, ImmutableArray<BoundPattern>.Empty),
    };

    private static string? ArrayDifference<T>(ImmutableArray<T> expected, ImmutableArray<T> actual, string path)
        where T : BoundNode
    {
        if (expected.Length != actual.Length)
            return $"{path}: {actual.Length} items, expected {expected.Length}";
        for (var i = 0; i < expected.Length; i++)
            if (BoundDifference(expected[i], actual[i], $"{path}[{i}]") is { } difference)
                return difference;
        return null;
    }

    private static string? StringListDifference(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string path)
    {
        if (expected.Count != actual.Count)
            return $"{path}: {actual.Count} items, expected {expected.Count}";
        for (var i = 0; i < expected.Count; i++)
            if (!string.Equals(expected[i], actual[i], StringComparison.Ordinal))
                return $"{path}[{i}]: {actual[i]}, expected {expected[i]}";
        return null;
    }

    /// <summary>Formats a <see cref="BoundNode"/> as the canonical CST printer spells it, handling both written nodes
    /// and synthesized replacements built by mutation operators.</summary>
    /// <summary>The source of a construct on one line, for a message. An author does not know the compiler's name for
    /// a form.</summary>
    internal static string Excerpt(BoundNode node) => Excerpt(TryFormat(node));

    /// <inheritdoc cref="Excerpt(BoundNode)"/>
    internal static string Excerpt(SyntaxNode node) => Excerpt(TryFormat(node));

    private static string Excerpt(string source)
    {
        const int longest = 60;
        var text = string.Join(" ", source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= longest ? text : text.Substring(0, longest) + "…";
    }

    public static string Format(BoundNode node)
    {
        if (node is BoundExpr expr)
            node = HirBinder.Unwrap(expr);
        if (!node.Synthesized)
            return SyntaxSpelling.Spell(node.Syntax);
        return node switch
        {
            BoundLiteral literal => literal.Kind switch
            {
                LiteralKind.String => $"\"{CSharpSpelling.EscapeStringLiteral(literal.Value)}\"",
                LiteralKind.None => "None",
                _ => literal.Value,
            },
            BoundIt => "it",
            BoundFieldReference { WrittenWithSelf: true } field => $"self.{field.Name}",
            BoundReference reference => reference.Name,
            BoundPath path => string.Join(".", path.Parts),
            BoundMemberAccess member => $"{FormatMemberObject(member.Object)}.{member.Member}",
            BoundBinary binary => FormatBinary(binary),
            BoundUnary unary => FormatUnary(unary),
            BoundCall call => $"{Format(call.Callee)}({string.Join(", ", call.WrittenArguments.Select(Format))})",
            BoundIndex index => $"{Format(index.Collection)}[{Format(index.Index)}]",
            BoundFieldInit field => field.Key is { } key
                ? $"{Format(key)}: {Format(field.Value)}"
                : $"{string.Join(".", field.Path)}: {Format(field.Value)}",
            BoundIndexedFieldUpdate update => FormatIndexedFieldUpdate(update),
            BoundWith with => $"{Format(with.Base)} with {{ {string.Join(", ", with.Updates.Select(Format))} }}",
            BoundRecord record => FormatRecord(record),
            BoundMap map => FormatMap(map),
            BoundSome some => $"Some({Format(some.Value)})",
            BoundNone => "None",
            BoundSet set => $"{set.Written.Spelling} {{ {string.Join(", ", set.Elements.Select(Format))} }}",
            BoundList list => $"[{string.Join(", ", list.Elements.Select(Format))}]",
            BoundLambda lambda => $"{SyntaxSpelling.LambdaHead([.. lambda.ParameterNames])} => {Format(lambda.Body)}",
            BoundRounded rounded => FormatRounded(rounded),
            BoundTypeRef typeRef => typeRef.Spelling,
            _ => $"<{node.FormName}>",
        };
    }

    private static string FormatMemberObject(BoundExpr obj)
    {
        var unwrapped = HirBinder.Unwrap(obj);
        return unwrapped is BoundBinary or BoundUnary or BoundRounded or BoundWith or BoundLambda
            ? $"({Format(unwrapped)})"
            : Format(unwrapped);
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

    private static string FormatBinary(BoundBinary bin)
    {
        var parentPrec = Precedence(bin.Operator);
        var leftText = FormatWithBinaryWrap(bin.Left, parentPrec, isRightChild: false);
        var rightText = FormatWithBinaryWrap(bin.Right, parentPrec, isRightChild: true);
        return $"{leftText} {bin.Operator} {rightText}";
    }

    private static string FormatWithBinaryWrap(BoundExpr child, int parentPrec, bool isRightChild)
    {
        var unwrapped = HirBinder.Unwrap(child);
        if (unwrapped is BoundRounded && parentPrec >= Precedence("+"))
            return $"({Format(unwrapped)})";
        if (unwrapped is BoundConditional { View: Syntax.Views.TernaryExpressionSyntax } or BoundWith or BoundLambda)
            return $"({Format(unwrapped)})";
        if (unwrapped is not BoundBinary childBin)
            return Format(unwrapped);
        var childPrec = Precedence(childBin.Operator);
        var needsParens = isRightChild ? childPrec <= parentPrec : childPrec < parentPrec;
        var text = Format(childBin);
        return needsParens ? $"({text})" : text;
    }

    private static string FormatUnary(BoundUnary unary)
    {
        var operand = HirBinder.Unwrap(unary.Operand);
        var inner = Format(operand);
        if (operand is BoundBinary or BoundRounded or BoundUnary or BoundWith or BoundLambda
            || operand is BoundConditional { View: Syntax.Views.TernaryExpressionSyntax })
            inner = $"({inner})";
        return $"{unary.Operator}{inner}";
    }

    private static string FormatRounded(BoundRounded rounded)
    {
        var operandNode = HirBinder.Unwrap(rounded.Operand);
        var operand = Format(operandNode);
        if (operandNode is BoundBinary bin && Precedence(bin.Operator) < Precedence("*")
            || operandNode is BoundRounded or BoundWith or BoundLambda
            || operandNode is BoundConditional { View: Syntax.Views.TernaryExpressionSyntax })
        {
            operand = $"({operand})";
        }
        var target = rounded.Increment is null
            ? $"to {rounded.DecimalPlaces}"
            : $"by {Format(rounded.Increment)}";
        return $"{operand} rounded {rounded.Mode} {target}";
    }

    private static string FormatRecord(BoundRecord record)
    {
        var typeName = record.Written.Spelling.Length == 0 ? "" : record.Written.Spelling + " ";
        var fields = record.Fields.IsEmpty
            ? "{}"
            : $"{{ {string.Join(", ", record.Fields.Select(Format))} }}";
        return typeName + fields;
    }

    private static string FormatMap(BoundMap map)
    {
        var typeName = map.Written.Spelling.Length == 0 ? "" : map.Written.Spelling + " ";
        var entries = map.Entries.IsEmpty
            ? "{}"
            : $"{{ {string.Join(", ", map.Entries.Select(Format))} }}";
        return typeName + entries;
    }

    private static string FormatIndexedFieldUpdate(BoundIndexedFieldUpdate update)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < update.Segments.Length; i++)
        {
            if (i > 0) sb.Append('.');
            var seg = update.Segments[i];
            sb.Append(seg.Field);
            if (seg.Index is not null)
                sb.Append('[').Append(Format(seg.Index)).Append(']');
        }
        sb.Append(": ").Append(Format(update.Value));
        return sb.ToString();
    }

    private static string Describe(object? value) => value switch
    {
        null => "none",
        BoundNode node => $"{node.FormName} `{TryFormat(node)}`",
        SyntaxNode node => $"{node.Kind} `{TryFormat(node)}`",
        SyntaxView view => $"{view.Kind} `{TryFormat(view.Node)}`",
        SyntaxToken token => $"{token.Kind} `{token.Value}`",
        _ => value.GetType().Name,
    };

    private static string TryFormat(BoundNode node)
    {
        try
        {
            return Format(node);
        }
#pragma warning disable CA1031 // A node the expression formatter does not spell is described by its kind alone.
        catch (Exception)
#pragma warning restore CA1031
        {
            return "…";
        }
    }

    private static string TryFormat(SyntaxNode node)
    {
        try
        {
            return SyntaxSpelling.Spell(node);
        }
#pragma warning disable CA1031 // A node the printer does not spell is described by its kind alone.
        catch (Exception)
#pragma warning restore CA1031
        {
            return "…";
        }
    }
}
