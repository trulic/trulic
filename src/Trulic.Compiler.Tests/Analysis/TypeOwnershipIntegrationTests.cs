using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TypeOwnershipIntegrationTests
{
    [Theory]
    [InlineData(false, "private")]
    [InlineData(true, "private")]
    [InlineData(false, "public")]
    [InlineData(true, "public")]
    [InlineData(false, "contested")]
    [InlineData(true, "contested")]
    public void VisibleOwner_UsesTheSameOwnershipDecisionAsRecovery(bool reverse, string candidate)
    {
        var left = TrulicParser.Parse("module Ownership.Left private shape Item { Value: Integer }");
        var right = TrulicParser.Parse("module Ownership.Right "
            + (candidate == "private" ? "private " : "") + "shape Item { Value: Integer }");
        if (candidate == "contested")
            left = TrulicParser.Parse("module Ownership.Left shape Item { Value: Integer }");
        var imports = reverse ? "import Ownership.Right import Ownership.Left" : "import Ownership.Left import Ownership.Right";
        var use = TrulicParser.Parse("module Ownership.Use " + (candidate == "private" ? "import Ownership.Left" : imports));
        var lookup = UfcsRewriter.BuildModuleLookup([left, right, use]);
        var result = VariantDomains.ResolveTypeOwnership(use, "Item", lookup);
        Assert.Equal(candidate == "contested", result.IsContested);
        Assert.Equal(candidate == "public", result.IsAccessible);
        Assert.Same(candidate == "public" ? right : candidate == "private" ? left : reverse ? right : left, result.Declaring);
        Assert.Same(result.Declaring, VariantDomains.TypeDeclaringModule(use, "Item", lookup));
        Assert.Same(candidate == "public" ? right : null,
            VariantDomains.VisibleTypeDeclaringModule(use, "Item", lookup));
        Assert.True(VariantDomains.BindsTypeName(use, "Item", lookup));
        Assert.Null(VariantDomains.VisibleTypeDeclaringModule(use, "Missing", lookup));
        Assert.Same(left, VariantDomains.VisibleTypeDeclaringModule(left, "Item", lookup));
    }
}
