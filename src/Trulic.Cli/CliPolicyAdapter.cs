using Trulic.Cli.BuildPolicy;
using Trulic.Compiler.Config;

namespace Trulic.Cli;

internal static class CliPolicyAdapter
{
    internal static FailOn FailureRules(TrulicProjectConfig? config)
    {
        var names = config?.Verify?.FailOn ?? VerifyConfig.DefaultFailOn;
        return new(Failed: names.Contains("failed"), Unverified: names.Contains("unverified"),
            Refused: names.Contains("refused"), Sampled: names.Contains("sampled"));
    }
}
