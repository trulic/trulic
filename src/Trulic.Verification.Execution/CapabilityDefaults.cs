using System;
using Canonical = Trulic.Runtime.Internal.Verification.CanonicalCapabilityDefaults;

namespace Trulic.Verification;

public static class CapabilityDefaults
{
    public static DateTimeOffset Moment => Canonical.Moment;

    public static Guid CauseId => Canonical.CauseId;

    public static Trulic.Runtime.Collation Collation => Canonical.Collation;

    public const ulong Seed = Canonical.Seed;
}
