// ==========================================================================
// CapabilitiesFunctions.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Capabilities;

public static class CapabilitiesFunctions
{
    public static string Stamp(string label, DateTimeOffset? moment = null, Guid? causeId = null)
    {
        return label;
    }

}
