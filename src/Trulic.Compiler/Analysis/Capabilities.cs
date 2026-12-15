using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Analysis;

internal static class Capabilities
{
    public static IReadOnlyCollection<string> Declared { get; } =
        new HashSet<string>(
            CapabilityPolicy.CapabilityPolicyFunctions.DeclaredCapabilities().ToList(),
            StringComparer.Ordinal);

    public static string? Resolve(string? spelling) =>
        Declined(CapabilityPolicy.CapabilityPolicyFunctions.DeclaredCapability(spelling ?? string.Empty));

    public static TypeName? DeclaredTypeName(string? spelling) =>
        Declined(CapabilityPolicy.CapabilityPolicyFunctions.SlotType(spelling ?? string.Empty)) is { } name
            ? TypeName.Simple(name)
            : null;

    public static WrittenType? DeclaredType(string? spelling) =>
        DeclaredTypeName(spelling) is { } type
            ? WrittenType.Of(type)
            : null;

    public static bool IsCapabilityOnlyType(string name) =>
        CapabilityPolicy.CapabilityPolicyFunctions.IsCapabilityOnlyType(name);

    private static string? Declined(string name) => name.Length == 0 ? null : name;
}
