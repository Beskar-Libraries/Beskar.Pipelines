using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Helpers.Diagnostics;

internal readonly record struct DiagnosticSpec(
   string DiagnosticId,
   SequenceArray<string> Arguments,
   LocationSpec? Location = null,
   string? DeduplicationKey = null);
