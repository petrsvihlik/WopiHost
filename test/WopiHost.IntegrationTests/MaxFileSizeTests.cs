using System.Net;
using WopiHost.Abstractions;
using WopiHost.Core.Models;
using WopiHost.IntegrationTests.Fixtures;
using Xunit;

namespace WopiHost.IntegrationTests;

/// <summary>
/// Covers <see cref="WopiHostOptions.MaxFileSize"/> on <c>PutFile</c> and <c>PutRelativeFile</c>, for bodies
/// that declare their size via <c>Content-Length</c> and for chunked bodies that don't. An oversized
/// chunked body must answer 413 without touching the stored file.
/// </summary>
public sealed class MaxFileSizeTests : IDisposable
{
    private const string SigningSecret = "max-file-size-tests-shared-key-32b!";
    private const long MaxFileSize = 16;
    private static readonly FixtureUser s_user = new("size-user", "Size User", "size@example.com");
    private static readonly byte[] s_original = "original"u8.ToArray();
    private static readonly byte[] s_small = "fits"u8.ToArray();
    private static readonly byte[] s_oversized = new byte[(MaxFileSize * 4) + 1];

    private readonly string _tempRoot;
    private readonly WopiBackendFactory _backend;
    private readonly string _rootContainerId;

    public MaxFileSizeTests()
    {
        _tempRoot = Path.Join(Path.GetTempPath(), $"wopi-size-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _backend = new WopiBackendFactory(SigningSecret, storageRootPath: _tempRoot, configureServices: services =>
        {
            services.PostConfigure<WopiHostOptions>(o => o.MaxFileSize = MaxFileSize);
            services.AddTransient<IStartupFilter, StripContentLengthStartupFilter>();
        });

        using var scope = _backend.Services.CreateScope();
        _rootContainerId = scope.ServiceProvider.GetRequiredService<IWopiStorageProvider>().RootContainer.Identifier;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PutFile_OversizedBody_Returns_413_AndLeavesFileUntouched(bool chunked)
    {
        var (fileId, diskPath) = await CreateFileAsync(s_original);
        var token = await FixtureTokens.MintFileTokenAsync(_backend, s_user, fileId, WopiFilePermissions.UserCanWrite);
        using var client = _backend.CreateClient();
        await LockAsync(client, fileId, token, "size-lock");

        using var req = new HttpRequestMessage(HttpMethod.Put, $"/wopi/files/{fileId}/contents?access_token={Uri.EscapeDataString(token)}")
        {
            Content = Body(s_oversized, chunked),
        };
        req.Headers.Add("X-WOPI-Lock", "size-lock");
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
        Assert.Equal(s_original, await File.ReadAllBytesAsync(diskPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PutFile_ChunkedBodyWithinLimit_Returns_200_AndWritesContents()
    {
        var (fileId, diskPath) = await CreateFileAsync(s_original);
        var token = await FixtureTokens.MintFileTokenAsync(_backend, s_user, fileId, WopiFilePermissions.UserCanWrite);
        using var client = _backend.CreateClient();
        await LockAsync(client, fileId, token, "size-lock");

        using var req = new HttpRequestMessage(HttpMethod.Put, $"/wopi/files/{fileId}/contents?access_token={Uri.EscapeDataString(token)}")
        {
            Content = Body(s_small, chunked: true),
        };
        req.Headers.Add("X-WOPI-Lock", "size-lock");
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(s_small, await File.ReadAllBytesAsync(diskPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PutRelativeFile_OversizedChunkedBody_Returns_413_AndCreatesNoFile()
    {
        var (fileId, _) = await CreateFileAsync(s_original);
        var token = await FixtureTokens.MintFileTokenAsync(_backend, s_user, fileId, WopiFilePermissions.UserCanWrite);
        using var client = _backend.CreateClient();
        var target = $"relative-{Guid.NewGuid():N}.txt";

        using var req = new HttpRequestMessage(HttpMethod.Post, $"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}")
        {
            Content = Body(s_oversized, chunked: true),
        };
        req.Headers.Add("X-WOPI-Override", "PUT_RELATIVE");
        req.Headers.Add("X-WOPI-RelativeTarget", target);
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
        Assert.False(File.Exists(Path.Join(_tempRoot, target)));
    }

    [Fact]
    public async Task PutRelativeFile_ChunkedBodyWithinLimit_Returns_200_AndWritesContents()
    {
        var (fileId, _) = await CreateFileAsync(s_original);
        var token = await FixtureTokens.MintFileTokenAsync(_backend, s_user, fileId, WopiFilePermissions.UserCanWrite);
        using var client = _backend.CreateClient();
        var target = $"relative-{Guid.NewGuid():N}.txt";

        using var req = new HttpRequestMessage(HttpMethod.Post, $"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}")
        {
            Content = Body(s_small, chunked: true),
        };
        req.Headers.Add("X-WOPI-Override", "PUT_RELATIVE");
        req.Headers.Add("X-WOPI-RelativeTarget", target);
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(s_small, await File.ReadAllBytesAsync(Path.Join(_tempRoot, target), TestContext.Current.CancellationToken));
    }

    private async Task<(string FileId, string DiskPath)> CreateFileAsync(byte[] contents)
    {
        var fileName = $"size-{Guid.NewGuid():N}.bin";
        using var scope = _backend.Services.CreateScope();
        var writable = scope.ServiceProvider.GetRequiredService<IWopiWritableStorageProvider>();
        var file = await writable.CreateWopiChildFile(_rootContainerId, fileName)
            ?? throw new InvalidOperationException($"CreateWopiChildFile returned null for {fileName}");
        await using (var stream = await file.OpenWriteAsync())
        {
            await stream.WriteAsync(contents);
        }
        return (file.Identifier, Path.Join(_tempRoot, fileName));
    }

    private static async Task LockAsync(HttpClient client, string fileId, string token, string lockId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}");
        req.Headers.Add("X-WOPI-Override", "LOCK");
        req.Headers.Add("X-WOPI-Lock", lockId);
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    private static HttpContent Body(byte[] bytes, bool chunked)
    {
        var content = new ByteArrayContent(bytes);
        if (chunked) content.Headers.Add(StripContentLengthStartupFilter.MarkerHeader, "1");
        return content;
    }

    public void Dispose()
    {
        _backend.Dispose();
        try { Directory.Delete(_tempRoot, recursive: true); } catch (IOException) { /* best-effort cleanup */ }
    }

    /// <summary>
    /// Drops <c>Content-Length</c> from requests carrying <see cref="MarkerHeader"/>, so they reach the
    /// endpoints the way a chunked upload does. The in-memory test server always sends a length.
    /// </summary>
    private sealed class StripContentLengthStartupFilter : IStartupFilter
    {
        public const string MarkerHeader = "X-Test-Chunked";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.ContainsKey(MarkerHeader))
                {
                    context.Request.ContentLength = null;
                }
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
