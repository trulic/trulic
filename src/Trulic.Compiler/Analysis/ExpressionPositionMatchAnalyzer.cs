using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Reports TRULIC2050: a <c>match</c> used in expression position whose arm body
/// is not expression-emittable — a brace block, or a bare
/// <c>return</c>/<c>reject</c>/<c>if</c>/<c>let</c>/<c>emit</c>. Such bodies lower
/// only where the match is a <em>statement</em> (their arms drive control flow);
/// in expression position the code generator cannot lower them. Catching it here,
/// at the arm's source location, turns what would otherwise be a fail-closed
/// codegen throw (<see cref="ExpressionEmitter.Emit"/>) into a guided diagnostic.
/// <para>
/// "Expression position" is everything that lowers through
/// <see cref="ExpressionEmitter.Emit"/>: verify predicates, invariants, guard
/// conditions, reject expressions, transition and fact values, and any
/// sub-expression of those. The walker tracks position explicitly: a
/// <see cref="Block"/>'s statements and trailing expression are statement
/// position; a bare match statement and an <see cref="ExprStatement"/> inherit
/// their enclosing position; everything reached as a sub-expression is
/// expression position. Emittability is decided by the shared
/// <see cref="ExpressionEmitter.CanEmit"/> gate, so this diagnostic and the
/// codegen guard can never disagree about what is emittable; the one addition
/// is the subject keyword, which is lowered to a call before emission
/// (<see cref="IsExpressionBody"/>).
/// </para>
/// </summary>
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
                // A block's contents are always statements, regardless of how
                // the block was reached (function body, if-branch, arm body).
                foreach (var statement in block.Statements)
                    Visit(statement, inStatementPosition: true, diagnostics);
                Visit(block.TrailingExpr, inStatementPosition: true, diagnostics);
                return;

            case ExprStatement exprStatement:
                // A transparent wrapper: a bare `match { … }` statement parses as
                // ExprStatement(MatchExpr) and lowers as a statement, so the inner
                // expression keeps the wrapper's position.
                Visit(exprStatement.Expression, inStatementPosition, diagnostics);
                return;

            case MatchExpr match:
                Visit(match.Subject, inStatementPosition: false, diagnostics);
                foreach (var arm in match.Arms)
                {
                    Visit(arm.Guard, inStatementPosition: false, diagnostics);

                    // In expression position every arm body must lower as a C#
                    // expression. A block- or statement-bodied arm cannot, so it
                    // is the violation — reported per arm so all offenders surface.
                    if (!inStatementPosition && !IsExpressionBody(arm.Body))
                        diagnostics.Add(NonExpressionArm(match, arm));

                    // Arm bodies inherit the match's position: statement-position
                    // matches lower their arms as statements (blocks allowed),
                    // expression-position matches lower them as expressions.
                    Visit(arm.Body, inStatementPosition, diagnostics);
                }
                return;

            default:
                // Every other node hands its children to expression position.
                // Statement containers (Block, if/return/… via Block) are reached
                // through the cases above or self-correct when a Block is hit, so
                // descending children as expressions is correct here.
                foreach (var child in ChildNodes(node))
                    Visit(child, inStatementPosition: false, diagnostics);
                return;
        }
    }

    /// <summary>
    /// Whether an arm body lowers as an expression. This rule reads the tree
    /// before <see cref="SubjectApplicationLowerer"/> turns a bare <c>it</c>
    /// into a call, so the subject keyword counts as the expression it becomes;
    /// a bare <c>it</c> that cannot apply is TRULIC2069 or TRULIC2128 at the
    /// <c>it</c>, not a statement.
    /// </summary>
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

    // The AST is a closed set of records; rather than hand-maintain a child
    // walker (which silently goes stale when a node gains a field), enumerate
    // AstNode-typed property values reflectively. The set of properties per type
    // is stable, so it is cached.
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
