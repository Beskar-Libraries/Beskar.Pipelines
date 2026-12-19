using Beskar.Memory.Pools;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Singleton lock-free pool of reusable <see cref="PipelineContext"/> instances backed by <c>Beskar.Memory.Pools.ObjectPool&lt;T&gt;</c>.
/// </summary>
public sealed class PipelineContextPool
{
   private readonly ObjectPool<PipelineContext> _pool;
   private readonly TimeProvider _timeProvider;

   /// <summary>Initializes a new <see cref="PipelineContextPool"/>.</summary>
   public PipelineContextPool(TimeProvider? timeProvider = null, int maxSize = 1024)
   {
      _timeProvider = timeProvider ?? TimeProvider.System;
      var clampedMax = Math.Max(1, maxSize);

      _pool = new ObjectPool<PipelineContext>(new ObjectPoolOptions<PipelineContext>
      {
         FactoryFunc = static () => new PipelineContext(),
         ReturnFunc = static ctx => ctx.TryReset(),
         MaxSize = clampedMax,
         InitialSize = Math.Min(16, clampedMax)
      });
   }

   /// <summary>Rents and initializes a <see cref="PipelineContext"/> for <paramref name="transport"/>.</summary>
   public PipelineContext Rent(ITransportContext transport)
   {
      ArgumentNullException.ThrowIfNull(transport);

      var context = _pool.Get(null);
      context.Initialize(transport, _timeProvider.GetTimestamp());
      return context;
   }

   /// <summary>Resets and returns <paramref name="context"/> to the pool.</summary>
   public void Return(PipelineContext context)
   {
      ArgumentNullException.ThrowIfNull(context);

      _pool.Return(context);
   }
}
