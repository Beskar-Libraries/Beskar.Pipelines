using System.IO.Pipelines;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional transport capability exposing a zero-copy <see cref="PipeReader"/> over the incoming request or stream payload.
/// Implemented by ASP.NET Core (<c>Request.BodyReader</c>), raw HTTP, WebSockets, and in-memory pipes.
/// </summary>
public interface IInputPipeTransport
{
   /// <summary>Zero-copy pipe reader for consuming incoming payload bytes incrementally.</summary>
   public PipeReader InputPipe { get; }

   /// <summary>Declared payload byte length, when known by the transport.</summary>
   public long? ContentLength { get; }

   /// <summary>Incoming MIME content type, when supplied by the transport.</summary>
   public string? ContentType { get; }
}
