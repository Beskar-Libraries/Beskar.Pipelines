using System.Globalization;

namespace Beskar.Pipelines.Stages;

internal static class RateLimitFormattingCache
{
   private static readonly string[] CachedSmallIntegers = CreateSmallIntegerCache(1024);

   public static string FormatInt(int value)
      => (uint)value < (uint)CachedSmallIntegers.Length
         ? CachedSmallIntegers[value]
         : value.ToString(CultureInfo.InvariantCulture);

   private static string[] CreateSmallIntegerCache(int maxInclusive)
   {
      var arr = new string[maxInclusive + 1];

      for (var i = 0; i < arr.Length; i++)
      {
         arr[i] = i.ToString(CultureInfo.InvariantCulture);
      }

      return arr;
   }
}
