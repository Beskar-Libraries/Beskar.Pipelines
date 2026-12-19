using System.Buffers;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Domain;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

public sealed class UploadArtifactHandler(InMemoryArtifactStore store)
   : ICommandHandler<UploadArtifactCommand, PipelineResult<ArtifactReceipt>>
{
   public async ValueTask<PipelineResult<ArtifactReceipt>> HandleAsync(
      UploadArtifactCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!context.Transport.TryGetFeature<IInputPipeTransport>(out var input))
      {
         return PipelineResult<ArtifactReceipt>.Fail(PipelineError.Validation("upload.missing_pipe", "Missing request body."));
      }

      var reader = input.InputPipe;
      var buffer = new ArrayBufferWriter<byte>();

      while (true)
      {
         var result = await reader.ReadAsync(ct).ConfigureAwait(false);
         var seq = result.Buffer;

         foreach (var segment in seq)
         {
            buffer.Write(segment.Span);
         }

         reader.AdvanceTo(seq.End);

         if (result.IsCompleted)
         {
            break;
         }
      }

      var bytes = buffer.WrittenSpan.ToArray();
      store.Save(command.Name, bytes);

      return PipelineResult<ArtifactReceipt>.Ok(new ArtifactReceipt(command.Name, bytes.Length));
   }
}
