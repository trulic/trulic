// ==========================================================================
// Snapshot_Verify.DoubleTests.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using Xunit;
using Trulic.Runtime;
using static Snapshot.Verify.VerifyFunctions;

namespace Snapshot_Verify.Tests;

public class DoubleTests
{
    [Fact]
    public void Double_value_Case1()
    {
        var result = Double(2);
        Assert.Equal(4, result);
    }

    [Fact]
    public void Double_value_Case2()
    {
        var result = Double(5);
        Assert.Equal(10, result);
    }

}
