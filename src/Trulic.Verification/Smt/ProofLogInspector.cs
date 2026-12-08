using Microsoft.Z3;

namespace Trulic.Verification.Smt;

internal enum ProofLogInspectionFailure
{
    None,
    UnsafeOrMalformedCommand,
    QueryParseFailed,
    ProofParseFailed,
    MissingAssumption,
    ForeignAssumption,
    MissingContradiction
}

internal sealed record ProofLogInspectionResult(
    ProofLogInspectionFailure Failure,
    int AssumptionCount,
    bool HasEmptyInference);

internal static class ProofLogInspector
{
    public static ProofLogInspectionResult Inspect(string queryPath, string proofLogPath)
    {
        // Z3's native file reader opens an inheritable handle that a concurrently started child process keeps.
        var proofLog = File.ReadAllText(proofLogPath);
        if (!ProofLogCommandValidator.IsAllowed(proofLog))
            return Failed(ProofLogInspectionFailure.UnsafeOrMalformedCommand);

        using var context = new Context();

        BoolExpr[] assertions;
        try
        {
            assertions = context.ParseSMTLIB2String(File.ReadAllText(queryPath));
        }
        catch (Z3Exception)
        {
            return Failed(ProofLogInspectionFailure.QueryParseFailed);
        }

        var queryOrigins = new HashSet<Expr>();
        foreach (var assertion in assertions)
            AddSafeOrigins(context, assertion, queryOrigins);

        var folded = new Dictionary<Expr, Expr>();
        var allowedOrigins = queryOrigins.Select(origin => FoldNumerals(origin, folded)).ToHashSet();

        var assumptionCount = 0;
        var hasForeignAssumption = false;
        var hasEmptyInference = false;
        using var solver = SolverBounds.NewParsingSolver(context);
        using var callback = new OnClause(solver, (proof, clause) =>
        {
            var proofName = proof.ToString();
            if (proofName == "assumption")
            {
                var literals = clause.ToExprArray().Cast<BoolExpr>().ToArray();
                var origin = literals.Length == 1 ? literals[0] : context.MkOr(literals);
                var matchesQuery = allowedOrigins.Contains(FoldNumerals(origin, folded));
                if (!matchesQuery && origin.IsNot && origin.Args is [var operand] && operand.IsFalse)
                    return;

                assumptionCount++;
                hasForeignAssumption |= !matchesQuery;
                return;
            }

            if (proofName != "del" && clause.Size == 0)
                hasEmptyInference = true;
        });

        try
        {
            solver.FromString(proofLog);
        }
        catch (Z3Exception)
        {
            return new(ProofLogInspectionFailure.ProofParseFailed, assumptionCount, hasEmptyInference);
        }

        if (assumptionCount == 0)
            return new(ProofLogInspectionFailure.MissingAssumption, assumptionCount, hasEmptyInference);

        if (hasForeignAssumption)
            return new(ProofLogInspectionFailure.ForeignAssumption, assumptionCount, hasEmptyInference);

        return hasEmptyInference
            ? new(ProofLogInspectionFailure.None, assumptionCount, hasEmptyInference)
            : new(ProofLogInspectionFailure.MissingContradiction, assumptionCount, hasEmptyInference);
    }

    private static ProofLogInspectionResult Failed(ProofLogInspectionFailure failure) => new(failure, 0, false);

    // Proof replay can fold these numerals before the callback sees the clause.
    private static Expr FoldNumerals(Expr root, Dictionary<Expr, Expr> folded)
    {
        var pending = new Stack<(Expr Term, Expr[]? Arguments)>();
        pending.Push((root, null));
        while (pending.TryPop(out var frame))
        {
            var (term, arguments) = frame;
            if (folded.ContainsKey(term))
                continue;

            if (arguments is null)
            {
                if (!term.IsApp || term.NumArgs == 0)
                {
                    folded.Add(term, term);
                    continue;
                }

                arguments = term.Args;
                pending.Push((term, arguments));
                foreach (var argument in arguments)
                    pending.Push((argument, null));
                continue;
            }

            var changed = false;
            for (var index = 0; index < arguments.Length; index++)
            {
                var argument = folded[arguments[index]];
                changed |= argument != arguments[index];
                arguments[index] = argument;
            }

            var declaration = term.FuncDecl;
            var rebuilt = changed ? declaration.Apply(arguments) : term;
            var canFold = declaration.DeclKind switch
            {
                Z3_decl_kind.Z3_OP_UMINUS or Z3_decl_kind.Z3_OP_TO_REAL or Z3_decl_kind.Z3_OP_TO_INT
                    or Z3_decl_kind.Z3_OP_ADD or Z3_decl_kind.Z3_OP_MUL or Z3_decl_kind.Z3_OP_SUB
                    => arguments.All(argument => argument is IntNum or RatNum),
                Z3_decl_kind.Z3_OP_DIV => arguments is [RatNum, RatNum { BigIntNumerator.IsZero: false }],
                _ => false
            };
            folded.Add(term, canFold ? rebuilt.Simplify() : rebuilt);
        }

        return folded[root];
    }

    private static void AddSafeOrigins(Context context, Expr expression, HashSet<Expr> origins)
    {
        if (!origins.Add(expression))
            return;

        if (expression.IsAnd)
        {
            foreach (var argument in expression.Args)
                AddSafeOrigins(context, argument, origins);
        }

        if (!expression.IsNot)
            return;

        var inner = expression.Args[0];
        if (inner.IsImplies)
        {
            AddSafeOrigins(context, inner.Args[0], origins);
            AddSafeOrigins(context, context.MkNot((BoolExpr)inner.Args[1]), origins);
        }

        if (inner.IsOr)
        {
            foreach (var argument in inner.Args)
                AddSafeOrigins(context, context.MkNot((BoolExpr)argument), origins);
        }

        if (inner.IsAnd)
        {
            var negatedArguments = inner.Args.Select(argument => context.MkNot((BoolExpr)argument)).ToArray();
            AddSafeOrigins(context, context.MkOr(negatedArguments), origins);
        }

        if (inner.IsNot)
            AddSafeOrigins(context, inner.Args[0], origins);
    }
}

internal static class ProofLogCommandValidator
{
    private static readonly HashSet<string> AllowedCommands = new(StringComparer.Ordinal)
    {
        "assume",
        "declare-const",
        "declare-fun",
        "declare-sort",
        "define-const",
        "define-fun",
        "define-sort",
        "del",
        "infer"
    };

    public static bool IsAllowed(string text)
    {
        var index = 0;
        var commandCount = 0;
        while (SkipTrivia(text, ref index))
        {
            if (text[index++] != '(')
                return false;

            SkipWhitespace(text, ref index);
            var commandStart = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not '(' and not ')')
                index++;

            if (commandStart == index || !AllowedCommands.Contains(text[commandStart..index]))
                return false;

            if (!SkipCommand(text, ref index))
                return false;

            commandCount++;
        }

        return commandCount > 0;
    }

    private static bool SkipTrivia(string text, ref int index)
    {
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            if (text[index] != ';')
                return true;

            while (index < text.Length && text[index] != '\n')
                index++;
        }

        return false;
    }

    private static void SkipWhitespace(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
    }

    private static bool SkipCommand(string text, ref int index)
    {
        var depth = 1;
        var inString = false;
        var inQuotedSymbol = false;
        while (index < text.Length)
        {
            var character = text[index++];
            if (inString)
            {
                if (character != '"')
                    continue;

                if (index < text.Length && text[index] == '"')
                {
                    index++;
                    continue;
                }

                inString = false;
                continue;
            }

            if (inQuotedSymbol)
            {
                if (character == '\\' && index < text.Length)
                    index++;
                else if (character == '|')
                    inQuotedSymbol = false;
                continue;
            }

            if (character == ';')
            {
                while (index < text.Length && text[index] != '\n')
                    index++;
                continue;
            }

            if (character == '"')
                inString = true;
            else if (character == '|')
                inQuotedSymbol = true;
            else if (character == '(')
                depth++;
            else if (character == ')' && --depth == 0)
                return !inString && !inQuotedSymbol;
        }

        return false;
    }
}
