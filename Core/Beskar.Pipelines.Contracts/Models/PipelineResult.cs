using System.Diagnostics.CodeAnalysis;
using System.Text;
using Beskar.Memory.Results;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Allocation-free pipeline outcome supporting compile-time stage short-circuiting without exceptions or boxing.
/// </summary>
public readonly record struct PipelineResult<T> : IPipelineFailureFactory<PipelineResult<T>>, IPipelineResultInspectable
{
   private readonly T? _value;
   private readonly PipelineError _error;

   private PipelineResult(T value)
   {
      IsSuccess = true;
      _value = value;
      _error = default;
   }

   private PipelineResult(in PipelineError error)
   {
      IsSuccess = false;
      _value = default;
      _error = error;
   }

   /// <summary>Whether the operation succeeded.</summary>
   public bool IsSuccess { get; }

   /// <summary>Whether the operation failed.</summary>
   public bool IsFailure => !IsSuccess;

   /// <summary>Result payload when <see cref="IsSuccess"/> is <see langword="true"/>.</summary>
   public T Value => IsSuccess
      ? _value!
      : throw new InvalidOperationException($"Cannot access Value on a failed PipelineResult ({_error.Code}: {_error.Message}).");

   /// <summary>Failure details when <see cref="IsFailure"/> is <see langword="true"/>.</summary>
   public PipelineError Error => !IsSuccess
      ? _error
      : throw new InvalidOperationException("Cannot access Error on a successful PipelineResult.");

   /// <summary>Creates a successful result.</summary>
   public static PipelineResult<T> Ok(T value)
      => new(value);

   /// <summary>Creates a failed result.</summary>
   public static PipelineResult<T> Fail(in PipelineError error)
      => new(in error);

   /// <inheritdoc />
   public static PipelineResult<T> FromError(in PipelineError error)
      => new(in error);

   /// <summary>Extracts the success value without throwing when the result represents a failure.</summary>
   public bool TryGetValue([MaybeNullWhen(false)] out T value)
   {
      if (IsSuccess)
      {
         value = _value!;
         return true;
      }

      value = default;
      return false;
   }

   /// <inheritdoc />
   public bool TryGetError(out PipelineError error)
   {
      if (!IsSuccess)
      {
         error = _error;
         return true;
      }

      error = default;
      return false;
   }

   /// <summary>Converts to a <see cref="Result{TSuccess, TError}"/> from <c>Beskar.Memory</c>.</summary>
   public Result<T, PipelineError> ToMemoryResult()
      => IsSuccess ? new Result<T, PipelineError>(_value!) : new Result<T, PipelineError>(_error);

   /// <summary>Implicitly wraps a success value.</summary>
   public static implicit operator PipelineResult<T>(T value)
      => new(value);

   /// <summary>Implicitly wraps a failure error.</summary>
   public static implicit operator PipelineResult<T>(PipelineError error)
      => new(in error);

   private bool PrintMembers(StringBuilder builder)
   {
      builder.Append("IsSuccess = ");
      builder.Append(IsSuccess);

      if (IsSuccess)
      {
         builder.Append(", Value = ");
         builder.Append(_value);
      }
      else
      {
         builder.Append(", Error = ");
         builder.Append(_error);
      }

      return true;
   }
}
