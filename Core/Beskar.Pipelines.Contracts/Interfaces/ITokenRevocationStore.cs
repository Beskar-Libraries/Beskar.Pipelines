namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable revocation store tracking invalidated session or token identifiers (<c>TokenId</c>) for immediate logout and compromise response.
/// </summary>
public interface ITokenRevocationStore
{
   /// <summary>Revokes <paramref name="tokenId"/> until <paramref name="expiresAtUtc"/>.</summary>
   public void Revoke(string tokenId, DateTimeOffset expiresAtUtc);

   /// <summary>Returns <see langword="true"/> when <paramref name="tokenId"/> has been revoked.</summary>
   public bool IsRevoked(string tokenId);
}
