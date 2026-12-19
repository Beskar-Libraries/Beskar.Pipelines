namespace Beskar.Pipelines.AspNetCore.Transport;

/// <summary>
/// Allocation-free disposable lease returning a pooled <see cref="AspNetTransportContext"/> when disposed.
/// </summary>
public readonly struct AspNetTransportLease : IDisposable
{
   private readonly AspNetTransportPool? _pool;

   internal AspNetTransportLease(AspNetTransportPool pool, AspNetTransportContext transport)
   {
      _pool = pool;
      Transport = transport;
   }

   /// <summary>Rented transport adapter.</summary>
   public AspNetTransportContext Transport { get; }

   /// <summary>Returns the transport adapter to its pool.</summary>
   public void Dispose()
   {
      if (_pool is not null && Transport is not null)
      {
         _pool.Return(Transport);
      }
   }
}
