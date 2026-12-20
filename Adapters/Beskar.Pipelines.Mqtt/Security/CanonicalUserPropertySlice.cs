namespace Beskar.Pipelines.Mqtt.Security;

internal readonly struct CanonicalUserPropertySlice(int keyOffset, int keyLength, int valueOffset, int valueLength)
{
   public int KeyOffset { get; } = keyOffset;

   public int KeyLength { get; } = keyLength;

   public int ValueOffset { get; } = valueOffset;

   public int ValueLength { get; } = valueLength;
}
