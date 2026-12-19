using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class UploadPayloadHandler : ICommandHandler<UploadPayloadCommand, PipelineResult<long>>
{
   public async ValueTask<PipelineResult<long>> HandleAsync(
      UploadPayloadCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!context.Transport.TryGetFeature<IInputPipeTransport>(out var input))
      {
         return PipelineResult<long>.Fail(PipelineError.Validation("upload.missing_pipe", "No input stream provided."));
      }

      var reader = input.InputPipe;
      long totalBytes = 0;

      while (true)
      {
         var read = await reader.ReadAsync(ct).ConfigureAwait(false);
         var buffer = read.Buffer;

         totalBytes += buffer.Length;
         reader.AdvanceTo(buffer.End);

         if (read.IsCompleted)
         {
            break;
         }
      }

      return PipelineResult<long>.Ok(totalBytes);
   }
}
