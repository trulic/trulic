using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Tests for <see cref="EmitNamespaceResolver"/> (#306, ADR-0006): the single
/// source of truth mapping a module + project config to the C# namespace its
/// generated code lands in. Resolution is: <c>trulic.json</c>
/// <c>namespace_prefix</c> &gt; bare module name. The prefix is always
/// prepended to the module name — never a replacement. The file-level
/// <c>namespace</c> clause was removed (ADR-0014); the emit namespace is a
/// config-only concern.
/// </summary>
public class EmitNamespaceResolverTests
{
    private static TrulicProjectConfig ConfigWithPrefix(string? prefix) => new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>(),
        NamespacePrefix: prefix);

    [Fact]
    public void NoPrefixAnywhere_ResolvesToModuleName()
    {
        var module = TrulicParser.Parse("module Examples.Core");

        Assert.Equal("Examples.Core", EmitNamespaceResolver.Resolve(module, null));
        Assert.Equal("Examples.Core", EmitNamespaceResolver.Resolve(module, TrulicProjectConfig.Empty));
    }

    [Fact]
    public void ConfigPrefix_PrependsPrefixToModuleName()
    {
        var module = TrulicParser.Parse("module Refunds");

        Assert.Equal(
            "Acme.Billing.Domain.Refunds",
            EmitNamespaceResolver.Resolve(module, ConfigWithPrefix("Acme.Billing.Domain")));
    }

    [Fact]
    public void ConfigPrefix_DottedModuleName_KeepsAllSegmentsAsSuffix()
    {
        var module = TrulicParser.Parse("module Examples.Core");

        Assert.Equal(
            "Acme.Examples.Core",
            EmitNamespaceResolver.Resolve(module, ConfigWithPrefix("Acme")));
    }

    // -----------------------------------------------------------------------
    // Extern modules: the consumer's json prefix never moves them, because
    // their bundled host implementation declares partial classes in a
    // namespace fixed by the library author (ADR-0005 / ADR-0006).
    // -----------------------------------------------------------------------

    [Fact]
    public void ExternModule_ConfigPrefix_DoesNotApply()
    {
        var module = TrulicParser.Parse("""
            extern module Standard.Security impl "Security.impl.cs"

            public extern Sha256(data: Bytes): Bytes
            """);

        Assert.Equal(
            "Standard.Security",
            EmitNamespaceResolver.Resolve(module, ConfigWithPrefix("Acme.Billing")));
    }
}
