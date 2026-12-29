using BenchmarkDotNet.Running;
using Trulic.Benchmarks;

// `--smoke` discovers every benchmark class in this assembly and runs its setup
// + each [Benchmark] method once, in-process, exiting non-zero if anything
// throws. BenchmarkDotNet itself swallows benchmark exceptions and still exits 0,
// so a Dry job can't be used as a smoke gate; this mode can. CI runs it so a
// broken benchmark (e.g. setup reading a path that was never written) fails the
// build instead of being invisible until someone runs the suite by hand. It is
// fast (seconds — no BDN process spawning) and the test projects don't reference
// this assembly, so it doesn't affect the coverage gate.
if (args.Length > 0 && args[0] == "--smoke")
{
    return await BenchmarkSmoke.RunAsync().ConfigureAwait(false);
}

if (args.Length > 0 && args[0] == "--live-mutation-stages")
{
    return await LiveEditorMutationBenchmarks.PrintStageBreakdownAsync().ConfigureAwait(false);
}

if (args.Length > 0 && args[0] == "--editor-report")
{
    return await EditorEditingBenchmarks.RunFullReportAsync().ConfigureAwait(false);
}

if (args is ["--verification-work"])
    return await VerificationWorkBenchmarks.MeasureAsync().ConfigureAwait(false);

if (args is ["--focused-check"])
    return await FocusedCheckBenchmarks.MeasureAsync().ConfigureAwait(false);

if (args is ["--compile-stages"])
    return await BaselineSuite.RunCompileStagesAsync().ConfigureAwait(false);

if (args.Length > 0 && args[0] == "--baseline")
    return await BaselineSuite.RunBaselineAsync(args[1..]).ConfigureAwait(false);

BenchmarkSwitcher.FromAssembly(typeof(LexerBenchmarks).Assembly).Run(args);
return 0;
