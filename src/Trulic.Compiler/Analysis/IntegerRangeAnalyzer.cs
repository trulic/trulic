using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Flags <c>check</c> comparisons whose integer literal lies outside the
/// runtime range of the bounded-integer operand it is compared against (#372).
///
/// <para>The verification tiers reason over unbounded mathematical ℤ, but
/// codegen lowers <c>Integer</c>/<c>Int64</c> to <c>long</c> and <c>Int32</c>
/// to <c>int</c> with checked arithmetic. A constraint like
/// <c>check value &gt; 9223372036854775807 rejects TooSmall</c> therefore looks
/// satisfiable to the prover yet is dead in the emitted code — no <c>long</c>
/// can exceed <c>long.MaxValue</c>, so the check rejects every value. This
/// analyzer closes that gap by reporting a literal that is out of the operand's
/// range, or a boundary comparison that can never hold, at the source location
/// rather than letting it ship as silently-dead generated code.</para>
/// </summary>
public static class IntegerRangeAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, [module]);

    /// <summary>
    /// Analyze <paramref name="module"/>'s checks, resolving alias base types
    /// across <paramref name="allModules"/> so an imported bounded-integer alias
    /// (e.g. a <c>Quantity: Integer</c> from another module used as a parameter
    /// type) is still recognised — otherwise the same dead bounded-integer
    /// constraint escapes whenever the alias is declared in a different module.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        // Build the alias map across every module, keyed by the alias's short
        // name (imports bring the name into scope unqualified or aliased; either
        // way the type reference resolves by short name). Built defensively:
        // duplicate declarations are reported as TRULIC2003 in an earlier phase
        // but remain in the AST, and this analyzer runs unconditionally —
        // `ToDictionary` would throw on the duplicate key and crash the compiler
        // instead of letting the diagnostic surface. Last-wins is fine; the
        // duplicate is already an error.
        var aliasBase = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var m in allModules)
            foreach (var a in m.Declarations.OfType<TypeAliasDecl>())
                aliasBase[a.Name] = a.BaseType.Name;

        var diagnostics = new List<Diagnostic>();
        var context = new Context(ModuleAnalysis.BuildWithoutCallReturnTypes(module, allModules), aliasBase);

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl alias:
                    // The implicit subject of a constrained-alias check is the
                    // `value` binding, typed as the alias's base.
                    var aliasScope = new Dictionary<string, string>(System.StringComparer.Ordinal)
                    {
                        ["value"] = alias.BaseType.Name,
                    };
                    var aliasTypes = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal)
                    {
                        ["value"] = alias.BaseType,
                    };
                    WalkChecks(alias.Checks, aliasScope, aliasTypes, context, diagnostics);
                    break;
                case ShapeDecl shape:
                    WalkChecks(shape.Checks, FieldScope(shape.Fields), FieldTypes(shape.Fields), context, diagnostics);
                    break;
                case EntityDecl entity:
                    WalkChecks(entity.Checks, FieldScope(entity.Fields), FieldTypes(entity.Fields), context, diagnostics);
                    break;
                case FunctionDecl func:
                    var paramScope = new Dictionary<string, string>(System.StringComparer.Ordinal);
                    var paramTypes = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
                    foreach (var p in func.Params)
                    {
                        paramScope[p.Name] = p.Type.Name;
                        paramTypes[p.Name] = p.Type;
                    }
                    WalkChecks(func.Checks, paramScope, paramTypes, context, diagnostics);
                    break;
            }
        }

        return diagnostics;
    }

    /// <summary>The binder's facts and the alias map one module's walk reads.</summary>
    private sealed record Context(ModuleAnalysis Analysis, IReadOnlyDictionary<string, string> AliasBase);

    private static Dictionary<string, string> FieldScope(IReadOnlyList<FieldDecl> fields)
    {
        // Defensive against duplicate field names (reported elsewhere); see the
        // alias-map note in Analyze.
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var f in fields)
            scope[f.Name] = f.Type.Name;
        return scope;
    }

    /// <summary>The fields' declared types, which type a callback's
    /// parameter: the element of a <c>List&lt;Int32&gt;</c> and the entry of a
    /// <c>Map&lt;String, Int32&gt;</c> (#1150).</summary>
    private static Dictionary<string, TypeRef> FieldTypes(IReadOnlyList<FieldDecl> fields)
    {
        var types = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        foreach (var f in fields)
            types[f.Name] = f.Type;
        return types;
    }

    private static string ResolveBase(string typeName, IReadOnlyDictionary<string, string> aliasBase)
    {
        // The alias map is keyed by short name; a qualified reference
        // (`Lib.Quantity`) resolves through its last segment.
        var current = ShortName(typeName);
        // TRULIC2127 refuses a cycle, but this phase still runs on the refused
        // module, so the depth cap ends the walk.
        for (int i = 0; i < 64 && aliasBase.TryGetValue(current, out var next); i++)
            current = ShortName(next);
        return current;
    }

    private static string ShortName(string typeName)
    {
        // A malformed declaration can carry a type whose name is null (the
        // parser recovers rather than dropping it) and this analyzer runs over
        // modules that already hold parse errors. It names nothing, and the
        // empty spelling matches no alias and no integer type, so every caller
        // below declines on it.
        if (string.IsNullOrEmpty(typeName)) return "";
        var dot = typeName.LastIndexOf('.');
        return dot < 0 ? typeName : typeName.Substring(dot + 1);
    }

    private static void WalkChecks(
        IReadOnlyList<CheckClause> checks,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        Context context,
        List<Diagnostic> diagnostics)
    {
        // Thread the check's optional label (#210) so a diagnostic about a
        // labelled check names it (`check 'within-cap' …`) rather than pointing
        // only at a line.
        // Each comparison is typed against the binder's scope AT that site, so
        // a lambda parameter or an arm or row binder that shadows a field or
        // parameter carries its own type, and an untypable binder declines.
        foreach (var check in checks)
        {
            if (check.Condition is null) continue;
            var sites = BoundSites.Collect(
                check.Condition, scope, context.Analysis, System.Array.Empty<PathGuard>(),
                node => node is BinaryExpr b && IsComparison(b.Operator), baseTypes: types);
            foreach (var site in sites)
                CheckComparison((BinaryExpr)site.Node, site.Scope, context, diagnostics, check.Label);
        }
    }

    private static bool IsComparison(string op) =>
        op is ">" or ">=" or "<" or "<=" or "==" or "!=";

    private static void CheckComparison(
        BinaryExpr b, IReadOnlyDictionary<string, string> scope, Context context,
        List<Diagnostic> diagnostics, string? label)
    {
        // Recognise `operand OP literal` or `literal OP operand`, normalising so the
        // bounded-integer operand is on the left.
        if (TryOperand(b.Left, scope, context, out var name, out var typeName) && IsIntegerLiteral(b.Right, out var lit))
        {
            Evaluate(name, typeName, b.Operator, lit, b, diagnostics, label);
        }
        else if (TryOperand(b.Right, scope, context, out name, out typeName) && IsIntegerLiteral(b.Left, out lit))
        {
            Evaluate(name, typeName, Mirror(b.Operator), lit, b, diagnostics, label);
        }
    }

    /// <summary>
    /// A bounded-integer operand: a PATH — a bare name, a dotted field path
    /// (<c>Inner.Count</c>) or a member access (<c>o.Count</c>) — that the binder
    /// types, through its alias chain, to <c>Integer</c>, <c>Int64</c> or
    /// <c>Int32</c>. Arithmetic declines: the shared typer types a mixed-width
    /// sum by its left operand (#1120), and an overflowing sum is not a dead check.
    /// </summary>
    private static bool TryOperand(
        AstNode node, IReadOnlyDictionary<string, string> scope, Context context,
        out string name, out string typeName)
    {
        name = "";
        typeName = "";
        var operand = ExpressionTypes.PeelValueAccess(node, scope, context.Analysis);
        if (operand is not (IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr)) return false;
        if (ExpressionTypes.TypeNameOf(operand, scope, context.Analysis) is not { } declared)
            return false;
        var resolved = ResolveBase(declared, context.AliasBase);
        if (!IsBoundedInteger(resolved)) return false;
        name = TrulicExpressionFormatter.Format(operand);
        typeName = resolved;
        return true;
    }

    private static bool IsIntegerLiteral(AstNode node, out BigInteger value)
    {
        value = default;
        // A negative literal parses as unary minus over a positive literal;
        // unwrap it so `value < -9223372036854775809` is recognised.
        if (node is UnaryExpr { Operator: "-" } neg)
        {
            if (IsIntegerLiteral(neg.Operand, out var inner))
            {
                value = -inner;
                return true;
            }
            return false;
        }
        if (node is LiteralExpr { Kind: LiteralKind.Integer } lit
            && BigInteger.TryParse(lit.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    private static bool IsBoundedInteger(string typeName) =>
        typeName is "Integer" or "Int64" or "Int32";

    private static (BigInteger Lo, BigInteger Hi) RangeOf(string typeName) => typeName switch
    {
        "Int32" => (int.MinValue, int.MaxValue),
        // Integer is the 64-bit default; Int64 its explicit spelling.
        _ => (long.MinValue, long.MaxValue),
    };

    private static string Mirror(string op) => op switch
    {
        ">" => "<",
        ">=" => "<=",
        "<" => ">",
        "<=" => ">=",
        _ => op, // == and != are symmetric
    };

    private static void Evaluate(
        string name, string typeName, string op, BigInteger lit, BinaryExpr site,
        List<Diagnostic> diagnostics, string? label)
    {
        var (lo, hi) = RangeOf(typeName);
        // A labelled check is named in the diagnostic (#210); the location
        // column is unchanged.
        var checkRef = label is null ? "check" : $"check '{label}'";

        if (lit > hi || lit < lo)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntegerCheckOutOfRange,
                $"{checkRef} compares `{name}` (type `{typeName}`, range [{lo}, {hi}]) against `{lit}`, " +
                $"which is outside that range — the comparison is constant in the emitted code and the constraint is dead",
                DiagnosticSeverity.Warning,
                site.Location));
            return;
        }

        // Boundary comparisons that can never hold even though the literal is in
        // range: `name > MAX` and `name < MIN`.
        var dead = (op == ">" && lit == hi) || (op == "<" && lit == lo);
        if (dead)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntegerCheckOutOfRange,
                $"{checkRef} `{name} {op} {lit}` can never hold for type `{typeName}` (range [{lo}, {hi}]) — " +
                $"the constraint is dead in the emitted code",
                DiagnosticSeverity.Warning,
                site.Location));
        }
    }
}
