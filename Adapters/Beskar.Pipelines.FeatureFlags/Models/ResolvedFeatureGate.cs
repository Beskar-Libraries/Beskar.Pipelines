using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.FeatureFlags.Models;

internal readonly record struct ResolvedFeatureGate(
   string FlagKey,
   int Order,
   bool DefaultValue,
   string ErrorCode,
   PipelineErrorKind ErrorKind,
   int? RetryAfterSeconds);
