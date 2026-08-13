using System;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Capabilities.TestFramework;

namespace Trulic.Testing;

/// <summary>
/// The hook the generated entry point calls. The MSBuild targets this package
/// ships name this type in a <c>TestingPlatformBuilderHook</c> item, so the
/// adopter's project holds a <c>PackageReference</c>, a
/// <c>ProjectReference</c> to the domain project, and no source file
/// (ADR-0022).
/// </summary>
public static class TrulicTestingPlatformBuilderHook
{
    /// <summary>Registers <see cref="TrulicTestFramework"/> on the builder.</summary>
    public static void AddExtensions(ITestApplicationBuilder builder, string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.RegisterTestFramework(
            _ => new TestFrameworkCapabilities(),
            (_, _) => new TrulicTestFramework());
    }
}
