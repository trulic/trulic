using System.Collections.Generic;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Testing.Tests.Fixtures.Domain
{
    /// <summary>
    /// The manifest ABI the source generator emits into an adopter's domain
    /// assembly. Discovery finds it by this exact type name, so the fixture
    /// carries the name too.
    /// </summary>
    internal static class __TrulicVerificationManifest
    {
        public static readonly IReadOnlyList<VerifyEntry> VerifyEntries = ManifestFixture.Entries;

        public static readonly IReadOnlyList<ClaimDescriptor> ClaimDescriptors =
            ManifestFixture.Descriptors;
    }
}

namespace Trulic.Testing.Tests.Fixtures.Foreign
{
    /// <summary>
    /// A manifest discovery cannot read: <c>VerifyEntries</c> does not hold
    /// <c>Trulic.Runtime</c>'s <see cref="VerifyEntry"/>. That is what a domain
    /// assembly bound to a different <c>Trulic.Runtime</c> looks like from
    /// here, and its rows would otherwise be invisible (ADR-0025).
    /// </summary>
    internal static class __TrulicVerificationManifest
    {
        public static readonly IReadOnlyList<string> VerifyEntries =
            new[] { "a row of another Trulic.Runtime" };
    }
}
