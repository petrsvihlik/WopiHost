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

    [Fact]
    public void Is_A_Forward_Only_Read_Stream()
    {
        using var source = new MemoryStream([1, 2]);
        using var bounded = new MaxFileSizeReadStream(source, maximumBytes: 2);
        var buffer = new byte[2];

        Assert.Equal(2, bounded.Read(buffer, 0, 2));
        Assert.True(bounded.CanRead);
        Assert.False(bounded.CanSeek);
        Assert.False(bounded.CanWrite);
        Assert.Throws<NotSupportedException>(() => bounded.Length);
        Assert.Throws<NotSupportedException>(() => bounded.Position);
        Assert.Throws<NotSupportedException>(() => bounded.Position = 0);
        Assert.Throws<NotSupportedException>(bounded.Flush);
        Assert.Throws<NotSupportedException>(() => bounded.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => bounded.SetLength(0));
        Assert.Throws<NotSupportedException>(() => bounded.Write(buffer, 0, 1));
    }

    [Fact]
    public async Task Array_ReadAsync_Enforces_The_Limit()
    {
        using var source = new MemoryStream([1, 2, 3]);
        await using var bounded = new MaxFileSizeReadStream(source, maximumBytes: 2);
        var buffer = new byte[3];

        await Assert.ThrowsAsync<BadHttpRequestException>(
            () => bounded.ReadAsync(buffer, 0, 3, TestContext.Current.CancellationToken));
    }
}
