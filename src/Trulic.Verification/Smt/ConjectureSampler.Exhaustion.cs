using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    internal static EquivalenceAssessment? ExhaustiveComparison(
        BoundFunctionDecl original, BoundFunctionDecl candidate, BoundModule originalHir, BoundModule candidateHir,
        CancellationToken cancellationToken,
        CoreProgram? originalProgram = null, CoreProgram? candidateProgram = null)
    {
        const int limit = 16_384;
        if (original.Parameters.Any(p => p.Type.Type?.Identity is not (BoundTypeIdentity.BuiltIn { Name: "String" }
            or BoundTypeIdentity.Declared))) return null;

        var left = new EquivalenceSide(original, originalHir, null, cancellationToken, reuse: false, originalProgram, needBranchSites: false);
        var right = new EquivalenceSide(candidate, candidateHir, null, cancellationToken, reuse: false, candidateProgram, needBranchSites: false);
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!left.CollectNames(names) || !right.CollectNames(names)) return null;

        // A renaming that fixes every literal preserves the entire run. One fresh name per
        // String slot realizes even the partition in which all unknown names differ.
        var fresh = 0;
        foreach (var parameter in original.Parameters)
            if (parameter.Type.Type?.Identity is BoundTypeIdentity.BuiltIn)
                while (!names.Add($"__trulic_other{fresh++}")) { }

        var strings = names.Order(StringComparer.Ordinal).Cast<object>().ToArray();
        var axes = new List<object[]>();
        foreach (var parameter in original.Parameters)
        {
            var axis = parameter.Type.Type!.Identity is BoundTypeIdentity.Declared declared
                ? left.Cases(declared) : strings;
            axes.Add(axis);
        }

        if (Population(axes) is not { } count || count is 0 or > limit) return null;
        var tuple = new object[axes.Count];
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FillTuple(axes, index, tuple);
            var a = left.Observe(tuple);
            var b = right.Observe(tuple);
            if (a.Kind != SubjectOutcomeKind.Returned || b.Kind != SubjectOutcomeKind.Returned) return null;
            if (!SameOutcome(a, b))
            {
                var arguments = new Dictionary<string, object>(axes.Count, StringComparer.Ordinal);
                for (var i = 0; i < axes.Count; i++)
                    arguments[original.Parameters[i].Name] = tuple[i];
                return EquivalenceAssessment.Disproved() with { Arguments = arguments, ArgumentsComplete = true };
            }
        }
        return new EquivalenceAssessment(EquivalenceVerdict.EquivalentByExhaustion,
            Cause: $"all {count} combinations of literal names, fresh names and union cases agree");
    }

    private sealed partial class EquivalenceSide
    {
        public object[] Cases(BoundTypeIdentity.Declared type) =>
            _program.Program.Declaration<CoreUnion>(type.ModuleName, type.Name) is
                { TypeCases.Length: 0, TypeParameters.Length: 0 } union && union.Variants.All(v => v.Fields.IsEmpty)
                ? union.Variants.Select(v => (object)new VariantValue(type.Name, v.Name)).ToArray() : [];

        public bool CollectNames(HashSet<string> names)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<CoreProgramFunction>();
            pending.Push(_core);
            while (pending.TryPop(out var function))
            {
                if (!seen.Add(function.Target)) continue;
                if (function.Core is not { Body: { } body, Checks.Length: 0, Capabilities.Length: 0, Kind: FunctionKind.Pure })
                    return false;
                foreach (var node in CoreWalk.DescendantsAndSelf(body))
                {
                    switch (node)
                    {
                        case CoreLiteral { Kind: LiteralKind.String } text:
                            names.Add(text.Value);
                            break;
                        case CoreCall { Target: { } target } when
                            _program.Program.Function(target.Module, target.Name) is { } callee:
                            pending.Push(callee);
                            break;
                        case CoreBody or CoreBlock or CoreLet or CoreIf or CoreReturn or CoreLocalRef
                            or CoreLiteral or CoreCaseConstruct or CoreFieldValue or CoreConditional
                            or CoreSymbolRef { Kind: CoreSymbolKind.Variant }
                            or CoreDecision { Handled: null } or CoreBranch or CoreScrutinee
                            or CoreTrue or CoreAll or CoreEqualsTest or CoreCaseTest
                            or CoreBinary { Operator: CoreBinaryOperator.Equal or CoreBinaryOperator.NotEqual
                                or CoreBinaryOperator.And or CoreBinaryOperator.Or }
                            or CoreBinary { Operator: CoreBinaryOperator.Less or CoreBinaryOperator.LessOrEqual
                                    or CoreBinaryOperator.Greater or CoreBinaryOperator.GreaterOrEqual,
                                Left.Type.Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" },
                                Right.Type.Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" } }:
                            break;
                        default:
                            return false;
                    }
                }
            }
            return true;
        }
    }
}
