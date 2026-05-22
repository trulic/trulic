// ==========================================================================
// DivisionError.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Functions;

/// <remarks>
/// <para><strong>Variants:</strong></para>
/// <list type="bullet">
///   <item><description><c>DivideByZero(Attempted: int)</c></description></item>
/// </list>
/// </remarks>
public abstract record DivisionError
{
    private DivisionError() { }

    public sealed record DivideByZero_(int Attempted) : DivisionError;

    public static DivisionError DivideByZero(int attempted) => new DivideByZero_(attempted);
}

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
    ///   <item><description>divides evenly: (10, 2) == 5</description></item>
    ///   <item><description>rejects division by zero: (10, 0) rejects DivisionError.DivideByZero(10)</description></item>
    /// </list>
    /// </remarks>
    public static Result<int, DivisionError> Divide(int numerator, int denominator)
    {
        if (!((denominator != 0)))
        {
            return Result.Error<int, DivisionError>(DivisionError.DivideByZero(numerator));
        }
        return Result.Ok<int, DivisionError>((numerator / denominator));
    }

}
