using WopiHost.Abstractions;

namespace WopiHost.Core.Infrastructure;

/// <summary>
/// Stands in for <see cref="DefaultWopiNewChildFileNegotiator"/> on a host without an
/// <see cref="IWopiWritableStorageProvider"/>; every negotiation is <see cref="WopiNewChildFileResult.NotImplemented"/>.
/// </summary>
internal sealed class UnavailableNewChildFileNegotiator : IWopiNewChildFileNegotiator
{
    public Task<WopiNewChildFileResult> NegotiateAsync(WopiNewChildFileRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<WopiNewChildFileResult>(new WopiNewChildFileResult.NotImplemented());
}
