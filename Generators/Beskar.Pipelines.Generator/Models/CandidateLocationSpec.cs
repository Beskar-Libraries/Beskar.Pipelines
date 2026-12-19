using Beskar.Pipelines.Generator.Helpers.Diagnostics;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct CandidateLocationSpec(
   string Key,
   LocationSpec? Location);
