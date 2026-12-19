using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct AuthMetadataSpec(
   bool IsRequired,
   SequenceArray<string> Roles,
   SequenceArray<string> Scopes);
