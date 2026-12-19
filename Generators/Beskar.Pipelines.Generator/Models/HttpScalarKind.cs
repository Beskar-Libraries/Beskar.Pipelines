namespace Beskar.Pipelines.Generator.Models;

internal enum HttpScalarKind : byte
{
   String = 0,
   Int32 = 1,
   Int64 = 2,
   Boolean = 3,
   Guid = 4,
   Double = 5,
   Decimal = 6,
   DateTimeOffset = 7,
   DateOnly = 8,
   TimeOnly = 9,
   Enum = 10,
   Unsupported = 255
}
