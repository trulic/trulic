using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CoreIr;

internal sealed partial class CoreLowerer
{
    /// <summary>An alias a value lands in, with the kinds of its checks the enclosing function's channels take. A
    /// landing inside a lambda rejects through no channel.</summary>
    private CoreLandingAlias LandingAlias(BoundLandingAlias alias)
    {
        if (_scope.Channels is not { } channels || _scope.LambdaDepth > 0
            || AliasIn(alias.Module, alias.Alias) is not { Checked: { } declared } aliasDeclaration)
            return new CoreLandingAlias(alias.Module, alias.Alias, []);
        return new CoreLandingAlias(
            alias.Module, alias.Alias,
            [.. RejectionChannels.AcceptedAt(channels, declared, aliasDeclaration.Module, _analysis).Select(kind => kind.Spelling).Distinct()]);
    }

    private CoreCheckFailure FailureOf(ImmutableArray<CoreLandingAlias> aliases) =>
        aliases.Any(alias => alias.AcceptedKinds.Length > 0) ? CoreCheckFailure.RejectsToCaller
        : aliases.Any(alias => AliasIn(alias.Module, alias.Alias) is { HasChecks: true })
            ? CoreCheckFailure.Throws
            : CoreCheckFailure.None;

    /// <summary>The checks a construction or update of <paramref name="type"/> re-runs: none for a type without checks,
    /// else the kinds the enclosing function's channels take of them when <paramref name="land"/> holds, or a throw
    /// otherwise.</summary>
    private CoreRecheck RecheckOf(BoundType? type, bool land = true)
    {
        if (type is null || _analysis.ResolvedDeclarationOf(type) is not { IsRecord: true, Checked: { } checkedRecord } declaration)
            return CoreRecheck.None;
        if (!land || _scope.Channels is not { } channels || _scope.LambdaDepth > 0)
            return new CoreRecheck(CoreCheckFailure.Throws, []);
        var kinds = RejectionChannels.AcceptedAt(channels, checkedRecord, declaration.Module, _analysis)
            .Select(kind => kind.Spelling).Distinct().ToImmutableArray();
        return new CoreRecheck(kinds.IsEmpty ? CoreCheckFailure.Throws : CoreCheckFailure.RejectsToCaller, kinds);
    }
}
