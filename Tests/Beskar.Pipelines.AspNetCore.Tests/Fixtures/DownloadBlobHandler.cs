using System.Buffers;
using System.Text;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class DownloadBlobHandler : IQueryHandler<DownloadBlobQuery, PipelineResult<PipelineUnit>>
{
   public async ValueTask<PipelineResult<PipelineUnit>> HandleAsync(
      DownloadBlobQuery query,
      PipelineContext context,
      CancellationToken ct)
   {
      if (string.Equals(query.Name, "missing", StringComparison.Ordinal))
      {
         return PipelineResult<PipelineUnit>.Fail(PipelineError.NotFound("blob.not_found", "Blob not found."));
      }

      if (!context.Transport.TryGetFeature<IOutputPipeTransport>(out var output))
      {
         return PipelineResult<PipelineUnit>.Fail(PipelineError.Unexpected("pipe.missing", "Output pipe unavailable."));
      }

      output.SetContentType("application/octet-stream");

      if (string.Equals(query.Name, "mid-fail", StringComparison.Ordinal))
      {
         output.OutputPipe.Write("PARTIAL"u8);
         await output.OutputPipe.FlushAsync(ct);
         return PipelineResult<PipelineUnit>.Fail(PipelineError.Unavailable("blob.stream_interrupted", "Interrupted."));
      }

      output.OutputPipe.Write(Encoding.UTF8.GetBytes($"BLOB:{query.Name}"));
      await output.OutputPipe.FlushAsync(ct);
      return PipelineUnit.Ok;
   }
}
