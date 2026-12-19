using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Allocation-free self-validation contract automatically invoked by the compile-time validation stage before handlers run.
/// </summary>
public interface IValidatable
{
   /// <summary>Validates this request and outputs a localized <see cref="PipelineError"/> when invalid.</summary>
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error);
}
