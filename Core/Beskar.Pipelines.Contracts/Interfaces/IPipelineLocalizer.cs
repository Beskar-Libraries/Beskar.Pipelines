namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable localization provider resolving language-specific messages for stages and handlers.
/// </summary>
public interface IPipelineLocalizer
{
   /// <summary>Returns the localized string for <paramref name="key"/> in <paramref name="language"/>, falling back cleanly when missing.</summary>
   public string GetString(string language, string key);
}
