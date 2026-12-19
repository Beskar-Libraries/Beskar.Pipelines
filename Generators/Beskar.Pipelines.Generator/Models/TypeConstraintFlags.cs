namespace Beskar.Pipelines.Generator.Models;

[Flags]
internal enum TypeConstraintFlags : byte
{
   None = 0,
   ReferenceType = 1 << 0,
   ValueType = 1 << 1,
   Unmanaged = 1 << 2,
   Constructor = 1 << 3,
   NotNull = 1 << 4
}
