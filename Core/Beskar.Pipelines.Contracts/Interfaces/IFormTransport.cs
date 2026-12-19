using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional transport capability exposing parsed HTTP form fields (<c>application/x-www-form-urlencoded</c> or <c>multipart/form-data</c>)
/// and uploaded <see cref="FormFilePart"/> entries without coupling handlers to ASP.NET Core.
/// </summary>
public interface IFormTransport
{
   /// <summary>Attempts to read a form field value by case-insensitive field name.</summary>
   public bool TryGetFormField(string name, [NotNullWhen(true)] out string? value);

   /// <summary>Uploaded multipart files attached to the current request.</summary>
   public IReadOnlyList<FormFilePart> Files { get; }
}
