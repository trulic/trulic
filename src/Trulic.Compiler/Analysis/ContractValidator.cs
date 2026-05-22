using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Contract verification obligations:
/// - Every function with a body must have at least 1 happy-path verification,
///   scaled by complexity (TCC) — see <see cref="ComplexityAnalyzer"/>
/// - Each rejection kind used in a reject statement must have a verification demonstrating it
/// - Closed rejection set: reject statements can only use variants from the declared rejects type
/// - Dead contract members: warn if a rejection variant is declared but never used
/// </summary>
public sealed class ContractValidator
{
    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();

    public ContractValidator(SymbolTable symbols)
    {
        _symbols = symbols;
    }

    public IReadOnlyList<Diagnostic> Validate(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            if (decl is FunctionDecl func)
            {
                ValidateFunction(func);
                ValidateFulfills(func);
            }
        }

        return _diagnostics;
    }

    private void ValidateFulfills(FunctionDecl func)
    {
        // v0.4: fulfills on function without verify blocks
        if (func.Fulfills.Count > 0 && func.VerifyBlocks.Count == 0)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FulfillsWithoutVerify,
                $"Function '{func.Name}' has fulfills references but no verify blocks",
                DiagnosticSeverity.Warning,
                func.Location));
        }
    }

    private void ValidateFunction(FunctionDecl func)
    {
        // Collect verified happy paths and rejection paths from verify blocks
        var happyPathCount = 0;
        var verifiedRejections = new HashSet<string>();

        foreach (var verify in func.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Expected.RejectsValue is not null)
                {
                    var variantName = ExtractVariantName(assertion.Expected.RejectsValue);
                    if (variantName is not null)
                        verifiedRejections.Add(variantName);
                }
                else
                {
                    // No rejects expectation means this is a happy-path assertion
                    happyPathCount++;
                }
            }
        }

        // Obligation 1: every function with a body needs happy-path
        // verification — a verify block is what guards it against drift.
        if (func.Body is not null)
        {
            if (happyPathCount == 0)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingHappyPathVerification,
                    $"Function '{func.Name}' has no happy-path verification",
                    DiagnosticSeverity.Error,
                    func.Location));
            }
            else
            {
                // Obligation 1b: TCC-scaled happy-path requirements
                var requiredHappy = ComplexityAnalyzer.RequiredHappyPaths(func);
                if (happyPathCount < requiredHappy)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InsufficientHappyPathVerification,
                        $"Function '{func.Name}' requires {requiredHappy} happy-path verification(s) (TCC-scaled) but has {happyPathCount}",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }
        }

        // The remaining obligations are specific to the rejection contract.
        if (func.Rejects is null)
            return;

        var rejectsTypeName = func.Rejects.Name;

        // Collect declared rejection variants from the error type
        var declaredVariants = GetErrorVariants(rejectsTypeName);

        // Collect rejection variants actually used in reject statements
        var usedVariants = func.Body is not null
            ? CollectRejectVariants(func.Body)
            : new HashSet<string>();

        // Obligation 2: each rejection kind used must have a verification
        foreach (var used in usedVariants)
        {
            if (!verifiedRejections.Contains(used))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{used}' is used in function '{func.Name}' but has no verification",
                    DiagnosticSeverity.Warning,
                    func.Location));
            }
        }

        // Obligation 3: closed rejection set
        if (declaredVariants is not null)
        {
            foreach (var used in usedVariants)
            {
                if (!declaredVariants.Contains(used))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{used}' is not a variant of '{rejectsTypeName}' in function '{func.Name}'",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }

            // Obligation 4: dead contract members
            foreach (var declared in declaredVariants)
            {
                if (!usedVariants.Contains(declared))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DeadContractMember,
                        $"Rejection variant '{declared}' is declared in '{rejectsTypeName}' but never used in function '{func.Name}'",
                        DiagnosticSeverity.Warning,
                        func.Location));
                }
            }
        }
    }

    /// <summary>Get the set of variant names from an error declaration, or null if not found.</summary>
    private HashSet<string>? GetErrorVariants(string errorTypeName)
    {
        var entry = _symbols.ResolveType(errorTypeName);
        if (entry?.Declaration is ErrorDecl errorDecl)
            return new HashSet<string>(errorDecl.Variants.Select(v => v.Name));

        return null;
    }

    /// <summary>Walk a function body collecting variant names from reject statements.</summary>
    private HashSet<string> CollectRejectVariants(Block block)
    {
        var variants = new HashSet<string>();
        CollectRejectVariantsFromBlock(block, variants);
        return variants;
    }

    private void CollectRejectVariantsFromBlock(Block block, HashSet<string> variants)
    {
        foreach (var stmt in block.Statements)
            CollectRejectVariantsFromNode(stmt, variants);

        if (block.TrailingExpr is not null)
            CollectRejectVariantsFromNode(block.TrailingExpr, variants);
    }

    private void CollectRejectVariantsFromNode(AstNode node, HashSet<string> variants)
    {
        // Recurse through every node that can transitively hold a `reject`
        // statement — a `reject` lives in a Block, and Blocks reach the body
        // via match arms, if branches, and value-bearing statements.
        switch (node)
        {
            case RejectStatement reject:
                var name = ExtractVariantName(reject.Error);
                if (name is not null)
                    variants.Add(name);
                break;
            case Block block:
                CollectRejectVariantsFromBlock(block, variants);
                break;
            case IfStatement ifStmt:
                CollectRejectVariantsFromNode(ifStmt.Condition, variants);
                CollectRejectVariantsFromBlock(ifStmt.ThenBlock, variants);
                if (ifStmt.ElseBlock is not null)
                    CollectRejectVariantsFromBlock(ifStmt.ElseBlock, variants);
                break;
            case IfExpr ifExpr:
                CollectRejectVariantsFromNode(ifExpr.Condition, variants);
                CollectRejectVariantsFromNode(ifExpr.ThenBranch, variants);
                CollectRejectVariantsFromNode(ifExpr.ElseBranch, variants);
                break;
            case MatchExpr matchExpr:
                CollectRejectVariantsFromNode(matchExpr.Subject, variants);
                foreach (var arm in matchExpr.Arms)
                {
                    if (arm.Guard is not null)
                        CollectRejectVariantsFromNode(arm.Guard, variants);
                    CollectRejectVariantsFromNode(arm.Body, variants);
                }
                break;
            case LetStatement let:
                CollectRejectVariantsFromNode(let.Value, variants);
                break;
            case ReturnStatement ret:
                CollectRejectVariantsFromNode(ret.Value, variants);
                break;
            case EmitStatement emit:
                CollectRejectVariantsFromNode(emit.Event, variants);
                break;
            case ExprStatement exprStmt:
                CollectRejectVariantsFromNode(exprStmt.Expression, variants);
                break;
        }
    }

    /// <summary>Extract a variant name from a reject/verify expression.</summary>
    private static string? ExtractVariantName(AstNode node)
    {
        return node switch
        {
            QualifiedIdentifierExpr q => q.Parts[^1],
            IdentifierExpr id => id.Name,
            CallExpr call => ExtractVariantName(call.Target),
            ConstructExpr construct => construct.Type.Name,
            _ => null
        };
    }
}
