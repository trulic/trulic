using BenchmarkDotNet.Running;
using Trulic.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(LexerBenchmarks).Assembly).Run(args);
