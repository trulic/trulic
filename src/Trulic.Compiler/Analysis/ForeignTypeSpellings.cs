using Trulic.Compiler.Analysis.TypeSpellingPolicy;

namespace Trulic.Compiler.Analysis;

public static class ForeignTypeSpellings
{
    public static bool IsForeign(string name) =>
        TypeSpellingPolicyFunctions.ForeignSpellingAdvice(name).Length > 0;

    public static string Message(string name) =>
        $"Type '{name}' is not a Trulic type; {TypeSpellingPolicyFunctions.ForeignSpellingAdvice(name)}";
}
