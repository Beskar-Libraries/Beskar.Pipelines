namespace Beskar.Pipelines.Generator.Models;

internal enum HttpParamSource : byte
{
   Body = 0,
   Route = 1,
   Query = 2,
   Header = 3,
   Cookie = 4,
   Form = 5
}
