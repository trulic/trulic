using System;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Capabilities.TestFramework;

namespace Trulic.Testing;

public static class TrulicTestingPlatformBuilderHook
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.RegisterTestFramework(
            _ => new TestFrameworkCapabilities(),
            (_, _) => new TrulicTestFramework());
    }
}
