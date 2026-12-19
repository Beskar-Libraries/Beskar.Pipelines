using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;

namespace Beskar.Pipelines.Observability;

/// <summary>
/// Lock-free OpenTelemetry metrics collector and atomic snapshot counter for <c>Beskar.Pipelines</c>.
/// </summary>
public sealed class PipelineMetrics : IDisposable
{
   /// <summary>OpenTelemetry meter name emitted by <c>Beskar.Pipelines</c>.</summary>
   public const string MeterName = "Beskar.Pipelines";

   private readonly Meter _meter;
   private readonly Counter<long> _requestsCounter;
   private readonly Counter<long> _authFailuresCounter;
   private readonly Counter<long> _rateLimitHitsCounter;
   private readonly Counter<long> _validationFailuresCounter;
   private readonly Counter<long> _timeoutsCounter;
   private readonly Counter<long> _exceptionsCounter;
   private readonly Counter<long> _idempotentReplaysCounter;
   private readonly Counter<long> _retriesCounter;
   private readonly Counter<long> _concurrencyRejectionsCounter;
   private readonly Counter<long> _cacheHitsCounter;
   private readonly Histogram<double> _durationMsHistogram;

   private long _totalRequests;
   private long _authFailures;
   private long _rateLimitHits;
   private long _validationFailures;
   private long _timeouts;
   private long _unhandledExceptions;
   private long _idempotentReplays;
   private long _retries;
   private long _concurrencyRejections;
   private long _cacheHits;

   /// <summary>Initializes a new <see cref="PipelineMetrics"/> collector.</summary>
   public PipelineMetrics()
   {
      _meter = new Meter(MeterName, "1.0.0");

      _requestsCounter = _meter.CreateCounter<long>("beskar.pipelines.requests", unit: "{request}");
      _authFailuresCounter = _meter.CreateCounter<long>("beskar.pipelines.auth_failures", unit: "{failure}");
      _rateLimitHitsCounter = _meter.CreateCounter<long>("beskar.pipelines.rate_limit_hits", unit: "{hit}");
      _validationFailuresCounter = _meter.CreateCounter<long>("beskar.pipelines.validation_failures", unit: "{failure}");
      _timeoutsCounter = _meter.CreateCounter<long>("beskar.pipelines.timeouts", unit: "{timeout}");
      _exceptionsCounter = _meter.CreateCounter<long>("beskar.pipelines.unhandled_exceptions", unit: "{exception}");
      _idempotentReplaysCounter = _meter.CreateCounter<long>("beskar.pipelines.idempotent_replays", unit: "{replay}");
      _retriesCounter = _meter.CreateCounter<long>("beskar.pipelines.retries", unit: "{retry}");
      _concurrencyRejectionsCounter = _meter.CreateCounter<long>("beskar.pipelines.concurrency_rejections", unit: "{rejection}");
      _cacheHitsCounter = _meter.CreateCounter<long>("beskar.pipelines.cache_hits", unit: "{hit}");
      _durationMsHistogram = _meter.CreateHistogram<double>("beskar.pipelines.duration", unit: "ms");
   }

   internal Meter Meter => _meter;

   /// <summary>Records a completed request and its elapsed duration in milliseconds.</summary>
   public void RecordRequest(double durationMs)
   {
      Increment(ref _totalRequests, _requestsCounter);

      if (_durationMsHistogram.Enabled)
      {
         _durationMsHistogram.Record(durationMs);
      }
   }

   /// <summary>Records an authentication or authorization rejection.</summary>
   public void RecordAuthFailure()
      => Increment(ref _authFailures, _authFailuresCounter);

   /// <summary>Records a rate-limit rejection.</summary>
   public void RecordRateLimitHit()
      => Increment(ref _rateLimitHits, _rateLimitHitsCounter);

   /// <summary>Records a validation failure.</summary>
   public void RecordValidationFailure()
      => Increment(ref _validationFailures, _validationFailuresCounter);

   /// <summary>Records a request timeout.</summary>
   public void RecordTimeout()
      => Increment(ref _timeouts, _timeoutsCounter);

   /// <summary>Records an unhandled exception intercepted by the fault boundary.</summary>
   public void RecordUnhandledException()
      => Increment(ref _unhandledExceptions, _exceptionsCounter);

   /// <summary>Records a deduplicated idempotent replay.</summary>
   public void RecordIdempotentReplay()
      => Increment(ref _idempotentReplays, _idempotentReplaysCounter);

   /// <summary>Records a transient retry attempt.</summary>
   public void RecordRetry()
      => Increment(ref _retries, _retriesCounter);

   /// <summary>Records a bulkhead concurrency limit rejection.</summary>
   public void RecordConcurrencyRejection()
      => Increment(ref _concurrencyRejections, _concurrencyRejectionsCounter);

   /// <summary>Records a response cache hit.</summary>
   public void RecordCacheHit()
      => Increment(ref _cacheHits, _cacheHitsCounter);

   /// <summary>Captures a point-in-time snapshot of all atomic counters.</summary>
   public PipelineMetricsSnapshot CaptureSnapshot()
      => new(
         Volatile.Read(ref _totalRequests),
         Volatile.Read(ref _authFailures),
         Volatile.Read(ref _rateLimitHits),
         Volatile.Read(ref _validationFailures),
         Volatile.Read(ref _timeouts),
         Volatile.Read(ref _unhandledExceptions),
         Volatile.Read(ref _idempotentReplays),
         Volatile.Read(ref _retries),
         Volatile.Read(ref _concurrencyRejections),
         Volatile.Read(ref _cacheHits));

   /// <inheritdoc />
   public void Dispose()
      => _meter.Dispose();

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static void Increment(ref long field, Counter<long> counter)
   {
      Interlocked.Increment(ref field);

      if (counter.Enabled)
      {
         counter.Add(1);
      }
   }
}
