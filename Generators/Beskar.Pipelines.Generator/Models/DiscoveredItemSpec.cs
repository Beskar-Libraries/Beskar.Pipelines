using Beskar.Pipelines.Generator.Helpers.Diagnostics;
using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct DiscoveredItemSpec(
   DiscoveredCodeSpec Code,
   SequenceArray<CandidateLocationSpec> Locations,
   SequenceArray<DiagnosticSpec> Diagnostics);
