using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Domain;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

public sealed class DownloadArtifactHandler(InMemoryArtifactStore store)
   : IQueryHandler<DownloadArtifactQuery, PipelineResult<PipelineUnit>>
{
   public async ValueTask<PipelineResult<PipelineUnit>> HandleAsync(
      DownloadArtifactQuery query,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!store.TryGet(query.Name, out var bytes))
      {
         return PipelineResult<PipelineUnit>.Fail(PipelineError.NotFound("artifact.not_found", "Artifact was not found."));
      }

      if (!context.Transport.TryGetFeature<IOutputPipeTransport>(out var output))
      {
         return PipelineResult<PipelineUnit>.Fail(PipelineError.Unexpected("download.missing_pipe", "Output pipe unavailable."));
      }

      output.SetContentType("application/octet-stream");
      await output.OutputPipe.WriteAsync(bytes, ct).ConfigureAwait(false);
      await output.OutputPipe.FlushAsync(ct).ConfigureAwait(false);

      return PipelineUnit.Ok;
   }
}
