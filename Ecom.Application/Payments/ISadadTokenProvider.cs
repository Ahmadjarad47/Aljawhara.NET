using Ecom.Application.Services;

namespace Ecom.Application.Payments;

/// <summary>
/// Sadad's two-step authentication handshake. Separate from the transaction store so the
/// payment gateway depends on credentials alone, not on transaction CRUD.
/// </summary>
public interface ISadadTokenProvider
{
    Task<TokenResponse> GenerateTokensAsync(CancellationToken cancellationToken = default);
}
