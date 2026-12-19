using System.IO.Pipelines;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional transport capability exposing a zero-copy <see cref="PipeWriter"/> for streaming outgoing response payloads directly.
/// </summary>
public interface IOutputPipeTransport
{
   /// <summary>Zero-copy pipe writer for streaming response bytes directly to the transport.</summary>
   public PipeWriter OutputPipe { get; }

   /// <summary>Sets the outgoing MIME content type before flushing bytes to <see cref="OutputPipe"/>.</summary>
   public void SetContentType(string contentType);
}
