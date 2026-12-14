using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using CellBridge.AspNetCore;
using CellBridge.Client;
using CellBridge.FssHttp;
using WopiHost.Abstractions;
using WopiHost.IntegrationTests.Fixtures;
using Xunit;

namespace WopiHost.IntegrationTests;

/// <summary>
/// Drives the sample backend with <c>Sample:CoauthoringProvider=CellBridge</c> over HTTP: cellbridge's
/// own MS-FSSHTTP client plays the WOPI client, so every request goes through the real
/// <c>X-WOPI-Override: COBALT</c> endpoint, access-token checks included, and saves are read back
/// through <c>GetFile</c>.
/// </summary>
public sealed class CellBridgeCoauthoringTests : IClassFixture<CellBridgeCoauthoringTests.CellBridgeBackendFixture>
{
    private readonly CellBridgeBackendFixture _fixture;

    public CellBridgeCoauthoringTests(CellBridgeBackendFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task CheckFileInfo_WithCellBridgeSelected_AdvertisesCobalt()
    {
        var fileId = await _fixture.CreateFileAsync(MinimalDocx("hello"));
        var token = await _fixture.MintTokenAsync(fileId);
        using var client = _fixture.Backend.CreateClient();

        var resp = await client.GetAsync($"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(doc.RootElement.GetProperty("SupportsCobalt").GetBoolean());
    }

    [Fact]
    public async Task CobaltSession_OverHttp_OpensTheFileAndSavesWhatGetFileReturns()
    {
        var ct = TestContext.Current.CancellationToken;
        var original = MinimalDocx("before");
        var fileId = await _fixture.CreateFileAsync(original);
        var token = await _fixture.MintTokenAsync(fileId);
        using var client = _fixture.Backend.CreateClient();

        await using var session = await OpenSessionAsync(client, fileId, token, ct);
        var opened = session.GetSnapshot();
        var edited = MinimalDocx("after");
        var commit = await session.TryCommitAsync(opened.Revision, edited, ct);

        Assert.Equal(original, opened.Package);
        Assert.Equal(CellBridgeCommitStatus.Committed, commit.Status);
        var stored = await client.GetByteArrayAsync($"/wopi/files/{fileId}/contents?access_token={Uri.EscapeDataString(token)}", ct);
        Assert.Equal(edited, stored);
    }

    [Fact]
    public async Task CobaltSession_OverHttp_AStaleSaveFromASecondEditorIsRefusedUntilItSyncs()
    {
        var ct = TestContext.Current.CancellationToken;
        var fileId = await _fixture.CreateFileAsync(MinimalDocx("base"));
        var firstToken = await _fixture.MintTokenAsync(fileId, "editor-1");
        var secondToken = await _fixture.MintTokenAsync(fileId, "editor-2");
        using var client = _fixture.Backend.CreateClient();

        await using var first = await OpenSessionAsync(client, fileId, firstToken, ct);
        await using var second = await OpenSessionAsync(client, fileId, secondToken, ct);
        var firstEdit = MinimalDocx("first");
        var secondEdit = MinimalDocx("second");
        var firstCommit = await first.TryCommitAsync(first.GetSnapshot().Revision, firstEdit, ct);
        var staleCommit = await second.TryCommitAsync(second.GetSnapshot().Revision, secondEdit, ct);
        var afterStale = await client.GetByteArrayAsync($"/wopi/files/{fileId}/contents?access_token={Uri.EscapeDataString(firstToken)}", ct);
        var synced = await second.SyncAsync(ct);
        var retried = await second.TryCommitAsync(synced.Revision, secondEdit, ct);
        var afterRetry = await client.GetByteArrayAsync($"/wopi/files/{fileId}/contents?access_token={Uri.EscapeDataString(firstToken)}", ct);

        Assert.Equal(CellBridgeCommitStatus.Committed, firstCommit.Status);
        Assert.NotEqual(CellBridgeCommitStatus.Committed, staleCommit.Status);
        Assert.Equal(firstEdit, afterStale);
        Assert.Equal(firstEdit, synced.Package);
        Assert.Equal(CellBridgeCommitStatus.Committed, retried.Status);
        Assert.Equal(secondEdit, afterRetry);
    }

    private static Task<CellBridgeDocumentSession> OpenSessionAsync(HttpClient client, string fileId, string token, CancellationToken cancellationToken) =>
        CellBridgeDocumentSession.OpenAsync(
            new WopiHttpCobaltTransport(client, fileId, token),
            new Uri(client.BaseAddress!, $"/wopi/files/{fileId}"),
            new CellBridgeDocumentSessionOptions { Mode = CellBridgeDocumentSessionMode.EagerWriter, EnableRealTime = false, AutomaticallyRenewParticipation = false },
            cancellationToken);

    // The smallest OPC package cellbridge's save validation accepts for a .docx.
    private static byte[] MinimalDocx(string text)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open(), new UTF8Encoding(false)))
            {
                writer.Write("""
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                    </Types>
                    """);
            }

            using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open(), new UTF8Encoding(false)))
            {
                writer.Write($"""
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                      <w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body>
                    </w:document>
                    """);
            }
        }

        return stream.ToArray();
    }

    // Plays the WOPI client: each cell storage request is POSTed as a SOAP body with X-WOPI-Override: COBALT.
    private sealed class WopiHttpCobaltTransport(HttpClient client, string fileId, string token) : ICellBridgeClientTransport
    {
        public bool SupportsConditionalReview => false;

        public async Task<CellStorageExecution> ExecuteAsync(CellStorageRequest request, CancellationToken cancellationToken = default)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"/wopi/files/{fileId}?access_token={Uri.EscapeDataString(token)}")
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(request.ToSoapEnvelope())),
            };
            message.Headers.Add("X-WOPI-Override", "COBALT");
            using var response = await client.SendAsync(message, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new CellStorageExecution(CellStorageResponseParser.Parse(body, request), []);
        }

        public Task<ICellBridgeRealTimeChannel?> TryConnectRealTimeAsync(RealTimeConnectionTarget target, CancellationToken cancellationToken = default) =>
            Task.FromResult<ICellBridgeRealTimeChannel?>(null);
    }

    /// <summary>Boots the sample backend with cellbridge as its MS-FSSHTTP backend over a temp storage root.</summary>
    public sealed class CellBridgeBackendFixture : IDisposable
    {
        private const string SigningSecret = "cellbridge-tests-shared-key-32b!!";

        private readonly string _root;

        public CellBridgeBackendFixture()
        {
            _root = Path.Join(Path.GetTempPath(), $"wopi-cellbridge-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
            Backend = new WopiBackendFactory(SigningSecret, storageRootPath: _root, settings: new Dictionary<string, string?>
            {
                ["Sample:CoauthoringProvider"] = "CellBridge",
            });
        }

        public WopiBackendFactory Backend { get; }

        public async Task<string> CreateFileAsync(byte[] content)
        {
            using var scope = Backend.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<IWopiStorageProvider>();
            var writable = scope.ServiceProvider.GetRequiredService<IWopiWritableStorageProvider>();
            var file = await writable.CreateWopiChildFile(storage.RootContainer.Identifier, $"doc-{Guid.NewGuid():N}.docx")
                ?? throw new InvalidOperationException("CreateWopiChildFile returned null.");
            await using (var stream = await file.OpenWriteAsync())
            {
                await stream.WriteAsync(content);
            }
            return file.Identifier;
        }

        public Task<string> MintTokenAsync(string fileId, string userId = "cellbridge-user") =>
            FixtureTokens.MintFileTokenAsync(Backend, new FixtureUser(userId, userId, $"{userId}@example.com"), fileId,
                WopiFilePermissions.UserCanWrite);

        public void Dispose()
        {
            Backend.Dispose();
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of the temp root.
            }
        }
    }
}
