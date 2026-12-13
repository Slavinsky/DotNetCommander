using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DotNetCommander
{
    internal enum UpdateCheckStatus
    {
        UpdateAvailable,
        UpToDate,
        Failed
    }

    internal sealed class UpdateCheckResult
    {
        internal UpdateCheckResult(
            UpdateCheckStatus status,
            Version currentVersion,
            Version latestVersion,
            string releaseName,
            string releaseUrl,
            DateTimeOffset? publishedAt,
            string errorMessage)
        {
            Status = status;
            CurrentVersion = currentVersion;
            LatestVersion = latestVersion;
            ReleaseName = releaseName ?? string.Empty;
            ReleaseUrl = string.IsNullOrWhiteSpace(releaseUrl) ? UpdateCheckService.ReleasesPageUrl : releaseUrl;
            PublishedAt = publishedAt;
            ErrorMessage = errorMessage ?? string.Empty;
        }

        public UpdateCheckStatus Status { get; }
        public Version CurrentVersion { get; }
        public Version LatestVersion { get; }
        public string ReleaseName { get; }
        public string ReleaseUrl { get; }
        public DateTimeOffset? PublishedAt { get; }
        public string ErrorMessage { get; }
    }

    internal sealed class UpdateCheckService
    {
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/Slavinsky/DotNetCommander/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/Slavinsky/DotNetCommander/releases";

        private const string UserAgent = "DotNetCommander";
        private static readonly HttpClient SharedHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        private readonly HttpClient httpClient;

        public UpdateCheckService(HttpClient httpClient = null)
        {
            this.httpClient = httpClient ?? SharedHttpClient;
        }

        public async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken cancellationToken = default)
        {
            currentVersion ??= new Version(0, 0);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.UserAgent.ParseAdd(UserAgent);

                using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return Failed(currentVersion, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd());
                }

                string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ParseLatestRelease(currentVersion, json);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                return Failed(currentVersion, exception.Message);
            }
        }

        internal static UpdateCheckResult ParseLatestRelease(Version currentVersion, string json)
        {
            currentVersion ??= new Version(0, 0);
            if (string.IsNullOrWhiteSpace(json))
            {
                return Failed(currentVersion, "Empty response.");
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                string tag = GetString(root, "tag_name");
                if (!TryParseVersion(tag, out Version latestVersion))
                {
                    return Failed(currentVersion, $"Unrecognized release tag: {tag ?? "(missing)"}");
                }

                DateTimeOffset? publishedAt = null;
                if (root.TryGetProperty("published_at", out JsonElement publishedElement) &&
                    publishedElement.ValueKind == JsonValueKind.String &&
                    publishedElement.TryGetDateTimeOffset(out DateTimeOffset parsedPublished))
                {
                    publishedAt = parsedPublished;
                }

                UpdateCheckStatus status = CompareVersions(latestVersion, currentVersion) > 0
                    ? UpdateCheckStatus.UpdateAvailable
                    : UpdateCheckStatus.UpToDate;

                return new UpdateCheckResult(
                    status,
                    currentVersion,
                    latestVersion,
                    GetString(root, "name"),
                    NormalizeReleaseUrl(GetString(root, "html_url")),
                    publishedAt,
                    string.Empty);
            }
            catch (JsonException exception)
            {
                return Failed(currentVersion, exception.Message);
            }
        }

        internal static bool TryParseVersion(string tag, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(tag))
            {
                return false;
            }

            string text = tag.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(1).TrimStart();
            }

            int suffixIndex = text.IndexOfAny(new[] { '-', '+' });
            if (suffixIndex >= 0)
            {
                text = text.Substring(0, suffixIndex);
            }

            return Version.TryParse(text, out version);
        }

        internal static int CompareVersions(Version left, Version right)
        {
            int[] leftParts = GetVersionParts(left);
            int[] rightParts = GetVersionParts(right);
            for (int i = 0; i < leftParts.Length; i++)
            {
                int comparison = leftParts[i].CompareTo(rightParts[i]);
                if (comparison != 0)
                {
                    return comparison;
                }
            }

            return 0;
        }

        private static int[] GetVersionParts(Version version)
        {
            if (version == null)
            {
                return new[] { 0, 0, 0, 0 };
            }

            return new[]
            {
                version.Major,
                version.Minor,
                Math.Max(version.Build, 0),
                Math.Max(version.Revision, 0)
            };
        }

        private static string NormalizeReleaseUrl(string url)
        {
            if (!string.IsNullOrWhiteSpace(url) &&
                Uri.TryCreate(url, UriKind.Absolute, out Uri uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                return uri.AbsoluteUri;
            }

            return ReleasesPageUrl;
        }

        private static string GetString(JsonElement root, string propertyName)
        {
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty(propertyName, out JsonElement element) &&
                element.ValueKind == JsonValueKind.String)
            {
                return element.GetString();
            }

            return null;
        }

        private static UpdateCheckResult Failed(Version currentVersion, string message)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                currentVersion,
                null,
                string.Empty,
                ReleasesPageUrl,
                null,
                message);
        }
    }
}
