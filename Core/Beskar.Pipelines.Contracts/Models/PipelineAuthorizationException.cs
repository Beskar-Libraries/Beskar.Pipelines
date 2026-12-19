namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Exception thrown when an authorized streaming query (<c>IStreamQuery&lt;T&gt;</c>) fails authentication or role/scope authorization.
/// </summary>
public sealed class PipelineAuthorizationException : UnauthorizedAccessException
{
   /// <summary>Initializes a new <see cref="PipelineAuthorizationException"/> carrying the localized <see cref="PipelineError"/>.</summary>
   public PipelineAuthorizationException(PipelineError error)
      : base(error.Message)
   {
      Error = error;
   }

   /// <summary>Structured unauthorized or forbidden pipeline error.</summary>
   public PipelineError Error { get; }
}
