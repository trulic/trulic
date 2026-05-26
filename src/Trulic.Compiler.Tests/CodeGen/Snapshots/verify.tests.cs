// ==========================================================================
// Snapshot_Verify.DoubleTests.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using Xunit;
using Trulic.Runtime;
using Snapshot.Verify;

namespace Snapshot_Verify.Tests;

public class DoubleTests
{
    [Fact]
    public void Double_value_Case1()
    {
        var result = VerifyFunctions.Double(2);
        Assert.Equal((decimal)(4), (decimal)(result));
    }

    [Fact]
    public void Double_value_Case2()
    {
        var result = VerifyFunctions.Double(5);
        Assert.Equal((decimal)(10), (decimal)(result));
    }

}

// ==========================================================================
// Snapshot_Verify.SafeRootTests.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using Xunit;
using Trulic.Runtime;
using Snapshot.Verify;

namespace Snapshot_Verify.Tests;

public class SafeRootTests
{
    [Fact]
    public void SafeRoot_returns_a_nonnegative_input()
    {
        var result = VerifyFunctions.SafeRoot(4);
        Assert.True(result.IsOk);
        Assert.Equal((decimal)(4), (decimal)(result.Value));
    }

    [Fact]
    public void SafeRoot_rejects_negative()
    {
        var result = VerifyFunctions.SafeRoot(-1);
        Assert.True(result.IsError);
        Assert.IsType<MathError.NegativeInput_>(result.Error);
    }

}

// ==========================================================================
// Snapshot_Verify.IncrementTests.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using Xunit;
using Trulic.Runtime;
using Snapshot.Verify;

namespace Snapshot_Verify.Tests;

public class IncrementTests
{
    [Fact]
    public void Increment_emits_event()
    {
        var __outcome = VerifyFunctions.Increment(1);
        var result = __outcome.Result;
        var events = new List<IDomainEvent>(__outcome.Events);
        Assert.Equal((decimal)(2), (decimal)(result));
        Assert.Equal(1, events.Count);
        var evt0 = Assert.IsType<CounterEvent.Incremented_>(events[0]);
        Assert.Equal((decimal)(1), (decimal)(evt0.By));
    }

}
