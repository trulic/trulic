using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a <c>Decimal</c> division result flowing into an integer-typed
/// position (#531). Trulic's <c>/</c> always yields a <c>Decimal</c> — it never
/// silently truncates — so a division reaching an integer landing site (an
/// <c>Integer</c>/<c>Int64</c>/<c>Int32</c> return, an integer-annotated
/// <c>let</c>, an integer-typed construction field, or an integer parameter of a
/// call) is a narrowing the author must make explicit. Left implicit it lowered
/// to uncompilable C# (<c>decimal</c> assigned to a <c>long</c>); flagged here it
/// is a located <see cref="DiagnosticCodes.DivisionResultRequiresExplicitRounding"/>
/// pointing at decorated division (<c>… rounded Floor to 0</c>), whose <c>to 0</c>
/// whole-number result is usable where an integer is required.
///
/// <para>
/// <b>Soundness goal.</b> No plain <c>/</c> whose <c>Decimal</c> result lands in
/// an integer-typed position may reach codegen OR the SMT encoder unflagged.
/// Landing sites split by where their required type comes from.
/// <list type="bullet">
///   <item><b>Declaration-typed</b> — the slot's type is a property of the
///   DECLARATION, not of the expression's own surroundings, so it is paired
///   here: a return (walked with the shared <see cref="BlockReturnSemantics"/>
///   rule, so the analyzer sees exactly the expressions the emitter turns into
///   <c>return …;</c>, nested <c>if</c>-expression branches and
///   <c>ExprStatement</c>-wrapped match-arm bodies included), an
///   integer-annotated <c>let</c>, a field default, an <c>example</c> or
///   transition <c>with</c> assignment, and a specification row's implicit
///   input tuple.</item>
///   <item><b>Self-typed</b> — a construction field and a call argument carry
///   their required type on the field / parameter they resolve to, so they are
///   found by walking expressions with no context. That walk rides
///   <see cref="ExpressionRootEnumerator"/>, the owner of "every expression
///   this module carries", so the unlowered <c>proof</c> / <c>conjecture</c>
///   rows and their <c>where</c> filters are inherited rather than re-derived
///   (#839). A field default is walked directly beside it: no emitter lowers
///   one, so it is legitimately not an enumerator root.</item>
/// </list>
/// Bare trailing-expression block values (a block-valued <c>if</c>/match
/// branch) are handled defensively but are not producible from valid source —
/// the parser requires an explicit <c>return</c>.
/// </para>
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

        // Module-local functions, for resolving a call's parameter types (first
        // declaration wins on a duplicate name, matching symbol registration).
        var functionsByName = new Dictionary<string, FunctionDecl>();
        foreach (var f in module.Declarations.OfType<FunctionDecl>())
            if (!functionsByName.ContainsKey(f.Name))
                functionsByName[f.Name] = f;

        var ctx = new Context(symbols, functionsByName, diagnostics);

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    // Return sites: every expression the emitter lowers into
                    // `return …;`, checked against the declared return type.
                    if (func.Body is { } body)
                        WalkReturns(body, func.ReturnType, isReturnPosition: true, ctx);
                    CheckRowInputs(func, ctx);
                    break;

                case ShapeDecl s:
                    WalkStructureMembers(s.Fields, s.Examples, s.Transitions, ctx);
                    break;

                case EntityDecl e:
                    WalkStructureMembers(e.Fields, e.Examples, e.Transitions, ctx);
                    break;
            }
        }

        // Construction-field and call-argument landing sites over every
        // expression the module carries. Riding the shared enumeration is what
        // reaches the surfaces nothing lowers — a `proof` / `conjecture` row and
        // its `where` filter — without this consumer knowing they exist (#839).
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            WalkValueSites(root.Node, ctx);

        return diagnostics;
    }

    /// <summary>
    /// A specification row's implicit input tuple binds positionally to the
    /// enclosing function's parameter slots — the same pairing
    /// <c>ManifestEmitter.BuildFunctionCall</c> lowers and
    /// <c>SmtEncoder.EncodeAssertion</c> encodes — so a division written into an
    /// integer parameter's slot is a narrowing on every row surface. A
    /// <c>verify</c> row is lowered, and Roslyn refuses a <c>decimal</c> in a
    /// <c>long</c>; a <c>proof</c> / <c>conjecture</c> row is not lowered at
    /// all, so the narrowing reached the encoder untyped (#838, #839).
    /// Positional inputs past the declared parameters bind capabilities, and a
    /// <see cref="FieldAssignment"/> input names one by keyword; neither is a
    /// numeric slot.
    /// </summary>
    private static void CheckRowInputs(FunctionDecl func, Context ctx)
    {
        foreach (var block in func.VerifyBlocks)
            CheckAssertionInputs(block.Assertions, func, ctx);
        foreach (var proof in func.ProofBlocks)
            CheckAssertionInputs(proof.Assertions, func, ctx);
        foreach (var conjecture in func.ConjectureBlocks)
            CheckAssertionInputs(conjecture.Assertions, func, ctx);
    }

    private static void CheckAssertionInputs(
        IReadOnlyList<VerifyAssertion> assertions, FunctionDecl func, Context ctx)
    {
        foreach (var assertion in assertions)
        {
            var paramIndex = 0;
            foreach (var input in assertion.Inputs)
            {
                if (input is FieldAssignment)
                    continue;
                if (paramIndex < func.Params.Count)
                    CheckValue(input, func.Params[paramIndex].Type, ctx);
                paramIndex++;
            }
        }
    }

    /// <summary>Threaded state — the symbol table (alias / field / callee
    /// resolution), the module's functions, and the diagnostic sink.</summary>
    private sealed record Context(
        SymbolTable Symbols,
        IReadOnlyDictionary<string, FunctionDecl> Functions,
        List<Diagnostic> Diagnostics);

    // -------------------------------------------------------------------------
    // Return positions (mirrors BlockReturnSemantics / TaintAnalyzer)
    // -------------------------------------------------------------------------

    private static void WalkReturns(Block block, TypeRef returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case ReturnStatement ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;

                case LetStatement { TypeAnnotation: { } annotation } let:
                    CheckValue(let.Value, annotation, ctx);
                    break;

                case IfStatement ifs:
                    // Each branch inherits the enclosing return position: in tail
                    // position the branch's trailing expression is emitted as a
                    // `return …;` (BlockReturnSemantics / EmitBlock).
                    WalkReturns(ifs.ThenBlock, returnType, isReturnPosition, ctx);
                    if (ifs.ElseBlock is { } elseBlock)
                        WalkReturns(elseBlock, returnType, isReturnPosition, ctx);
                    break;

                case ExprStatement { Expression: MatchExpr match } when BlockReturnSemantics.IsStatementShaped(match):
                    WalkMatchReturns(match, returnType, isReturnPosition: true, ctx);
                    break;
            }
        }

        if (block.TrailingExpr is null)
            return;

        // A statement-shaped trailing match lowers to a switch statement whose
        // arms return themselves; every other trailing expression returns its
        // own value.
        if (block.TrailingExpr is MatchExpr trailingMatch && BlockReturnSemantics.IsStatementShaped(trailingMatch))
        {
            WalkMatchReturns(trailingMatch, returnType, isReturnPosition, ctx);
            return;
        }

        if (isReturnPosition)
            CheckValue(block.TrailingExpr, returnType, ctx);
    }

    private static void WalkMatchReturns(MatchExpr match, TypeRef returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var arm in match.Arms)
        {
            switch (arm.Body)
            {
                case Block armBlock:
                    WalkReturns(armBlock, returnType, isReturnPosition, ctx);
                    break;
                case ReturnStatement ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;
                default:
                    // An expression arm of a statement-shaped match lowers to
                    // `case …: return <expr>;` in return position.
                    if (isReturnPosition)
                        CheckValue(arm.Body, returnType, ctx);
                    break;
            }
        }
    }

    /// <summary>
    /// Checks a value expression against a required type. If-expression branches,
    /// match-arm bodies, and a block's trailing expression each produce the
    /// value, so the requirement flows into them; an <c>ExprStatement</c> wrapper
    /// (how a plain match arm body is stored) is unwrapped first; every other form
    /// is tested directly for a narrowing division.
    /// </summary>
    private static void CheckValue(AstNode value, TypeRef requiredType, Context ctx)
    {
        switch (Unwrap(value))
        {
            case IfExpr ife:
                CheckValue(ife.ThenBranch, requiredType, ctx);
                CheckValue(ife.ElseBranch, requiredType, ctx);
                return;
            case MatchExpr match:
                foreach (var arm in match.Arms)
                    CheckValue(arm.Body, requiredType, ctx);
                return;
            case Block block when block.TrailingExpr is not null:
                CheckValue(block.TrailingExpr, requiredType, ctx);
                return;
            case var unwrapped:
                ReportIfNarrowing(unwrapped, requiredType, ctx);
                return;
        }
    }

    /// <summary>Unwraps the <c>ExprStatement</c> a plain match-arm body is stored
    /// in, so its inner expression is classified rather than the wrapper.</summary>
    private static AstNode Unwrap(AstNode node) =>
        node is ExprStatement es ? Unwrap(es.Expression) : node;

    // -------------------------------------------------------------------------
    // Shape / entity member landing sites: field defaults, example assignments,
    // and transition `with` updates all assign into the declaring type's fields.
    // -------------------------------------------------------------------------

    private static void WalkStructureMembers(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<ExampleBlock> examples,
        TransitionsBlock? transitions,
        Context ctx)
    {
        // Field defaults narrow to the field's own type. No parser production
        // fills `FieldDecl.Default` today and no emitter lowers one, so it is
        // not an expression root; the branch stands so the position is covered
        // the day the parser starts producing it.
        foreach (var field in fields)
        {
            if (field.Default is not { } def)
                continue;
            CheckValue(def, field.Type, ctx);
            WalkValueSites(def, ctx);
        }

        foreach (var example in examples)
            foreach (var assignment in example.Assignments)
                CheckFieldAssignment(assignment, fields, ctx);

        if (transitions is not null)
        {
            foreach (var update in transitions.Entries
                         .SelectMany(e => e.Arrows)
                         .SelectMany(a => a.WithUpdates))
            {
                CheckFieldAssignment(update, fields, ctx);
            }
        }
    }

    /// <summary>Checks a field assignment (an example row or a transition
    /// <c>with</c> update) against the declared field's type. Deep-path
    /// assignments (<c>a.b: …</c>) are left to codegen's construct-field
    /// coercion, matching the construction-field handling; the value's own
    /// construction / call landing sites are reached by the shared sweep.</summary>
    private static void CheckFieldAssignment(
        FieldAssignment assignment, IReadOnlyList<FieldDecl> fields, Context ctx)
    {
        if (assignment.Path.Count == 1 &&
            fields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field)
        {
            CheckValue(assignment.Value, field.Type, ctx);
        }
    }

    // -------------------------------------------------------------------------
    // Construction-field and call-argument landing sites
    // -------------------------------------------------------------------------

    private static void WalkValueSites(AstNode node, Context ctx)
    {
        switch (node)
        {
            case ConstructExpr construct:
            {
                var declFields = FieldsOf(construct.Type.Name, ctx.Symbols);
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
                            CheckValue(assignment.Value, field.Type, ctx);
                    }
                }
                break;
            }

            case CallExpr call when ResolveCallee(call.Target, ctx) is { } callee
                                    && callee.Params.Count == call.Arguments.Count:
            {
                for (var i = 0; i < call.Arguments.Count; i++)
                    CheckValue(call.Arguments[i], callee.Params[i].Type, ctx);
                break;
            }
        }

        foreach (var child in AstWalk.Children(node))
            WalkValueSites(child, ctx);
    }

    /// <summary>Resolves a call target to its declaring function (module-local
    /// first, then imported / alias-qualified). Non-function targets — variant
    /// constructors, intrinsics, unresolved names — return <c>null</c> and are
    /// not argument-checked.</summary>
    private static FunctionDecl? ResolveCallee(AstNode target, Context ctx)
    {
        switch (target)
        {
            case IdentifierExpr id:
                if (ctx.Functions.TryGetValue(id.Name, out var local))
                    return local;
                return ctx.Symbols.ResolveFunction(id.Name)?.Declaration as FunctionDecl;

            case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
            {
                var name = qid.Parts[^1];
                var qualifier = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
                if (ctx.Symbols.ResolveFunction(qualifier + "." + name)?.Declaration is FunctionDecl direct)
                    return direct;
                var last = qid.Parts[^2];
                return ctx.Symbols.ResolveFunction(last + "." + name)?.Declaration as FunctionDecl;
            }

            default:
                return null;
        }
    }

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

    private static void ReportIfNarrowing(AstNode value, TypeRef requiredType, Context ctx)
    {
        if (ClassifyType(requiredType, ctx.Symbols) != NumericClass.Integer)
            return;
        if (ClassifyExpr(value) != NumericClass.Decimal)
            return;
        // Require an actual `/` on the value path so the diagnostic (and its
        // rounding fix) is precisely about division, never a bare Decimal.
        if (!ContainsPlainDivision(value))
            return;

        ctx.Diagnostics.Add(new Diagnostic(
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
