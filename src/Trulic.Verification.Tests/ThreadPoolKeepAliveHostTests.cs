using System;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// This suite runs generated code from collectible load contexts on parallel
/// test collections, the shape that crashed it (#524). Its host must keep its
/// thread-pool threads (ADR-0043).
/// </summary>
public class ThreadPoolKeepAliveHostTests
{
    [Fact]
    public void TheTestHost_KeepsItsThreadPoolThreads() =>
        Assert.Equal("-1", AppContext.GetData("System.Threading.ThreadPool.ThreadTimeoutMs")?.ToString());
}
