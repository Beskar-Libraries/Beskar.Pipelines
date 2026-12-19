using BenchmarkDotNet.Running;
using Beskar.Pipelines.Benchmarks.Suites;

BenchmarkSwitcher.FromTypes([
   typeof(PipelineHotPathBenchmarks),
   typeof(PipelineComparisonBenchmarks),
   typeof(PipelineAdapterBenchmarks)
]).Run(args);
