using Beskar.Memory.Pools;
using Microsoft.AspNetCore.Http;

namespace Beskar.Pipelines.AspNetCore.Transport;

/// <summary>
/// Shared lock-free pool of <see cref="AspNetTransportContext"/> adapters avoiding per-request wrapper allocations.
/// </summary>
public sealed class AspNetTransportPool
{
   /// <summary>Shared default pool instance.</summary>
   public static AspNetTransportPool Shared { get; } = new();

   private readonly ObjectPool<AspNetTransportContext> _pool;

   /// <summary>Initializes a new <see cref="AspNetTransportPool"/>.</summary>
   public AspNetTransportPool(int maxSize = 1024)
   {
      var clamped = Math.Max(1, maxSize);
      _pool = new ObjectPool<AspNetTransportContext>(new ObjectPoolOptions<AspNetTransportContext>
      {
         FactoryFunc = static () => new AspNetTransportContext(),
         ReturnFunc = static _ => true,
         MaxSize = clamped,
         InitialSize = Math.Min(16, clamped)
      });
   }

   /// <summary>Rents an <see cref="AspNetTransportContext"/> bound to <paramref name="httpContext"/>.</summary>
   public AspNetTransportLease Rent(HttpContext httpContext)
   {
      ArgumentNullException.ThrowIfNull(httpContext);

      var ctx = _pool.Get(null);
      var generation = ctx.BindForPool(httpContext);
      return new AspNetTransportLease(this, ctx, generation);
   }

   internal void Return(AspNetTransportContext context, long expectedGeneration)
   {
      if (context.TryClaimReturn(expectedGeneration))
      {
         _pool.Return(context);
      }
   }
}
