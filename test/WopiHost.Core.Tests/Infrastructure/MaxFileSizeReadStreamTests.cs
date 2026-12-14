using Microsoft.AspNetCore.Http;
using WopiHost.Core.Infrastructure;

namespace WopiHost.Core.Tests.Infrastructure;

public class MaxFileSizeReadStreamTests
{
    [Fact]
    public async Task Reads_Body_Up_To_The_Limit()
    {
        using var source = new MemoryStream([1, 2, 3, 4]);
        await using var bounded = new MaxFileSizeReadStream(source, maximumBytes: 4);
        using var target = new MemoryStream();

        await bounded.CopyToAsync(target, TestContext.Current.CancellationToken);

        byte[] expected = [1, 2, 3, 4];
        Assert.Equal(expected, target.ToArray());
    }

    [Fact]
    public async Task Throws_413_Once_The_Limit_Is_Exceeded()
    {
        using var source = new MemoryStream([1, 2, 3, 4, 5]);
        await using var bounded = new MaxFileSizeReadStream(source, maximumBytes: 4);
        using var target = new MemoryStream();

        var ex = await Assert.ThrowsAsync<BadHttpRequestException>(
            () => bounded.CopyToAsync(target, TestContext.Current.CancellationToken));

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, ex.StatusCode);
    }

    [Fact]
    public void Synchronous_Read_Enforces_The_Limit()
    {
        using var source = new MemoryStream([1, 2, 3]);
        using var bounded = new MaxFileSizeReadStream(source, maximumBytes: 2);

        Assert.Throws<BadHttpRequestException>(() => bounded.CopyTo(Stream.Null));
    }
}
