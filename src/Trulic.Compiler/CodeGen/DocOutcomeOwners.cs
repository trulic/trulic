using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public sealed record DocOutcomeOwner(string Target, string Declaration, string Kind, int Cc);

public static class DocOutcomeOwners
{
    public static IEnumerable<DocOutcomeOwner> Of(ModuleDecl module)
    {
        foreach (var function in CheckOwners.Functions(module).Where(function => function.Body is not null || function.Checks.Count > 0))
        {
            var target = CheckOwners.Target(module, function);
            yield return new(target, CheckOwners.DeclarationTarget(target), function.IsCheckOwnerProjection ? "check" : "function",
                function.IsCheckOwnerProjection ? 1 + function.Checks.Sum(check => ExpressionEmitter.GuardLeaves(check.Condition).Count)
                    : CyclomaticComplexity.Of(function));
        }
        foreach (var owner in TransitionOwners.Of(module))
            yield return new(owner.Target, owner.Host, owner.Command is null ? "facts" : "transition", owner.CyclomaticComplexity);
    }
}
