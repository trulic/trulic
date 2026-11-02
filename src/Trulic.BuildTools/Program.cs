using Trulic.BuildTools;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);

if (args.Length != 1) return 2;
return args[0] switch
{
    "mutation-aggregate" => MutationReportAdapter.Run(Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable("BASELINE_RESULT") ?? "", Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") ?? "trulic/trulic", Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY"), Console.Out),
    "mutation-runtime" => MutationReportAdapter.Runtime(Directory.GetCurrentDirectory(), Console.Error),
    _ => 2,
};
