using System.Net;
using DexHub.Core.Updates;
using Xunit;

namespace DexHub.Core.Tests;

public sealed class UpdateTests
{
    private const string Release = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Installed = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    /// <summary>Spielt GitHub: eine Release vom 2. Januar; der installierte Commit hat ein Datum oder einen Fehlercode.</summary>
    private sealed class FakeGitHub(string? installedDate, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            static string Commit(string sha, string? date) =>
                System.Text.Json.JsonSerializer.Serialize(new { sha, commit = new { committer = new { date } } });
            var url = request.RequestUri!.AbsolutePath;
            var (code, body) = url.EndsWith("/releases") ? (HttpStatusCode.OK,
                    $$"""[{"draft":false,"tag_name":"v2","name":"Zwei","assets":[{"name":"{{UpdateService.AssetName}}","browser_download_url":"https://example.org/x.zip","size":1}]}]""")
                : url.EndsWith(Installed) ? (status, Commit(Installed, installedDate))
                : (HttpStatusCode.OK, Commit(Release, "2026-01-02T00:00:00Z"));
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    private static Task<UpdateInfo?> Check(FakeGitHub gitHub, string installed = Installed) =>
        UpdateService.CheckAsync(new HttpClient(gitHub), installed);

    [Fact]
    public async Task VergleichtDasDatum()
    {
        Assert.Equal("v2", (await Check(new FakeGitHub("2026-01-01T00:00:00Z")))?.Tag);
        Assert.Null(await Check(new FakeGitHub("2026-01-02T00:00:00Z")));
        Assert.Null(await Check(new FakeGitHub(null), Release));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task BietetUpdateAnWennDerEigeneCommitFehlt(HttpStatusCode status) =>
        Assert.Equal("v2", (await Check(new FakeGitHub(null, status)))?.Tag);

    [Fact]
    public async Task AndereFehlerBleibenFehler() =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Check(new FakeGitHub(null, HttpStatusCode.Forbidden)));
}
