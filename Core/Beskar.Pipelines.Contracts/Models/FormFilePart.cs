namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Transport-agnostic uploaded file descriptor exposed through <c>IFormTransport</c> without framework-specific dependencies.
/// </summary>
public sealed class FormFilePart
{
   private readonly Func<Stream> _openReadStream;

   /// <summary>Initializes a new <see cref="FormFilePart"/>.</summary>
   public FormFilePart(
      string fieldName,
      string fileName,
      string contentType,
      long length,
      Func<Stream> openReadStream)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
      ArgumentNullException.ThrowIfNull(fileName);
      ArgumentNullException.ThrowIfNull(contentType);
      ArgumentOutOfRangeException.ThrowIfNegative(length);
      ArgumentNullException.ThrowIfNull(openReadStream);

      FieldName = fieldName;
      FileName = fileName;
      ContentType = contentType;
      Length = length;
      _openReadStream = openReadStream;
   }

   /// <summary>Multipart form field name.</summary>
   public string FieldName { get; }

   /// <summary>Client-supplied file name (treat as untrusted input before storing on disk).</summary>
   public string FileName { get; }

   /// <summary>Reported MIME content type of the uploaded part.</summary>
   public string ContentType { get; }

   /// <summary>Reported byte length of the uploaded file.</summary>
   public long Length { get; }

   /// <summary>Opens a readable stream over the uploaded file contents.</summary>
   public Stream OpenReadStream()
      => _openReadStream();
}
