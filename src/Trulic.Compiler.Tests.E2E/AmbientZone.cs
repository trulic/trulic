using System;
using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The one reading of "this call reads the machine's zone".
/// <para>
/// Two gates ask it. <c>HostInstantAcceptanceTests</c> asks about the emitted
/// parse support class. <c>ZoneDataProvenanceTests</c> asks about the whole of
/// <c>Trulic.Runtime</c>. One owner, so the narrow gate and the wide one
/// cannot disagree about what the machine's zone is.
/// </para>
/// </summary>
internal static class AmbientZone
{
    /// <summary>
    /// A call reads the ambient zone when it names the machine's zone outright,
    /// or when it turns a zone-less value into an instant without being told
    /// the offset. The last family is the defect in #724: neither C#'s implicit
    /// <c>LocalDateTime</c> → <c>DateTimeOffset</c> operator nor the one-argument
    /// <c>DateTimeOffset</c> constructor is visible in the emitted text.
    /// </summary>
    public static bool IsRead(MethodBase method)
    {
        var declaring = method.DeclaringType;
        if (declaring == typeof(TimeZoneInfo)) return true;

        if (declaring == typeof(System.DateTime))
            return method.Name is "get_Now" or "get_Today" or "ToLocalTime" or "ToUniversalTime";

        if (declaring != typeof(DateTimeOffset)) return false;
        if (method.Name is "get_Now" or "get_LocalDateTime" or "ToLocalTime") return true;

        var parameters = method.GetParameters();
        return method.Name is "op_Implicit" or ".ctor"
            && parameters.Length == 1
            && parameters[0].ParameterType == typeof(System.DateTime);
    }
}
