using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class UploadBlobHandler : ICommandHandler<UploadBlobCommand, PipelineResult<long>>
{
   public async ValueTask<PipelineResult<long>> HandleAsync(
      UploadBlobCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!context.Transport.TryGetFeature<IInputPipeTransport>(out var input))
      {
         return PipelineResult<long>.Fail(PipelineError.Validation("pipe.missing", "Missing input pipe."));
      }

      long total = 0;

      while (true)
      {
         var read = await input.InputPipe.ReadAsync(ct);
         total += read.Buffer.Length;
         input.InputPipe.AdvanceTo(read.Buffer.End);

         if (read.IsCompleted)
         {
            break;
         }
      }

      return PipelineResult<long>.Ok(total);
   }
}
