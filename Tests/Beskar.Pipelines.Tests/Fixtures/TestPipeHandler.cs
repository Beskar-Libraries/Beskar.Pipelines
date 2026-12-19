using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestPipeHandler : ICommandHandler<TestPipeCommand, PipelineResult<long>>
{
   public async ValueTask<PipelineResult<long>> HandleAsync(
      TestPipeCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!context.Transport.TryGetFeature<IInputPipeTransport>(out var input))
      {
         return PipelineResult<long>.Fail(PipelineError.Validation("pipe.no_input", "No input pipe."));
      }

      context.Transport.TryGetFeature<IOutputPipeTransport>(out var output);
      output?.SetContentType("application/octet-stream");

      long total = 0;

      while (true)
      {
         var read = await input.InputPipe.ReadAsync(ct).ConfigureAwait(false);
         var buffer = read.Buffer;

         foreach (var segment in buffer)
         {
            total += segment.Length;

            if (output is not null)
            {
               await output.OutputPipe.WriteAsync(segment, ct).ConfigureAwait(false);
            }
         }

         input.InputPipe.AdvanceTo(buffer.End);

         if (read.IsCompleted)
         {
            break;
         }
      }

      if (output is not null)
      {
         await output.OutputPipe.FlushAsync(ct).ConfigureAwait(false);
         await output.OutputPipe.CompleteAsync().ConfigureAwait(false);
      }

      return PipelineResult<long>.Ok(total);
   }
}
