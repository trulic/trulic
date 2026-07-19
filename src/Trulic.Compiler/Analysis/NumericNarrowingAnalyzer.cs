using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a <c>Decimal</c> division result flowing into an integer-typed
/// position (#531). Trulic's <c>/</c> always yields a <c>Decimal</c> — it never
/// silently truncates — so <c>return a / b</c> in an <c>Integer</c>-returning
/// function, an integer-annotated <c>let</c>, or an integer-typed construction
/// field is a narrowing the author must make explicit. Left implicit it lowered
/// to uncompilable C# (<c>decimal</c> assigned to a <c>long</c>); flagged here it
/// is a located <see cref="DiagnosticCodes.DivisionResultRequiresExplicitRounding"/>
/// pointing at decorated division (<c>… rounded Floor to 0</c>), whose <c>to 0</c>
/// whole-number result is usable where an integer is required.
///
/// <para>
/// The analyzer stands up the minimum numeric-type inference the rule needs: a
/// three-value classification (<see cref="NumericClass.Integer"/> /
/// <see cref="NumericClass.Decimal"/> / <see cref="NumericClass.Unknown"/>) over
/// arithmetic expression forms — literals, <c>/ + - *</c>, unary minus, and
/// decorated division — with <c>/</c> fixed to <see cref="NumericClass.Decimal"/>.
/// Operand-typed inference is deliberately shallow: identifiers, member access,
/// and calls are <see cref="NumericClass.Unknown"/> (not flagged), so this is not
/// a general type engine — it types just enough arithmetic to see a division
/// result reach an integer requirement. A required type is classified by
/// following type aliases (<c>type Quantity: Integer</c>) to their base scalar.
/// </para>
/// </summary>
public static class NumericNarrowingAnalyzer
{
    private enum NumericClass { Unknown, Integer, Decimal }

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (symbols is null) throw new System.ArgumentNullException(nameof(symbols));

        var diagnostics = new List<Diagnostic>();

        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            if (func.Body is not { } body)
                continue;

            // Return sites: every `return <expr>` and the body's trailing
            // expression yield the function's declared (success) return type.
            WalkFunctionBody(body, func.ReturnType, symbols, diagnostics);

            // Construction field-init sites (`Type { Field: <expr> }`) reachable
            // in the body. Seeded from the body block — AstWalk does not descend
            // through declaration nodes, only through the statement/expression
            // tree beneath them.
            WalkForConstructions(body, symbols, diagnostics);
        }

        // Field defaults can also hold a construction with an integer field.
        foreach (var field in module.Declarations.SelectMany(FieldsWithDefaults))
            WalkForConstructions(field.Default!, symbols, diagnostics);

        return diagnostics;
    }

    // -------------------------------------------------------------------------
    // Return / let sites
    // -------------------------------------------------------------------------

    private static void WalkFunctionBody(
        Block body, TypeRef returnType, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        WalkStatementsForReturns(body.Statements, returnType, symbols, diagnostics);

        // The body's trailing expression is the function's return value.
        if (body.TrailingExpr is not null)
            CheckValueAgainstType(body.TrailingExpr, returnType, symbols, diagnostics);
    }

    private static void WalkStatementsForReturns(
        IReadOnlyList<AstNode> statements, TypeRef returnType, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case ReturnStatement ret:
                    CheckValueAgainstType(ret.Value, returnType, symbols, diagnostics);
                    break;
                case LetStatement { TypeAnnotation: { } annotation } let:
                    CheckValueAgainstType(let.Value, annotation, symbols, diagnostics);
                    break;
                case IfStatement ifs:
                    // A `return` nested in either branch still targets the
                    // function's return type; a trailing expression of a
                    // statement-position branch is reached instead through the
                    // enclosing return/let site (as an if-expression value).
                    WalkStatementsForReturns(ifs.ThenBlock.Statements, returnType, symbols, diagnostics);
                    if (ifs.ElseBlock is { } elseBlock)
                        WalkStatementsForReturns(elseBlock.Statements, returnType, symbols, diagnostics);
                    break;
            }
        }
    }

    /// <summary>
    /// Checks a value expression against a required type. If-expression branches
    /// and match-arm bodies each produce the value, so the requirement flows into
    /// them; every other form is tested directly for a narrowing division.
    /// </summary>
    private static void CheckValueAgainstType(
        AstNode value, TypeRef requiredType, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        switch (value)
        {
            case IfExpr ife:
                CheckValueAgainstType(ife.ThenBranch, requiredType, symbols, diagnostics);
                CheckValueAgainstType(ife.ElseBranch, requiredType, symbols, diagnostics);
                return;
            case MatchExpr match:
                foreach (var arm in match.Arms)
                    CheckValueAgainstType(arm.Body, requiredType, symbols, diagnostics);
                return;
            default:
                ReportIfNarrowing(value, requiredType, symbols, diagnostics);
                return;
        }
    }

    // -------------------------------------------------------------------------
    // Construction field-init sites
    // -------------------------------------------------------------------------

    private static void WalkForConstructions(
        AstNode node, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        if (node is ConstructExpr construct)
        {
            var declFields = FieldsOf(construct.Type.Name, symbols);
            if (declFields is not null)
            {
                foreach (var assignment in construct.Assignments)
                {
                    // Root-field assignments (`Field: <expr>`) carry a directly
                    // resolvable declared type; deep paths are left to the
                    // construct-field coercion in codegen.
                    if (assignment.Path.Count != 1)
                        continue;
                    var field = declFields.FirstOrDefault(f => f.Name == assignment.Path[0]);
                    if (field is not null)
                        ReportIfNarrowing(assignment.Value, field.Type, symbols, diagnostics);
                }
            }
        }

        foreach (var child in AstWalk.Children(node))
            WalkForConstructions(child, symbols, diagnostics);
    }

    private static IEnumerable<FieldDecl> FieldsWithDefaults(AstNode decl) =>
        (decl switch
        {
            ShapeDecl s => s.Fields,
            EntityDecl e => e.Fields,
            _ => (IReadOnlyList<FieldDecl>)System.Array.Empty<FieldDecl>(),
        }).Where(f => f.Default is not null);

    private static IReadOnlyList<FieldDecl>? FieldsOf(string typeName, SymbolTable symbols) =>
        symbols.ResolveType(typeName)?.Declaration switch
        {
            ShapeDecl s => s.Fields,
            EntityDecl e => e.Fields,
            _ => null,
        };

    // -------------------------------------------------------------------------
    // Narrowing test
    // -------------------------------------------------------------------------

    private static void ReportIfNarrowing(
        AstNode value, TypeRef requiredType, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        if (ClassifyType(requiredType, symbols) != NumericClass.Integer)
            return;
        if (ClassifyExpr(value) != NumericClass.Decimal)
            return;
        // Require an actual `/` on the value path so the diagnostic (and its
        // rounding fix) is precisely about division, never a bare Decimal.
        if (!ContainsPlainDivision(value))
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DivisionResultRequiresExplicitRounding,
            $"this division produces a Decimal, but a value of type '{requiredType.Format()}' is " +
            "required here; `/` never truncates, so the narrowing must be explicit",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = "convert with decorated division — `… rounded Floor to 0` (truncate toward " +
                   "negative infinity) or `… rounded HalfUp to 0` (nearest); the `to 0` " +
                   "whole-number result is usable where an integer is required",
        });
    }

    /// <summary>The numeric class an arithmetic expression evaluates to.
    /// <c>/</c> is fixed to <see cref="NumericClass.Decimal"/> (Trulic division
    /// never truncates); <c>+ - *</c> widen to Decimal if either operand is
    /// Decimal; decorated `… to 0` division is a whole number (Integer).</summary>
    private static NumericClass ClassifyExpr(AstNode node) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Integer } => NumericClass.Integer,
        LiteralExpr { Kind: LiteralKind.Decimal } => NumericClass.Decimal,
        BinaryExpr { Operator: "/" } => NumericClass.Decimal,
        BinaryExpr { Operator: "+" or "-" or "*" } bin => CombineArithmetic(
            ClassifyExpr(bin.Left), ClassifyExpr(bin.Right)),
        UnaryExpr { Operator: "-" } neg => ClassifyExpr(neg.Operand),
        RoundedDivisionExpr rd =>
            rd.Increment is null && rd.DecimalPlaces == 0 ? NumericClass.Integer : NumericClass.Decimal,
        _ => NumericClass.Unknown,
    };

    private static NumericClass CombineArithmetic(NumericClass left, NumericClass right)
    {
        if (left == NumericClass.Decimal || right == NumericClass.Decimal)
            return NumericClass.Decimal;
        if (left == NumericClass.Integer && right == NumericClass.Integer)
            return NumericClass.Integer;
        return NumericClass.Unknown;
    }

    /// <summary>True when the value-producing path reaches a plain <c>/</c> — a
    /// division whose Decimal result becomes the value (not one consumed by a
    /// call, index, or already-decorated <c>rounded</c> form).</summary>
    private static bool ContainsPlainDivision(AstNode node) => node switch
    {
        BinaryExpr { Operator: "/" } => true,
        BinaryExpr { Operator: "+" or "-" or "*" } bin =>
            ContainsPlainDivision(bin.Left) || ContainsPlainDivision(bin.Right),
        UnaryExpr { Operator: "-" } neg => ContainsPlainDivision(neg.Operand),
        _ => false,
    };

    /// <summary>Classifies a required type by following alias chains
    /// (<c>type Quantity: Integer</c>) to their base scalar. Non-numeric or
    /// unresolvable types are <see cref="NumericClass.Unknown"/>.</summary>
    private static NumericClass ClassifyType(TypeRef type, SymbolTable symbols)
    {
        var name = type.Name;
        // Bounded walk: alias chains are acyclic after DuplicateDeclaration
        // checks, but cap iterations defensively.
        for (var depth = 0; depth < 32; depth++)
        {
            switch (name)
            {
                case "Integer" or "Int64" or "Int32":
                    return NumericClass.Integer;
                case "Decimal":
                    return NumericClass.Decimal;
            }

            if (symbols.ResolveType(name)?.Declaration is TypeAliasDecl alias)
            {
                name = alias.BaseType.Name;
                continue;
            }

            return NumericClass.Unknown;
        }

        return NumericClass.Unknown;
    }
}
