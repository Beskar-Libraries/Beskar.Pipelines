using System.Reflection;
using Beskar.Pipelines.Audit.Attributes;

namespace Beskar.Pipelines.Audit.Internal;

internal static class AuditTypeMetadataCache<TRequest>
{
   public static readonly AuditedAttribute? Attribute = typeof(TRequest).GetCustomAttribute<AuditedAttribute>(inherit: false);
   public static readonly string RequestTypeName = typeof(TRequest).Name;
   public static readonly string DefaultEventCode = AuditStageRecorder.DeriveDefaultEventCode(RequestTypeName);
}
