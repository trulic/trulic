using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Naming;

/// <summary>The member names generated C# declares or inherits, which a Trulic name must not collide with.</summary>
internal static class ReservedMemberNames
{
    internal static readonly IReadOnlyCollection<string> ObjectMemberNames =
        ["Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize"];

    internal static readonly IReadOnlyCollection<string> RecordMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
    };

    internal static readonly IReadOnlyCollection<string> PositionalRecordMembers =
        new HashSet<string>(RecordMembers.Append("Deconstruct"), StringComparer.Ordinal);

    internal const string RecordForbiddenMember = "Clone";

    internal static readonly IReadOnlyCollection<string> ReservedObjectMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "GetType", "MemberwiseClone", "ReferenceEquals",
    };

    internal static readonly IReadOnlyCollection<string> HiddenObjectMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals",
    };

    internal static readonly IReadOnlyCollection<string> ParameterlessObjectMethods = new HashSet<string>(
        HiddenObjectMembers.Where(name => ParameterlessObjectMethod(name) is not null),
        StringComparer.Ordinal);

    internal static string HidingWarning(string name, bool byMethod) =>
        byMethod && ParameterlessObjectMethod(name) is { IsVirtual: true } ? "CS0114" : "CS0108";

    private static System.Reflection.MethodInfo? ParameterlessObjectMethod(string name) =>
        typeof(object).GetMethod(
            name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null);

    internal static readonly IReadOnlyCollection<string> AliasReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Create", "CompareTo", "Equals", "GetHashCode", "ToString", "PrintMembers", "Deconstruct",
        "Parse", "ParseInput", "ParseAt", "Checked", "Validate",
    };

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

    internal const string InlineRejectionType = "Rejection";

    internal const string InlineVariantsHolder = "Variants";

    internal const string CreateRejectionName = "CreateRejection";

    internal const string MessageMember = "Message";

    /// <summary>The update method of a record with checks and no <c>transitions</c> block.</summary>
    internal const string WithMember = "With";

    /// <summary>The names <paramref name="record"/>'s own C# type declares, apart from its fields.</summary>
    internal static IReadOnlyCollection<string> RecordReservedNames(Hir.BoundRecordDecl record) =>
        record is { Checks.Length: > 0, Transitions: null } ? [.. ShapeReservedNames, WithMember] : ShapeReservedNames;

    internal static readonly IReadOnlyCollection<string> InlineRejectionRecordMembers =
        [MessageMember, .. ReservedMemberNames.RecordMembers];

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

    internal static readonly IReadOnlyCollection<string> ShapeReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Deconstruct",
        "Parse", "ParseInput", "ParseAt", "Create",
    };

    internal static readonly IReadOnlyCollection<string> EnumReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize",
    };

    internal static readonly IReadOnlyCollection<string> ParserMemberNames = ["Parse", "ParseInput", "ParseAt"];

    internal static readonly HashSet<string> WrapperMemberNames = new(StringComparer.Ordinal)
    {
        "Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
        "Parse", "ParseInput", "ParseAt",
    };

    internal static readonly IReadOnlyCollection<string> WrapperMethodNames = ["TryGet", .. ParserMemberNames];

    internal static readonly IReadOnlyCollection<string> TypeUnionReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Case", "TryGet", "Equals", "GetHashCode", "ToString",
        "Parse", "ParseInput", "ParseAt", "Variants",
    };

    internal static readonly IReadOnlyCollection<string> UnionReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
        "Parse", "ParseInput", "ParseAt", "Variants",
    };

    internal static IReadOnlyCollection<string> StatusColumnReservedNames => Analysis.TransitionOwnership.StatusColumnMembers;

    internal static readonly IReadOnlyCollection<string> ErrorReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract",
        "Parse", "ParseInput", "ParseAt", "Variants",
    };

    internal static readonly IReadOnlyCollection<string> CommandReservedNames = [TransitionOwnership.CommandUnion];
}
