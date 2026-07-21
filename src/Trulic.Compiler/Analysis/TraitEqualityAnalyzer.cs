using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Forbids <c>==</c> / <c>!=</c> on a trait-typed operand (#397 case 4).
///
/// <para>A trait lowers to a bare C# interface (<see cref="CodeGen.TraitEmitter"/>)
/// with no declared equality, so a comparison of two trait-typed views would
/// silently degrade to reference equality — a third equality, neither the
/// entity's identity nor structural. Following the #404 fail-closed pattern
/// (<see cref="ComparisonOperatorAnalyzer"/>), the surprising emitted semantics
/// is replaced with a located diagnostic naming the operand's trait. The entity's
/// <c>Equals</c> override remains available host-side; composition must never
/// introduce an equality the author did not declare.</para>
/// </summary>
public static class TraitEqualityAnalyzer
{
    private static readonly HashSet<string> EqualityOperators =
        new(System.StringComparer.Ordinal) { "==", "!=" };

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable table)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (table is null) throw new System.ArgumentNullException(nameof(table));

        var diagnostics = new List<Diagnostic>();

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
                    foreach (var p in func.Params)
                        scope[p.Name] = p.Type.Name;

                    foreach (var check in func.Checks)
                        Walk(check.Condition, scope, table, diagnostics);
                    if (func.Body is not null)
                        Walk(func.Body, scope, table, diagnostics);

                    CheckVerifyRowEquality(func, table, diagnostics);
                    break;
                case ShapeDecl shape:
                    var shapeScope = FieldScope(shape.Fields);
                    WalkChecks(shape.Checks, shapeScope, table, diagnostics);
                    WalkTransitions(shape.Transitions, shapeScope, table, diagnostics);
                    break;
                case EntityDecl entity:
                    var entityScope = FieldScope(entity.Fields);
                    WalkChecks(entity.Checks, entityScope, table, diagnostics);
                    WalkTransitions(entity.Transitions, entityScope, table, diagnostics);
                    break;
            }
        }

        return diagnostics;
    }

    private static Dictionary<string, string> FieldScope(IReadOnlyList<FieldDecl> fields)
    {
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var f in fields)
            scope[f.Name] = f.Type.Name;
        return scope;
    }

    private static void WalkChecks(
        IReadOnlyList<CheckClause> checks,
        Dictionary<string, string> scope,
        SymbolTable table,
        List<Diagnostic> diagnostics)
    {
        foreach (var check in checks)
            Walk(check.Condition, scope, table, diagnostics);
    }

    /// <summary>
    /// Walks every transition arrow's <c>check</c> condition. TransitionEmitter
    /// emits each condition directly into the generated transition method, so a
    /// trait-typed <c>==</c>/<c>!=</c> there compiles to interface reference
    /// equality just like one in a function body (#397 case 4). The scope is the
    /// declaration's fields extended with the transition entry's parameters,
    /// which shadow same-named fields — matching the emitted method signature.
    /// </summary>
    private static void WalkTransitions(
        TransitionsBlock? transitions,
        Dictionary<string, string> fieldScope,
        SymbolTable table,
        List<Diagnostic> diagnostics)
    {
        if (transitions is null)
            return;

        foreach (var entry in transitions.Entries)
        {
            var scope = new Dictionary<string, string>(fieldScope, System.StringComparer.Ordinal);
            foreach (var p in entry.Params)
                scope[p.Name] = p.Type.Name;

            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    Walk(check.Condition, scope, table, diagnostics);
        }
    }

    /// <summary>
    /// Walks an expression/statement tree threading a name → type-name scope so a
    /// trait-typed <c>==</c>/<c>!=</c> operand is recognised. Scope-introducing
    /// nodes each shadow correctly: a block's <c>let</c> bindings are visible only
    /// to later statements in that block (propagating the aliased source type of
    /// an unannotated <c>let x = a</c>); a lambda parameter and a match-arm pattern
    /// binding drop any outer name of the same name, since those locals are not
    /// the outer trait-typed value.
    /// </summary>
    private static void Walk(
        AstNode? node,
        Dictionary<string, string> scope,
        SymbolTable table,
        List<Diagnostic> diagnostics)
    {
        switch (node)
        {
            case null:
                return;

            case Block block:
            {
                // Block-local scope: a `let` is visible to later statements in
                // the same block only. An annotated `let` binds its declared
                // type; an unannotated one propagates the type its initializer
                // resolves to (so `let left = a` aliases a trait-typed `a`);
                // anything else drops the name, shadowing an outer binding with
                // an unknown-typed local.
                var blockScope = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                foreach (var stmt in block.Statements)
                {
                    if (stmt is LetStatement let)
                    {
                        Walk(let.Value, blockScope, table, diagnostics);
                        var bound = let.TypeAnnotation?.Name ?? ResolveTypeName(let.Value, blockScope, table);
                        if (bound is not null)
                            blockScope[let.Name] = bound;
                        else
                            blockScope.Remove(let.Name);
                    }
                    else
                    {
                        Walk(stmt, blockScope, table, diagnostics);
                    }
                }
                Walk(block.TrailingExpr, blockScope, table, diagnostics);
                return;
            }

            case LambdaExpr lambda:
            {
                // A lambda parameter is untyped and shadows any outer binding of
                // the same name — drop it so an outer trait-typed binding does not
                // leak a false positive (e.g. `items.any(x => x == 1)`).
                var inner = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                inner.Remove(lambda.Parameter);
                Walk(lambda.Body, inner, table, diagnostics);
                return;
            }

            case MatchExpr match:
            {
                Walk(match.Subject, scope, table, diagnostics);
                foreach (var arm in match.Arms)
                {
                    // Pattern bindings shadow outer names inside the arm; drop
                    // them so a payload binding is not resolved to an outer
                    // trait-typed value of the same name.
                    var armScope = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                    var bindings = new HashSet<string>(System.StringComparer.Ordinal);
                    CollectPatternBindings(arm.Pattern, bindings);
                    foreach (var name in bindings)
                        armScope.Remove(name);
                    Walk(arm.Guard, armScope, table, diagnostics);
                    Walk(arm.Body, armScope, table, diagnostics);
                }
                return;
            }

            case BinaryExpr b when EqualityOperators.Contains(b.Operator):
            {
                var trait = TraitOperand(b.Left, scope, table) ?? TraitOperand(b.Right, scope, table);
                if (trait is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitOperandEquality,
                        Message(b.Operator, trait),
                        DiagnosticSeverity.Error,
                        b.Location));
                }
                Walk(b.Left, scope, table, diagnostics);
                Walk(b.Right, scope, table, diagnostics);
                return;
            }

            default:
                foreach (var child in AstWalk.Children(node))
                    Walk(child, scope, table, diagnostics);
                return;
        }
    }

    /// <summary>
    /// Collects the names a match-arm pattern binds: the argument identifiers of a
    /// constructor pattern (<c>Just(x)</c>) and the value identifiers of a
    /// named-record destructuring pattern (<c>E.V { Field: x }</c>), recursing
    /// through nested patterns. A bare identifier in pattern position is a variant
    /// name, not a binding, so it is not collected.
    /// </summary>
    private static void CollectPatternBindings(AstNode pattern, HashSet<string> names)
    {
        switch (pattern)
        {
            case CallExpr call:
                foreach (var arg in call.Arguments)
                    CollectBindingOperand(arg, names);
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    if (assignment is FieldAssignment fa)
                        CollectBindingOperand(fa.Value, names);
                break;
        }
    }

    private static void CollectBindingOperand(AstNode operand, HashSet<string> names)
    {
        if (operand is IdentifierExpr id)
        {
            if (id.Name != "_")
                names.Add(id.Name);
        }
        else
        {
            // A nested pattern (e.g. `Just(Some(x))`) binds through recursion.
            CollectPatternBindings(operand, names);
        }
    }

    /// <summary>
    /// A <c>verify</c> / <c>proof</c> / <c>conjecture</c> row's whole-value
    /// equality (<c>(inputs) == value</c>) is carried by
    /// <see cref="VerifyExpectation.ComparisonOp"/>, not a <see cref="BinaryExpr"/>,
    /// so it bypasses the expression walk. When the verified function's success
    /// type is a trait, that comparison lowers to interface reference equality
    /// exactly like a body <c>==</c> — flag it at the row. Only the whole-value
    /// comparison form is affected; an <c>is { … }</c> field-pattern row projects
    /// individual fields and is left alone.
    /// </summary>
    private static void CheckVerifyRowEquality(
        FunctionDecl func, SymbolTable table, List<Diagnostic> diagnostics)
    {
        var successType = ExternContracts.GetSuccessType(func).Name;
        if (table.ResolveType(successType)?.Declaration is not TraitDecl)
            return;

        void CheckRows(IReadOnlyList<VerifyAssertion> assertions)
        {
            foreach (var assertion in assertions)
            {
                var expected = assertion.Expected;
                if (expected.EqualityValue is null || !EqualityOperators.Contains(expected.ComparisonOp))
                    continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitOperandEquality,
                    Message(expected.ComparisonOp, successType),
                    DiagnosticSeverity.Error,
                    assertion.Location));
            }
        }

        foreach (var block in func.VerifyBlocks)
            CheckRows(block.Assertions);
        foreach (var block in func.ProofBlocks)
            CheckRows(block.Assertions);
        foreach (var block in func.ConjectureBlocks)
            CheckRows(block.Assertions);
    }

    /// <summary>
    /// The TRULIC2079 message. A trait can be implemented by a shape or an
    /// entity, so it points at the implementing declaration generally rather than
    /// assuming an entity.
    /// </summary>
    private static string Message(string op, string trait) =>
        $"operator `{op}` is not defined on trait-typed operand (trait `{trait}`) — " +
        "a trait is a structural view with no declared equality, so `==`/`!=` would fall back to " +
        "reference equality. Compare the implementing declaration (the shape or entity) instead";

    /// <summary>
    /// The trait name of a trait-typed operand — a bare identifier or a
    /// field/member access chain whose resolved type is a trait — or null.
    /// </summary>
    private static string? TraitOperand(AstNode node, Dictionary<string, string> scope, SymbolTable table)
    {
        var typeName = ResolveTypeName(node, scope, table);
        if (typeName is null)
            return null;
        return table.ResolveType(typeName)?.Declaration is TraitDecl ? typeName : null;
    }

    private static string? ResolveTypeName(AstNode node, Dictionary<string, string> scope, SymbolTable table)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var t) ? t : null;
            case MemberAccessExpr member:
            {
                var objectType = ResolveTypeName(member.Object, scope, table);
                if (objectType is null)
                    return null;
                // Trait-typed receivers count too: a trait can carry a
                // trait-typed field, so `a.View` off a trait-typed `a` must
                // resolve through TraitDecl.Fields, not only shapes/entities.
                var fields = table.ResolveType(objectType)?.Declaration switch
                {
                    ShapeDecl s => s.Fields,
                    EntityDecl e => e.Fields,
                    TraitDecl tr => tr.Fields,
                    _ => null
                };
                return fields?.FirstOrDefault(f => f.Name == member.MemberName)?.Type.Name;
            }
            default:
                return null;
        }
    }
}
