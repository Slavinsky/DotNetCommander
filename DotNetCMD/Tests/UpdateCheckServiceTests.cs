using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DotNetCommander;
using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class UpdateCheckServiceTests
    {
        [Fact]
        public async Task CheckAsync_NewerRelease_ReportsUpdateAvailable()
        {
            using var client = new HttpClient(new FakeHandler((request, _) =>
            {
                Assert.Equal(UpdateCheckService.LatestReleaseApiUrl, request.RequestUri.ToString());
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.NotEmpty(request.Headers.UserAgent.ToString());
                return Task.FromResult(JsonResponse(ReleaseJson(
                    "v1.11.0",
                    "DotNetCommander 1.11.0",
                    "https://github.com/Slavinsky/DotNetCommander/releases/tag/v1.11.0")));
            }));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
            Assert.Equal(new Version(1, 11, 0), result.LatestVersion);
            Assert.Equal("DotNetCommander 1.11.0", result.ReleaseName);
            Assert.Equal("https://github.com/Slavinsky/DotNetCommander/releases/tag/v1.11.0", result.ReleaseUrl);
            Assert.NotNull(result.PublishedAt);
        }

        [Theory]
        [InlineData("v1.10.0")]
        [InlineData("1.10.0")]
        [InlineData("v1.10")]
        [InlineData("v1.9.16")]
        public async Task CheckAsync_SameOrOlderRelease_ReportsUpToDate(string tag)
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(JsonResponse(ReleaseJson(tag, tag, UpdateCheckService.ReleasesPageUrl)))));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
            Assert.Empty(result.ErrorMessage);
        }

        [Fact]
        public async Task CheckAsync_PrereleaseSuffix_ComparesNumericPart()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(JsonResponse(ReleaseJson("v1.11.0-beta.1", "beta", UpdateCheckService.ReleasesPageUrl)))));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
            Assert.Equal(new Version(1, 11, 0), result.LatestVersion);
        }

        [Fact]
        public async Task CheckAsync_HttpError_ReportsFailure()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.Failed, result.Status);
            Assert.Contains("404", result.ErrorMessage);
            Assert.Equal(UpdateCheckService.ReleasesPageUrl, result.ReleaseUrl);
        }

        [Fact]
        public async Task CheckAsync_NetworkError_ReportsFailure()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                throw new HttpRequestException("no network")));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.Failed, result.Status);
            Assert.Contains("no network", result.ErrorMessage);
        }

        [Fact]
        public async Task CheckAsync_InvalidJson_ReportsFailure()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(JsonResponse("{not json"))));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.Failed, result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }

        [Fact]
        public async Task CheckAsync_MissingTag_ReportsFailure()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(JsonResponse("{\"name\":\"release without tag\"}"))));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.Failed, result.Status);
            Assert.Contains("tag", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task CheckAsync_UnsafeReleaseUrl_FallsBackToReleasesPage()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(JsonResponse(ReleaseJson("v1.11.0", "new", "file:///C:/Windows/System32/calc.exe")))));
            var service = new UpdateCheckService(client);

            UpdateCheckResult result = await service.CheckAsync(new Version(1, 10, 0, 0));

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
            Assert.Equal(UpdateCheckService.ReleasesPageUrl, result.ReleaseUrl);
        }

        [Fact]
        public async Task CheckAsync_CancelledToken_Throws()
        {
            using var client = new HttpClient(new FakeHandler((_, _) =>
                Task.FromResult(JsonResponse(ReleaseJson("v1.11.0", "new", UpdateCheckService.ReleasesPageUrl)))));
            var service = new UpdateCheckService(client);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.CheckAsync(new Version(1, 10, 0, 0), cancellation.Token));
        }

        [Theory]
        [InlineData("v1.11.0", 1, 11, 0)]
        [InlineData("1.10", 1, 10, -1)]
        [InlineData("v2.0.0.1", 2, 0, 0)]
        public void TryParseVersion_ValidTags(string tag, int major, int minor, int build)
        {
            Assert.True(UpdateCheckService.TryParseVersion(tag, out Version version));
            Assert.Equal(major, version.Major);
            Assert.Equal(minor, version.Minor);
            Assert.Equal(build, version.Build);
        }

        [Fact]
        public void TryParseVersion_NullTag_ReturnsFalse()
        {
            Assert.False(UpdateCheckService.TryParseVersion(null, out _));
        }

        [Theory]
        [InlineData("")]
        [InlineData("release-2026")]
        [InlineData("vNext")]
        public void TryParseVersion_InvalidTags(string tag)
        {
            Assert.False(UpdateCheckService.TryParseVersion(tag, out _));
        }

        [Fact]
        public void CompareVersions_IgnoresUnspecifiedComponents()
        {
            Assert.Equal(0, UpdateCheckService.CompareVersions(new Version(1, 10, 0), new Version(1, 10, 0, 0)));
            Assert.True(UpdateCheckService.CompareVersions(new Version(1, 11, 0), new Version(1, 10, 9)) > 0);
            Assert.True(UpdateCheckService.CompareVersions(new Version(1, 9, 16), new Version(1, 10, 0)) < 0);
        }

        private static string ReleaseJson(string tag, string name, string url)
        {
            return $"{{\"tag_name\":\"{tag}\",\"name\":\"{name}\",\"html_url\":\"{url}\",\"published_at\":\"2026-12-01T10:00:00Z\"}}";
        }

        private static HttpResponseMessage JsonResponse(string content)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        }

        private sealed class FakeHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler;

            public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            {
                this.handler = handler;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return handler(request, cancellationToken);
            }
        }
    }
}
