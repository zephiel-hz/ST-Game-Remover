using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamPluginManager.Services.API;

public sealed record GitHubReleaseAssetInfo(
    long Id,
    string Name,
    string Category,
    string DownloadUrl,
    long Size,
    DateTime? UpdatedAt,
    string TagName);

/// <summary>
/// Public catalog and administrator upload support for GameBypass archives stored as
/// assets on category-specific GitHub releases.
/// </summary>
public static class GitHubReleaseStorageService
{
    public const string Owner = "zephiel-hz";
    public const string Repository = "GameFixes";
    private const string ApiBase = "https://api.github.com";
    private const string TagPrefix = "gamebypass-";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<IReadOnlyList<GitHubReleaseAssetInfo>> ListGameBypassAssetsAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            $"{ApiBase}/repos/{Owner}/{Repository}/releases?per_page=100");
        using var response = await SharedHttpClient.Instance.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var releases = await JsonSerializer.DeserializeAsync<List<ReleaseDto>>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false) ?? new List<ReleaseDto>();

        return releases
            .Where(r => !r.Draft && r.TagName.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase))
            .SelectMany(r => r.Assets.Select(a => new GitHubReleaseAssetInfo(
                a.Id,
                a.Name,
                NormalizeCategory(r.TagName[TagPrefix.Length..]),
                a.BrowserDownloadUrl,
                a.Size,
                a.UpdatedAt,
                r.TagName)))
            .Where(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static async Task<IReadOnlyList<GitHubReleaseAssetInfo>> TryListGameBypassAssetsAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await ListGameBypassAssetsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Log($"[GitHubReleaseStorage] Could not load public release assets: {ex.Message}");
            return Array.Empty<GitHubReleaseAssetInfo>();
        }
    }

    public static async Task<string> UploadGameBypassAssetAsync(
        string localFilePath,
        string category,
        string token,
        string? assetName = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(localFilePath))
            throw new FileNotFoundException("Archive file was not found.", localFilePath);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("A GitHub token with Contents: write permission is required.");

        string normalizedCategory = NormalizeCategory(category);
        string tag = TagPrefix + normalizedCategory.ToLowerInvariant();
        var release = await GetOrCreateReleaseAsync(tag, normalizedCategory, token, cancellationToken).ConfigureAwait(false);
        assetName = Path.GetFileName(string.IsNullOrWhiteSpace(assetName) ? localFilePath : assetName);
        if (string.IsNullOrWhiteSpace(assetName) || !assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The GitHub release asset name must be a .zip filename.");

        var existing = release.Assets.FirstOrDefault(a =>
            string.Equals(a.Name, assetName, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            await DeleteAssetAsync(existing.Id, token, cancellationToken).ConfigureAwait(false);

        string uploadUrl = $"https://uploads.github.com/repos/{Owner}/{Repository}/releases/{release.Id}/assets?name={Uri.EscapeDataString(assetName)}";
        await using var file = File.OpenRead(localFilePath);
        long total = file.Length;
        using var progressStream = new StorageProgressStream(file, total, sent =>
        {
            int percent = total <= 0 ? 0 : (int)Math.Clamp(sent * 100L / total, 0, 100);
            progress?.Report(percent);
        });
        using var content = new StreamContent(progressStream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Headers.ContentLength = total;
        using var request = CreateRequest(HttpMethod.Post, uploadUrl, token);
        request.Content = content;
        using var response = await SharedHttpClient.StorageInstance.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub upload failed ({(int)response.StatusCode}): {GetApiMessage(body)}");

        var uploaded = JsonSerializer.Deserialize<AssetDto>(body, JsonOptions)
            ?? throw new InvalidOperationException("GitHub returned an invalid upload response.");
        progress?.Report(100);
        return uploaded.BrowserDownloadUrl;
    }

    public static async Task DownloadAssetToPathAsync(
        string downloadUrl,
        string destinationPath,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default,
        Func<Task>? pauseCheck = null)
    {
        using var request = CreateRequest(HttpMethod.Get, downloadUrl);
        using var response = await SharedHttpClient.StorageInstance.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long received = 0;
        while (true)
        {
            if (pauseCheck != null)
                await pauseCheck().ConfigureAwait(false);
            int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            if (total is > 0)
                progress?.Report((int)Math.Clamp(received * 100L / total.Value, 0, 100));
        }
        progress?.Report(100);
    }

    public static async Task DeleteAssetAsync(long assetId, string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("A GitHub token with Contents: write permission is required.");
        using var request = CreateRequest(
            HttpMethod.Delete,
            $"{ApiBase}/repos/{Owner}/{Repository}/releases/assets/{assetId}",
            token);
        using var response = await SharedHttpClient.Instance.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"GitHub delete failed ({(int)response.StatusCode}): {GetApiMessage(body)}");
        }
    }

    private static async Task<ReleaseDto> GetOrCreateReleaseAsync(
        string tag,
        string category,
        string token,
        CancellationToken cancellationToken)
    {
        using (var getRequest = CreateRequest(
                   HttpMethod.Get,
                   $"{ApiBase}/repos/{Owner}/{Repository}/releases/tags/{Uri.EscapeDataString(tag)}",
                   token))
        using (var getResponse = await SharedHttpClient.Instance.SendAsync(getRequest, cancellationToken).ConfigureAwait(false))
        {
            if (getResponse.IsSuccessStatusCode)
            {
                await using var stream = await getResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                return await JsonSerializer.DeserializeAsync<ReleaseDto>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("GitHub returned an invalid release response.");
            }
            if (getResponse.StatusCode != HttpStatusCode.NotFound)
            {
                string body = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException($"GitHub release lookup failed ({(int)getResponse.StatusCode}): {GetApiMessage(body)}");
            }
        }

        string json = JsonSerializer.Serialize(new
        {
            tag_name = tag,
            name = $"GameBypass {category}",
            body = $"HZ Lua Manager GameBypass archives for the {category} category.",
            draft = false,
            prerelease = false,
            make_latest = "false"
        });
        using var createRequest = CreateRequest(
            HttpMethod.Post,
            $"{ApiBase}/repos/{Owner}/{Repository}/releases",
            token);
        createRequest.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var createResponse = await SharedHttpClient.Instance.SendAsync(createRequest, cancellationToken).ConfigureAwait(false);
        string responseBody = await createResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!createResponse.IsSuccessStatusCode)
        {
            if (createResponse.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                throw new InvalidOperationException(
                    $"GitHub could not create release '{tag}'. Ensure {Owner}/{Repository} has a default branch and at least one commit, then try again.");
            }
            throw new InvalidOperationException($"GitHub release creation failed ({(int)createResponse.StatusCode}): {GetApiMessage(responseBody)}");
        }
        return JsonSerializer.Deserialize<ReleaseDto>(responseBody, JsonOptions)
            ?? throw new InvalidOperationException("GitHub returned an invalid release response.");
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string? token = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        return request;
    }

    private static string NormalizeCategory(string? value)
    {
        string category = (value ?? string.Empty).Trim().ToUpperInvariant();
        return category is "DENUVO" or "UBISOFT" or "EA" or "ROCKSTAR" or "OTHERS"
            ? category
            : "OTHERS";
    }

    private static string GetApiMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("message", out var message)
                ? message.GetString() ?? "Unknown GitHub API error."
                : "Unknown GitHub API error.";
        }
        catch
        {
            return string.IsNullOrWhiteSpace(body) ? "Unknown GitHub API error." : body;
        }
    }

    private sealed class ReleaseDto
    {
        public long Id { get; set; }
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;
        public bool Draft { get; set; }
        public List<AssetDto> Assets { get; set; } = new();
    }

    private sealed class AssetDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;
        public long Size { get; set; }
        [JsonPropertyName("updated_at")]
        public DateTime? UpdatedAt { get; set; }
    }
}
