using System.Net;
using System.Text.Json;
using WopiHost.Abstractions;
using WopiHost.IntegrationTests.Fixtures;
using Xunit;

namespace WopiHost.IntegrationTests;

/// <summary>
/// Covers a host without writable storage. CheckFileInfo must not advertise <c>SupportsUpdate</c>,
/// <c>SupportsRename</c>, or <c>SupportsDeleteFile</c>, because the mutating endpoints return 501 via
/// <c>RequiresWritableStorageEndpointFilter</c>; a read-only host that advertises them would make a WOPI
/// client render Rename/Delete affordances that always fail. The new-file endpoints must answer that same
/// 501 rather than fail resolving their name negotiator.
/// </summary>
public sealed class ReadOnlyHostCheckFileInfoTests : IDisposable
{
    private const string SigningSecret = "readonly-capabilities-shared-key-32b!";
    private static readonly FixtureUser s_user = new("readonly-user", "ReadOnly User", "readonly@example.com");

    private readonly WopiBackendFactory _backend;

    public ReadOnlyHostCheckFileInfoTests()
    {
        _backend = new WopiBackendFactory(SigningSecret, configureServices: services =>
            services.RemoveAll<IWopiWritableStorageProvider>());
    }

    [Fact]
    public async Task CheckFileInfo_WithoutWritableStorage_DoesNotAdvertiseUpdateRenameDelete()
    {
        using var scope = _backend.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IWopiStorageProvider>();
        var fileId = await FirstFileIdAsync(storage);
        var token = await FixtureTokens.MintFileTokenAsync(_backend, s_user, fileId, WopiFilePermissions.UserCanWrite);
        using var client = _backend.CreateClient();

        var resp = await client.GetAsync($"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var payload = JsonSerializer.Deserialize<JsonElement>(await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(payload.GetProperty("SupportsUpdate").GetBoolean());
        Assert.False(payload.GetProperty("SupportsRename").GetBoolean());
        Assert.False(payload.GetProperty("SupportsDeleteFile").GetBoolean());
    }

    [Fact]
    public async Task PutRelativeFile_WithoutWritableStorage_Returns_501()
    {
        using var scope = _backend.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IWopiStorageProvider>();
        var fileId = await FirstFileIdAsync(storage);
        var token = await FixtureTokens.MintFileTokenAsync(_backend, s_user, fileId, WopiFilePermissions.UserCanWrite);
        using var client = _backend.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, $"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}")
        {
            Content = new ByteArrayContent("new-content"u8.ToArray()),
        };
        req.Headers.Add("X-WOPI-Override", "PUT_RELATIVE");
        req.Headers.Add("X-WOPI-SuggestedTarget", ".txt");
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotImplemented, resp.StatusCode);
    }

    [Fact]
    public async Task CreateChildFile_WithoutWritableStorage_Returns_501()
    {
        using var scope = _backend.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IWopiStorageProvider>();
        var containerId = storage.RootContainer.Identifier;
        var token = await FixtureTokens.MintContainerTokenAsync(_backend, s_user, containerId);
        using var client = _backend.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, $"/wopi/containers/{containerId}?access_token={Uri.EscapeDataString(token)}")
        {
            Content = new ByteArrayContent([]),
        };
        req.Headers.Add("X-WOPI-Override", "CREATE_CHILD_FILE");
        req.Headers.Add("X-WOPI-SuggestedTarget", ".txt");
        var resp = await client.SendAsync(req, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotImplemented, resp.StatusCode);
    }

    private static async Task<string> FirstFileIdAsync(IWopiStorageProvider storage)
    {
        await foreach (var f in storage.GetWopiFiles(storage.RootContainer.Identifier))
        {
            return f.Identifier;
        }
        throw new InvalidOperationException("sample/wopi-docs is empty — at least one file is required.");
    }

    public void Dispose() => _backend.Dispose();
}
