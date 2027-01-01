using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Views;
using Policy = Trulic.Compiler.Naming.MemberNamePolicy.MemberNamePolicyFunctions;

namespace Trulic.Compiler.Naming;

/// <summary>The member names generated C# declares or inherits, which a Trulic name must not collide with.</summary>
internal static class ReservedMemberNames
{
    private static HashSet<string> Names(IEnumerable<string> names) => new(names, StringComparer.Ordinal);

    internal static readonly IReadOnlyCollection<string> ObjectMemberNames = Policy.ObjectMembers.ToArray();
    internal static readonly IReadOnlyCollection<string> RecordMembers = Names(Policy.RecordMembers);
    internal static readonly IReadOnlyCollection<string> PositionalRecordMembers = Names(Policy.PositionalMembers);
    internal static string RecordForbiddenMember => Policy.RecordForbiddenMember;
    internal static readonly IReadOnlyCollection<string> ReservedObjectMembers = Names(Policy.ReservedObjectMembers);
    internal static readonly IReadOnlyCollection<string> HiddenObjectMembers = Names(Policy.HiddenObjectMembers);

    internal static readonly IReadOnlyCollection<string> ParameterlessObjectMethods = new HashSet<string>(
        HiddenObjectMembers.Where(name => ParameterlessObjectMethod(name) is not null),
        StringComparer.Ordinal);

    internal static string HidingWarning(string name, bool byMethod) =>
        Policy.HidesVirtualMethod(byMethod, ParameterlessObjectMethod(name) is { IsVirtual: true }) ? "CS0114" : "CS0108";

    private static System.Reflection.MethodInfo? ParameterlessObjectMethod(string name) =>
        typeof(object).GetMethod(
            name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null);

    internal static readonly IReadOnlyCollection<string> AliasReservedNames = Names(Policy.AliasMembers);

    internal static IEnumerable<string> RejectionMemberNames(string owner, System.Collections.Immutable.ImmutableArray<Hir.BoundCheck> checks)
    {
        if (Hir.BoundChecks.InlineRejections(owner, checks) is { } inline)
        {
            yield return InlineRejectionType;
            yield return InlineVariantsHolder;
            foreach (var variant in inline.EffectiveVariants)
                yield return variant.Name;
        }
        if (checks.Length > 0)
            yield return CreateRejectionName;
    }

    internal static string InlineRejectionType => Policy.InlineRejectionType;

    internal static string InlineVariantsHolder => Policy.InlineVariantsHolder;

    internal static string CreateRejectionName => Policy.CreateRejectionName;

    internal static string MessageMember => Policy.MessageMember;

    /// <summary>The update method of a record with checks and no <c>transitions</c> block.</summary>
    internal static string WithMember => Policy.WithMember;

    /// <summary>The names <paramref name="record"/>'s own C# type declares, apart from its fields.</summary>
    internal static IReadOnlyCollection<string> RecordReservedNames(Hir.BoundRecordDecl record) =>
        Policy.GeneratesWith(record.Checks.Length > 0, record.Transitions is not null)
            ? CheckedMembers : ShapeReservedNames;

    internal static readonly IReadOnlyCollection<string> InlineRejectionRecordMembers = Policy.InlineMembers.ToArray();

    internal static IEnumerable<string> GeneratedTypeNames(
        string owner, string ownKey, System.Collections.Immutable.ImmutableArray<Hir.BoundCheck> checks,
        Func<Hir.BoundCheck, (RejectionForm Form, string Owner)?> read)
    {
        if (Hir.BoundChecks.InlineRejections(owner, checks) is not null)
        {
            yield return InlineRejectionType;
            yield return InlineVariantsHolder;
        }
        if (AliasRejectionKinds.CreateRejectionOwners(ownKey, checks, read) is { Owners.Count: > 1, Unnamed: false })
            yield return CreateRejectionName;
    }

    internal static IEnumerable<string> GeneratedTypeNames(
        string owner, string ownKey, IReadOnlyList<CheckClauseSyntax> checks,
        Func<CheckClauseSyntax, (RejectionForm Form, string Owner)?> read)
    {
        if (InlineRejectionsOf(owner, checks) is not null)
        {
            yield return InlineRejectionType;
            yield return InlineVariantsHolder;
        }
        if (AliasRejectionKinds.CreateRejectionOwners(ownKey, checks, read) is { Owners.Count: > 1, Unnamed: false })
            yield return CreateRejectionName;
    }

    internal static VariantDomain? InlineRejectionsOf(string owner, IReadOnlyList<CheckClauseSyntax> checks) =>
        AliasRejectionKinds.DomainOf(string.Empty, owner, checks);

    private static readonly IReadOnlyCollection<string> CheckedMembers = Names(Policy.CheckedMembers);
    internal static readonly IReadOnlyCollection<string> ShapeReservedNames = Names(Policy.ShapeMembers);
    internal static readonly IReadOnlyCollection<string> EnumReservedNames = Names(Policy.ObjectMembers);
    internal static readonly IReadOnlyCollection<string> ParserMemberNames = Policy.ParserMembers.ToArray();
    internal static readonly HashSet<string> WrapperMemberNames = Names(Policy.WrapperMembers);
    internal static readonly IReadOnlyCollection<string> WrapperMethodNames = Policy.WrapperMethods.ToArray();
    internal static readonly IReadOnlyCollection<string> TypeUnionReservedNames = Names(Policy.TypeUnionMembers);
    internal static readonly IReadOnlyCollection<string> UnionReservedNames = Names(Policy.UnionMembers);
    internal static readonly IReadOnlyCollection<string> ErrorReservedNames = UnionReservedNames;
    internal static IReadOnlyCollection<string> StatusColumnReservedNames => TransitionOwnership.StatusColumnMembers;
    internal static readonly IReadOnlyCollection<string> CommandReservedNames = [TransitionOwnership.CommandUnion];
}
