using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Pooled per-request execution context shared across all pipeline stages and handlers without dictionary allocations on the hot path.
/// </summary>
public sealed class PipelineContext
{
   private const int MaxRetainedItemsCount = 16;

   private readonly Lock _itemsLock = new();

   private ITransportContext? _transport;
   private Dictionary<string, object?>? _items;

   /// <summary>Active transport adapter backing this request.</summary>
   public ITransportContext Transport => _transport
      ?? throw new InvalidOperationException("PipelineContext has not been initialized with a transport.");

   /// <summary>Authenticated principal resolved by the authorization stage, or <see cref="PipelinePrincipal.Anonymous"/>.</summary>
   public PipelinePrincipal Principal { get; set; } = PipelinePrincipal.Anonymous;

   /// <summary>Whether the current request has an authenticated principal.</summary>
   public bool IsAuthenticated => Principal.IsAuthenticated;

   /// <summary>Authenticated caller identifier, or empty when anonymous.</summary>
   public string UserId => Principal.UserId;

   /// <summary>Resolved BCP-47 primary language tag (for example, <c>"en"</c>, <c>"de"</c>, <c>"es"</c>).</summary>
   public string Language { get; set; } = "en";

   /// <summary>Resolved <see cref="CultureInfo"/> matching <see cref="Language"/>.</summary>
   public CultureInfo Culture { get; set; } = CultureInfo.InvariantCulture;

   /// <summary>Correlation identifier propagated across transports and logs.</summary>
   public string CorrelationId { get; set; } = string.Empty;

   /// <summary>High-resolution start timestamp captured at pipeline entry.</summary>
   public long StartedTimestamp { get; set; }

   /// <summary>Compile-time authorization requirement attached for the current request, if any.</summary>
   public AuthorizationRequirement? AuthorizationRequirement { get; set; }

   /// <summary>Compile-time rate-limit policy attached for the current request, if any.</summary>
   public RateLimitPolicy? RateLimitPolicy { get; set; }

   /// <summary>Compile-time idempotency policy attached for the current request, if any.</summary>
   public IdempotencyPolicy? IdempotencyPolicy { get; set; }

   /// <summary>Compile-time bulkhead concurrency policy attached for the current request, if any.</summary>
   public ConcurrencyLimitPolicy? ConcurrencyLimitPolicy { get; set; }

   /// <summary>Compile-time response cache policy attached for the current request, if any.</summary>
   public ResponseCachePolicy? ResponseCachePolicy { get; set; }

   /// <summary>Compile-time transient retry policy attached for the current request, if any.</summary>
   public RetryPolicy? RetryPolicy { get; set; }

   /// <summary>Compile-time timeout in milliseconds attached for the current request, if any.</summary>
   public int? TimeoutMilliseconds { get; set; }

   /// <summary>Simple name of the request currently executing in this context.</summary>
   public string RequestName { get; set; } = string.Empty;

   /// <summary>Request-scoped <see cref="IServiceProvider"/> for the active dispatch, enabling singleton stages to resolve request-scoped services such as an EF Core <c>DbContext</c>.</summary>
   public IServiceProvider? RequestServices { get; set; }

   /// <summary>When set to <see langword="true"/> by a stage or handler (for example bulkhead overload or feature kill switch), suppresses automatic retries in <c>RetryStage</c>.</summary>
   public bool SuppressRetry { get; set; }

   /// <summary>Stores a custom per-request item shared across stages and handlers (lazily allocated only on first write).</summary>
   public void SetItem<T>(string key, T value)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(key);

      lock (_itemsLock)
      {
         _items ??= new Dictionary<string, object?>(4, StringComparer.Ordinal);
         _items[key] = value;
      }
   }

   /// <summary>Retrieves a custom per-request item stored via <see cref="SetItem{T}"/>.</summary>
   public bool TryGetItem<T>(string key, [MaybeNullWhen(false)] out T value)
   {
      if (Volatile.Read(ref _items) is null)
      {
         value = default;
         return false;
      }

      lock (_itemsLock)
      {
         if (_items is not null && _items.TryGetValue(key, out var raw) && raw is T typed)
         {
            value = typed;
            return true;
         }
      }

      value = default;
      return false;
   }

   /// <summary>Removes a custom per-request item stored via <see cref="SetItem{T}"/>.</summary>
   public bool RemoveItem(string key)
   {
      if (Volatile.Read(ref _items) is null)
      {
         return false;
      }

      lock (_itemsLock)
      {
         return _items is not null && _items.Remove(key);
      }
   }

   /// <summary>Initializes this pooled context for a new execution.</summary>
   public void Initialize(ITransportContext transport, long startedTimestamp)
   {
      ArgumentNullException.ThrowIfNull(transport);

      _transport = transport;
      ClearPerRequestState();
      CorrelationId = transport.CorrelationId;
      StartedTimestamp = startedTimestamp;
   }

   /// <summary>Clears references before returning this instance to the pool.</summary>
   public void Reset()
   {
      _transport = null;
      ClearPerRequestState();
   }

   /// <summary>Atomically detaches the transport and resets state, returning <see langword="false"/> if already returned to a pool.</summary>
   public bool TryReset()
   {
      if (Interlocked.Exchange(ref _transport, null) is null)
      {
         return false;
      }

      ClearPerRequestState();
      return true;
   }

   private void ClearPerRequestState()
   {
      Principal = PipelinePrincipal.Anonymous;
      Language = "en";
      Culture = CultureInfo.InvariantCulture;
      CorrelationId = string.Empty;
      StartedTimestamp = 0;
      AuthorizationRequirement = null;
      RateLimitPolicy = null;
      IdempotencyPolicy = null;
      ConcurrencyLimitPolicy = null;
      ResponseCachePolicy = null;
      RetryPolicy = null;
      TimeoutMilliseconds = null;
      RequestName = string.Empty;
      RequestServices = null;
      SuppressRetry = false;

      if (Volatile.Read(ref _items) is not null)
      {
         lock (_itemsLock)
         {
            if (_items is not null)
            {
               if (_items.Count > MaxRetainedItemsCount)
               {
                  _items = null;
               }
               else
               {
                  _items.Clear();
               }
            }
         }
      }
   }
}
