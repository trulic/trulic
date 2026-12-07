using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ExpressionPositionMatchAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
            Visit(decl, inStatementPosition: false, diagnostics);
        return diagnostics;
    }

    private static void Visit(AstNode? node, bool inStatementPosition, List<Diagnostic> diagnostics)
    {
        switch (node)
        {
            case null:
                return;

            case Block block:
                foreach (var statement in block.Statements)
                    Visit(statement, inStatementPosition: true, diagnostics);
                Visit(block.TrailingExpr, inStatementPosition: true, diagnostics);
                return;

            case ExprStatement exprStatement:
                Visit(exprStatement.Expression, inStatementPosition, diagnostics);
                return;

            case MatchExpr match:
                Visit(match.Subject, inStatementPosition: false, diagnostics);
                foreach (var arm in match.Arms)
                {
                    Visit(arm.Guard, inStatementPosition: false, diagnostics);

                    if (!inStatementPosition && !IsExpressionBody(arm.Body))
                        diagnostics.Add(NonExpressionArm(match, arm));

                    Visit(arm.Body, inStatementPosition, diagnostics);
                }
                return;

            default:
                foreach (var child in ChildNodes(node))
                    Visit(child, inStatementPosition: false, diagnostics);
                return;
        }
    }

    private static bool IsExpressionBody(AstNode body) =>
        ExpressionEmitter.CanEmit(body) || body is ItExpr or ExprStatement { Expression: ItExpr };

    private static Diagnostic NonExpressionArm(MatchExpr match, MatchArm arm)
    {
        var kind = arm.Body switch
        {
            Block => "a block",
            ReturnStatement => "a `return`",
            RejectStatement => "a `reject`",
            IfStatement => "an `if` statement",
            LetStatement => "a `let`",
            EmitStatement => "an `emit`",
            _ => "a statement",
        };
        return new Diagnostic(
            DiagnosticCodes.NonExpressionMatchArm,
            $"This match is used as an expression, so every arm must have an expression body, "
            + $"but this arm's body is {kind}. Block- and statement-bodied arms are only allowed "
            + "where the match is used as a statement.",
            DiagnosticSeverity.Error,
            arm.Body.Location)
        {
            Help = "give the arm an expression body, or move the match into statement position",
        };
    }

    // -- Generic reflection-based child enumeration -------------------------

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();

    private static IEnumerable<AstNode> ChildNodes(AstNode node)
    {
        foreach (var property in PropertiesOf(node.GetType()))
        {
            var value = property.GetValue(node);
            switch (value)
            {
                case AstNode child:
                    yield return child;
                    break;
                case string:
                    break; // a string is IEnumerable<char>; never an AST child
                case IEnumerable sequence:
                    foreach (var item in sequence)
                        if (item is AstNode element)
                            yield return element;
                    break;
            }
        }
    }

    private static PropertyInfo[] PropertiesOf(Type type) =>
        PropertyCache.GetOrAdd(type, t =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                // SourceLocation (Location / End) carry no child nodes.
                .Where(p => p.PropertyType != typeof(SourceLocation))
                .ToArray());
}
