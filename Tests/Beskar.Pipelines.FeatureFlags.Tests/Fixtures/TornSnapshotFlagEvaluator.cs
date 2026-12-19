using System.Text.Json.Serialization.Metadata;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class TornSnapshotFlagEvaluator(
   IFlagEvaluator inner,
   Action onFirstEmptyEvaluation)
   : IFlagEvaluator
{
   private int _emptyEvalCount;

   public int TotalEvaluateBoolCalls { get; private set; }

   public bool IsGlobalKillSwitchActive => inner.IsGlobalKillSwitchActive;

   public FlagSnapshot GetSnapshot()
      => inner.GetSnapshot();

   public FlagEvaluation<FlagValue> EvaluateRaw(string key, FlagValue defaultValue, FlagContext? context = null)
      => inner.EvaluateRaw(key, defaultValue, context);

   public FlagEvaluation<bool> EvaluateBool(string key, bool defaultValue = false, FlagContext? context = null)
   {
      TotalEvaluateBoolCalls++;

      if (ReferenceEquals(context, FlagContext.Empty) && Interlocked.Increment(ref _emptyEvalCount) == 1)
      {
         onFirstEmptyEvaluation();
      }

      return inner.EvaluateBool(key, defaultValue, context);
   }

   public FlagEvaluation<int> EvaluateInt32(string key, int defaultValue = 0, FlagContext? context = null)
      => inner.EvaluateInt32(key, defaultValue, context);

   public FlagEvaluation<long> EvaluateInt64(string key, long defaultValue = 0, FlagContext? context = null)
      => inner.EvaluateInt64(key, defaultValue, context);

   public FlagEvaluation<double> EvaluateDouble(string key, double defaultValue = 0, FlagContext? context = null)
      => inner.EvaluateDouble(key, defaultValue, context);

   public FlagEvaluation<decimal> EvaluateDecimal(string key, decimal defaultValue = 0, FlagContext? context = null)
      => inner.EvaluateDecimal(key, defaultValue, context);

   public FlagEvaluation<string> EvaluateString(string key, string defaultValue = "", FlagContext? context = null)
      => inner.EvaluateString(key, defaultValue, context);

   public FlagEvaluation<TimeSpan> EvaluateTimeSpan(string key, TimeSpan defaultValue = default, FlagContext? context = null)
      => inner.EvaluateTimeSpan(key, defaultValue, context);

   public FlagEvaluation<DateTimeOffset> EvaluateDateTimeOffset(string key, DateTimeOffset defaultValue = default, FlagContext? context = null)
      => inner.EvaluateDateTimeOffset(key, defaultValue, context);

   public FlagEvaluation<string> EvaluateJson(string key, string defaultJson = "{}", FlagContext? context = null)
      => inner.EvaluateJson(key, defaultJson, context);

   public FlagEvaluation<T> EvaluateJson<T>(string key, JsonTypeInfo<T> typeInfo, T defaultValue, FlagContext? context = null)
      => inner.EvaluateJson(key, typeInfo, defaultValue, context);
}
