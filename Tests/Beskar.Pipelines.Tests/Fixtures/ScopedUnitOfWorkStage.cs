using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineStage(465, Lifetime = ServiceLifetime.Scoped, Pipelines = ["uow"])]
public sealed class ScopedUnitOfWorkStage<TRequest, TResponse>(ScopedDbSession? session = null)
   : IPipelineStage<TRequest, TResponse>
{
   public async ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      if (session is null)
      {
         return await next.InvokeAsync(request, context, ct);
      }

      session.TransactionStarted = true;
      var fromContext = context.RequestServices?.GetService<ScopedDbSession>();
      context.SetItem("SameScopeAsRequestServices", ReferenceEquals(session, fromContext));

      var response = await next.InvokeAsync(request, context, ct);

      if (response is IPipelineResultInspectable inspectable && inspectable.TryGetError(out _))
      {
         session.RolledBack = true;
      }
      else
      {
         session.Committed = true;
      }

      return response;
   }
}
