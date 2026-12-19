using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Static abstract factory allowing compile-time stages to short-circuit with a typed <see cref="PipelineError"/> without boxing or reflection.
/// </summary>
public interface IPipelineFailureFactory<out TSelf>
   where TSelf : IPipelineFailureFactory<TSelf>
{
   /// <summary>Creates a failure instance representing <paramref name="error"/>.</summary>
   public static abstract TSelf FromError(in PipelineError error);
}
