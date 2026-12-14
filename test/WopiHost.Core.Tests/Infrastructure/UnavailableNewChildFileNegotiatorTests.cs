using System.Security.Claims;
using WopiHost.Abstractions;
using WopiHost.Core.Infrastructure;

namespace WopiHost.Core.Tests.Infrastructure;

public class UnavailableNewChildFileNegotiatorTests
{
    [Fact]
    public async Task Every_Negotiation_Is_Not_Implemented()
    {
        var negotiator = new UnavailableNewChildFileNegotiator();

        var result = await negotiator.NegotiateAsync(
            new WopiNewChildFileRequest(
                ContainerId: "container",
                SuggestedTarget: ".txt",
                RelativeTarget: null,
                OverwriteRelativeTarget: false,
                SuggestedExtensionFallbackStem: "file",
                User: new ClaimsPrincipal()),
            TestContext.Current.CancellationToken);

        Assert.IsType<WopiNewChildFileResult.NotImplemented>(result);
    }
}
