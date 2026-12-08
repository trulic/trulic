using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Trulic.Verification.Smt.Ir;

/// <summary>
/// Fast, single-pass SMT-LIB2 serializer for managed <see cref="Expr"/> DAGs.
/// Uses reference-counted <c>let</c> bindings to prevent exponential blowup on shared subterms,
/// and expands Trulic's native <see cref="ExprKind.HeldExactly"/> node only on the Z3 path.
/// </summary>
internal static class SmtLib2Emitter
{
    private static readonly string[] DecimalScaleLiterals = BuildDecimalScaleLiterals();
    private const string DecimalMantissaLiteral = "79228162514264337593543950335.0";

    private static readonly HashSet<string> ReservedKeywords = new(StringComparer.Ordinal)
    {
        "!", "_", "as", "BINARY", "DECIMAL", "exists", "HEXADECIMAL", "forall", "let", "match",
        "NUMERAL", "par", "STRING", "assert", "check-sat", "check-sat-assuming", "declare-const",
        "declare-datatype", "declare-datatypes", "declare-fun", "declare-sort", "define-fun",
        "define-fun-rec", "define-funs-rec", "define-sort", "echo", "exit", "get-assertions",
        "get-assignment", "get-info", "get-model", "get-option", "get-proof", "get-unsat-assumptions",
        "get-unsat-core", "get-value", "pop", "push", "reset", "reset-assertions", "set-info",
        "set-logic", "set-option", "true", "false", "and", "or", "not", "xor", "ite", "distinct",
        "div", "mod", "abs", "to_real", "to_int", "is_int", "Int", "Real", "Bool", "Seq",
    };

    private static string[] BuildDecimalScaleLiterals()
    {
        var arr = new string[29];
        var p = BigInteger.One;
        for (var k = 0; k < arr.Length; k++, p *= 10)
            arr[k] = p.ToString(CultureInfo.InvariantCulture) + ".0";
        return arr;
    }

    public static string FormatSymbol(string name)
    {
        if (IsSimpleSymbol(name)) return name;
        return "|" + name.Replace("|", "_", StringComparison.Ordinal).Replace("\\", "_", StringComparison.Ordinal) + "|";
    }

    private static bool IsSimpleSymbol(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (char.IsAsciiDigit(name[0])) return false;
        if (ReservedKeywords.Contains(name)) return false;
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsAsciiLetterOrDigit(c)) continue;
            if (c is '~' or '!' or '@' or '$' or '%' or '^' or '&' or '*' or '_' or '-' or '+' or '=' or '<' or '>' or '.' or '?' or '/')
                continue;
            return false;
        }
        return true;
    }

    public static string EmitExpr(Expr expr)
    {
        // Fast path for atomic expressions (very hot for RemoteModel.Eval / UnsatCore keys).
        switch (expr.Kind)
        {
            case ExprKind.Const:
                return FormatSymbol(expr.FuncDecl.Name.Name);
            case ExprKind.True:
                return "true";
            case ExprKind.False:
                return "false";
            case ExprKind.IntNum:
                return ((IntNum)expr).Value.ToSmtLib2Int();
            case ExprKind.RatNum:
                return ((RatNum)expr).Value.ToSmtLib2Real();
        }
        var sb = new StringBuilder(64);
        EmitExprWithLets(expr, sb);
        return sb.ToString();
    }

    /// <summary>
    /// Emits a complete SMT-LIB2 script containing declarations for all sorts and uninterpreted
    /// functions reachable from <paramref name="assertions"/> and <paramref name="extraRoots"/>,
    /// followed by <c>(assert ...)</c> for each assertion.
    /// </summary>
    public static string EmitQuery(
        IReadOnlyList<BoolExpr> assertions,
        IReadOnlyList<Expr>? extraRoots = null,
        bool includeReflexiveExtraAssertions = false)
    {
        var sorts = new List<UninterpretedSort>();
        var seenSorts = new HashSet<string>(StringComparer.Ordinal);
        var decls = new List<FuncDecl>();
        var seenDecls = new HashSet<uint>();
        var visited = new HashSet<uint>();
        var stack = new Stack<Expr>();

        void SeedSort(Sort sort)
        {
            if (sort is UninterpretedSort u && seenSorts.Add(u.Name.Name))
                sorts.Add(u);
            else if (sort is SeqSort seq)
                SeedSort(seq.ElementSort);
        }

        void Walk(Expr root)
        {
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!visited.Add(node.Id)) continue;
                SeedSort(node.Sort);
                if (node.Kind is ExprKind.Const or ExprKind.App && node.FuncDecl.IsUninterpreted)
                {
                    var d = node.FuncDecl;
                    if (seenDecls.Add(d.Id))
                    {
                        decls.Add(d);
                        for (var i = 0; i < d.Domain.Length; i++) SeedSort(d.Domain[i]);
                        SeedSort(d.Range);
                    }
                }
                for (var i = node.Args.Length - 1; i >= 0; i--)
                    stack.Push(node.Args[i]);
            }
        }

        for (var i = 0; i < assertions.Count; i++) Walk(assertions[i]);
        if (extraRoots is not null)
        {
            for (var i = 0; i < extraRoots.Count; i++) Walk(extraRoots[i]);
        }

        var sb = new StringBuilder(256 + assertions.Count * 48);
        for (var i = 0; i < sorts.Count; i++)
        {
            sb.Append("(declare-sort ").Append(FormatSymbol(sorts[i].Name.Name)).Append(" 0)\n");
        }
        for (var i = 0; i < decls.Count; i++)
        {
            var d = decls[i];
            sb.Append("(declare-fun ").Append(FormatSymbol(d.Name.Name)).Append(" (");
            for (var j = 0; j < d.Domain.Length; j++)
            {
                if (j > 0) sb.Append(' ');
                sb.Append(d.Domain[j]);
            }
            sb.Append(") ").Append(d.Range).Append(")\n");
        }

        for (var i = 0; i < assertions.Count; i++)
        {
            sb.Append("(assert ");
            EmitExprWithLets(assertions[i], sb);
            sb.Append(")\n");
        }

        if (includeReflexiveExtraAssertions && extraRoots is not null)
        {
            var emitted = new HashSet<uint>();
            for (var i = 0; i < extraRoots.Count; i++)
            {
                var root = extraRoots[i];
                if (!emitted.Add(root.Id)) continue;
                sb.Append("(assert (= ");
                EmitExprWithLets(root, sb);
                sb.Append(' ');
                EmitExprWithLets(root, sb);
                sb.Append("))\n");
            }
        }

        return sb.ToString();
    }

    private static void EmitExprWithLets(Expr root, StringBuilder sb)
    {
        // Count references to compound subterms so shared DAG nodes become (let ((a!k ...)) ...).
        var counts = new Dictionary<uint, int>();
        var order = new List<Expr>();
        CountRefs(root, counts, order);

        var letNames = new Dictionary<uint, string>();
        var letNodes = new List<(string Name, Expr Node)>();
        for (var i = 0; i < order.Count; i++)
        {
            var node = order[i];
            if (node.Id == root.Id) continue;
            if (counts[node.Id] > 1 && IsWorthSharing(node))
            {
                var name = $"a!{letNodes.Count + 1}";
                letNames[node.Id] = name;
                letNodes.Add((name, node));
            }
        }

        for (var i = 0; i < letNodes.Count; i++)
        {
            sb.Append("(let ((").Append(letNodes[i].Name).Append(' ');
            EmitNode(letNodes[i].Node, sb, letNames, ignoreSelfLet: true);
            sb.Append(")) ");
        }

        EmitNode(root, sb, letNames, ignoreSelfLet: true);

        for (var i = 0; i < letNodes.Count; i++)
            sb.Append(')');
    }

    private static bool IsWorthSharing(Expr node) =>
        node.Kind is not (ExprKind.True or ExprKind.False or ExprKind.IntNum or ExprKind.RatNum or ExprKind.Const);

    private static void CountRefs(Expr root, Dictionary<uint, int> counts, List<Expr> postOrder)
    {
        // Iterative post-order traversal to avoid stack overflow on deep expression trees.
        var stack = new Stack<(Expr Node, bool Expanded)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            var (node, expanded) = stack.Pop();
            if (expanded)
            {
                postOrder.Add(node);
                continue;
            }
            if (counts.TryGetValue(node.Id, out var c))
            {
                counts[node.Id] = c + 1;
                continue;
            }
            counts[node.Id] = 1;
            if (node.Args.Length == 0)
            {
                postOrder.Add(node);
                continue;
            }
            stack.Push((node, true));
            for (var i = node.Args.Length - 1; i >= 0; i--)
                stack.Push((node.Args[i], false));
        }
    }

    private static void EmitNode(Expr node, StringBuilder sb, Dictionary<uint, string> letNames, bool ignoreSelfLet)
    {
        if (!ignoreSelfLet && letNames.TryGetValue(node.Id, out var alias))
        {
            sb.Append(alias);
            return;
        }

        switch (node.Kind)
        {
            case ExprKind.True:
                sb.Append("true");
                return;
            case ExprKind.False:
                sb.Append("false");
                return;
            case ExprKind.IntNum:
                sb.Append(((IntNum)node).Value.ToSmtLib2Int());
                return;
            case ExprKind.RatNum:
                sb.Append(((RatNum)node).Value.ToSmtLib2Real());
                return;
            case ExprKind.Const:
                sb.Append(FormatSymbol(node.FuncDecl.Name.Name));
                return;
            case ExprKind.App:
                if (node.Args.Length == 0)
                {
                    sb.Append(FormatSymbol(node.FuncDecl.Name.Name));
                    return;
                }
                sb.Append('(').Append(FormatSymbol(node.FuncDecl.Name.Name));
                EmitArgs(node.Args, sb, letNames);
                sb.Append(')');
                return;
            case ExprKind.HeldExactly:
                EmitHeldExactly(node.Args[0], sb, letNames);
                return;
            case ExprKind.UnaryMinus:
                sb.Append("(- ");
                EmitNode(node.Args[0], sb, letNames, false);
                sb.Append(')');
                return;
            case ExprKind.Not:
                EmitOp("not", node.Args, sb, letNames);
                return;
            case ExprKind.And:
                EmitOp("and", node.Args, sb, letNames);
                return;
            case ExprKind.Or:
                EmitOp("or", node.Args, sb, letNames);
                return;
            case ExprKind.Implies:
                EmitOp("=>", node.Args, sb, letNames);
                return;
            case ExprKind.Iff:
            case ExprKind.Eq:
                EmitOp("=", node.Args, sb, letNames);
                return;
            case ExprKind.Distinct:
                EmitOp("distinct", node.Args, sb, letNames);
                return;
            case ExprKind.Ite:
                EmitOp("ite", node.Args, sb, letNames);
                return;
            case ExprKind.Add:
                EmitOp("+", node.Args, sb, letNames);
                return;
            case ExprKind.Sub:
                EmitOp("-", node.Args, sb, letNames);
                return;
            case ExprKind.Mul:
                EmitOp("*", node.Args, sb, letNames);
                return;
            case ExprKind.Div:
                EmitOp(node.IsReal ? "/" : "div", node.Args, sb, letNames);
                return;
            case ExprKind.Mod:
                EmitOp("mod", node.Args, sb, letNames);
                return;
            case ExprKind.Lt:
                EmitOp("<", node.Args, sb, letNames);
                return;
            case ExprKind.Le:
                EmitOp("<=", node.Args, sb, letNames);
                return;
            case ExprKind.Gt:
                EmitOp(">", node.Args, sb, letNames);
                return;
            case ExprKind.Ge:
                EmitOp(">=", node.Args, sb, letNames);
                return;
            case ExprKind.Int2Real:
                EmitOp("to_real", node.Args, sb, letNames);
                return;
            case ExprKind.Real2Int:
                EmitOp("to_int", node.Args, sb, letNames);
                return;
            case ExprKind.IsInt:
                EmitOp("is_int", node.Args, sb, letNames);
                return;
            case ExprKind.SeqLength:
                EmitOp("seq.len", node.Args, sb, letNames);
                return;
            case ExprKind.SeqExtract:
                EmitOp("seq.extract", node.Args, sb, letNames);
                return;
            default:
                throw new InvalidOperationException($"Unsupported SMT IR node kind: {node.Kind}");
        }
    }

    private static void EmitOp(string op, Expr[] args, StringBuilder sb, Dictionary<uint, string> letNames)
    {
        sb.Append('(').Append(op);
        EmitArgs(args, sb, letNames);
        sb.Append(')');
    }

    private static void EmitArgs(Expr[] args, StringBuilder sb, Dictionary<uint, string> letNames)
    {
        for (var i = 0; i < args.Length; i++)
        {
            sb.Append(' ');
            EmitNode(args[i], sb, letNames, false);
        }
    }

    private static void EmitHeldExactly(Expr inner, StringBuilder sb, Dictionary<uint, string> letNames)
    {
        // Avoid repeating a compound inner term 87 times by binding it once with let.
        string termRef;
        var wrapLet = false;
        if (inner.Kind == ExprKind.Const)
        {
            termRef = FormatSymbol(inner.FuncDecl.Name.Name);
        }
        else if (letNames.TryGetValue(inner.Id, out var existing))
        {
            termRef = existing;
        }
        else
        {
            termRef = $"__dec!{inner.Id}";
            wrapLet = true;
            sb.Append("(let ((").Append(termRef).Append(' ');
            EmitNode(inner, sb, letNames, false);
            sb.Append(")) ");
        }

        sb.Append("(or");
        for (var k = 0; k < DecimalScaleLiterals.Length; k++)
        {
            if (k == 0)
            {
                sb.Append(" (and (is_int ").Append(termRef)
                  .Append(") (<= ").Append(termRef).Append(' ').Append(DecimalMantissaLiteral)
                  .Append(") (>= ").Append(termRef).Append(" (- ").Append(DecimalMantissaLiteral).Append(")))");
            }
            else
            {
                var scaleVar = $"__ds{k}!{inner.Id}";
                sb.Append(" (let ((").Append(scaleVar).Append(" (* ").Append(termRef).Append(' ').Append(DecimalScaleLiterals[k])
                  .Append("))) (and (is_int ").Append(scaleVar)
                  .Append(") (<= ").Append(scaleVar).Append(' ').Append(DecimalMantissaLiteral)
                  .Append(") (>= ").Append(scaleVar).Append(" (- ").Append(DecimalMantissaLiteral).Append("))))");
            }
        }
        sb.Append(')');

        if (wrapLet) sb.Append(')');
    }
}
