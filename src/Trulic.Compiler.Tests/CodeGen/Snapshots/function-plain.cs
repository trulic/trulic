// ==========================================================================
// FunctionsFunctions.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Functions;

public static class FunctionsFunctions
{
    /// <remarks>
    /// <para><strong>Verified behavior:</strong></para>
    /// <list type="bullet">
    ///   <item><description>sums its operands: (2, 3) == 5</description></item>
    /// </list>
    /// </remarks>
    public static int Add(int a, int b)
    {
        return (a + b);
    }

}
