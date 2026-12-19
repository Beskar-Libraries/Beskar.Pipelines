using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.FeatureFlags.Models;

internal readonly record struct ResolvedFeatureGate(
   string FlagKey,
   bool DefaultValue,
   string ErrorCode,
   PipelineErrorKind ErrorKind,
   int? RetryAfterSeconds);
