using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Policy = Trulic.Compiler.Analysis.ConversionLatticePolicy;

namespace Trulic.Compiler.Analysis.Binding;

internal static partial class ConversionLattice
{
    public static bool HasNumericComparisonValue(BoundType type, ModuleAnalysis analysis) =>
        HasNumericComparisonValue(type, analysis, new HashSet<string>(System.StringComparer.Ordinal));

    private static bool HasNumericComparisonValue(BoundType type, ModuleAnalysis analysis, HashSet<string> seen)
    {
        var resolved = analysis.ResolveBaseType(type)?.Base;
        return resolved is not null && seen.Add(Key(resolved))
            && resolved.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
            && (IsNumeric(name) || Policy.ConversionLatticePolicyFunctions.ComparisonCarrier(name)
                && resolved.TypeArguments.Any(argument => HasNumericComparisonValue(argument, analysis, seen)));
    }

    /// <summary>The union two stored elements compare at where one enters a
    /// case of the other's union (<see cref="ElementCase"/>): a <c>UserId</c>
    /// beside a <c>Choice(UserId, Integer)</c> compares as the <c>UserId</c>
    /// case. Null for any other pair. Read inside a container only, as
    /// <see cref="StoredLands"/> reads it.</summary>
    private static BoundType? CaseJoin(BoundType left, BoundType right, ModuleAnalysis analysis) =>
        ElementCase(left, right, analysis) is not null ? right
        : ElementCase(right, left, analysis) is not null ? left
        : null;

    /// <summary>The scalar payloads of two stored options compare at the
    /// union whose case one enters as a whole value does
    /// (<see cref="PayloadCase"/>): an <c>Option&lt;Integer&gt;</c> beside an
    /// <c>Option&lt;Amount&gt;</c> over <c>union Amount(Decimal, String)</c>
    /// compares at <c>Option&lt;Amount&gt;</c>.</summary>
    private static BoundType? PayloadJoin(BoundType left, BoundType right, ModuleAnalysis analysis) =>
        !PayloadConvertsWhole(left, analysis) || !PayloadConvertsWhole(right, analysis) ? null
        : PayloadCase(left, right, analysis) is not null ? right
        : PayloadCase(right, left, analysis) is not null ? left
        : null;

    public static BoundType? ComparisonJoin(
        BoundType left,
        BoundType right,
        ModuleAnalysis analysis) =>
        ComparisonJoin(left, right, analysis, new HashSet<string>(System.StringComparer.Ordinal), outermost: true);

    private static BoundType? ComparisonJoin(
        BoundType left, BoundType right, ModuleAnalysis analysis, HashSet<string> path, bool outermost = false)
    {
        if (ModuleAnalysis.SameType(left, right))
            return left;
        var l = analysis.ResolveBaseType(left)?.Base;
        var r = analysis.ResolveBaseType(right)?.Base;
        if (l is null || r is null)
            return null;
        var key = Key(l) + " compared with " + Key(r);
        if (!path.Add(key)) return null;
        try
        {
            if (l.Identity is BoundTypeIdentity.BuiltIn { Name: var leftNumeric }
                && r.Identity is BoundTypeIdentity.BuiltIn { Name: var rightNumeric }
                && IsNumeric(leftNumeric)
                && IsNumeric(rightNumeric)
                && leftNumeric != rightNumeric
                && NumericJoin(leftNumeric, rightNumeric) is { } numeric)
                return analysis.BuiltInType(numeric, left.Type.Location);
            if (l.Identity is BoundTypeIdentity.BuiltIn { Name: var leftName }
                && r.Identity is BoundTypeIdentity.BuiltIn { Name: var rightName }
                && leftName == rightName
                && Policy.ConversionLatticePolicyFunctions.ComparisonCarrier(leftName)
                && l.TypeArguments.Count == r.TypeArguments.Count)
            {
                var arguments = new List<BoundType>(l.TypeArguments.Count);
                for (var i = 0; i < l.TypeArguments.Count; i++)
                {
                    if ((ComparisonJoin(l.TypeArguments[i], r.TypeArguments[i], analysis, path)
                         ?? (outermost && leftName == "Option" ? PayloadJoin(l.TypeArguments[i], r.TypeArguments[i], analysis) : null)
                         ?? CaseJoin(l.TypeArguments[i], r.TypeArguments[i], analysis)) is not { } joined)
                        return null;
                    arguments.Add(joined);
                }
                return new BoundType(
                    new TypeRef(leftName, [.. arguments.Select(argument => argument.Type)], left.Type.Location),
                    new BoundTypeIdentity.BuiltIn(leftName),
                    arguments);
            }
            if (left.TypeArguments.Count == 0 && right.TypeArguments.Count == 0)
            {
                var leftResolution = analysis.ResolveBaseType(left);
                var rightResolution = analysis.ResolveBaseType(right);
                if (leftResolution is not null
                    && rightResolution is not null
                    && ModuleAnalysis.SameType(leftResolution.Base, rightResolution.Base))
                {
                    return leftResolution.AliasHops <= rightResolution.AliasHops ? left : right;
                }
            }
            return null;
        }
        finally { path.Remove(key); }
    }

}
