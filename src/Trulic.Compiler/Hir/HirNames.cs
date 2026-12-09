using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Hir;

/// <summary>The spelling rules the binder applies to a name before it resolves it.</summary>
internal static class HirNames
{
    /// <summary>A name that starts lowercase names a value, so in a pattern it binds.</summary>
    public static bool IsValueName(string name) => ExpressionTypes.IsValueName(name);
}
