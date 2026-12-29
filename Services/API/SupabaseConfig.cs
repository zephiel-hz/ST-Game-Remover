namespace SteamPluginManager
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading.Tasks;
    using SteamPluginManager.Views;

    /// <summary>
    /// Supabase configuration for HZ Manifest integration
    /// </summary>
    public static class SupabaseConfig
    {
        private class DownloadCountRecord
        {
            [JsonPropertyName("download_count")]
            public int? DownloadCount { get; set; }
        }

        // Supabase project URL
        public static string SupabaseUrl => ServiceConfiguration.Current.Supabase.Url;

        // Supabase Storage endpoint (S3-compatible)
        public static string StorageUrl => ServiceConfiguration.Current.Supabase.StorageUrl;

        // Client key - always uses public AnonKey; privileged operations must go through Edge Functions
        public static string SupabaseKey => AnonKey;

        // Anon Key - Public key for client-side REST API calls
        public static string AnonKey => ServiceConfiguration.Current.Supabase.AnonKey;

        // Storage bucket name
        public static string StorageBucketName => ServiceConfiguration.Current.Supabase.StorageBucketName;

        private static HttpRequestMessage CreateAuthenticatedRequest(HttpMethod method, string url)
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.Add("apikey", SupabaseKey);
            req.Headers.Add("Authorization", $"Bearer {SupabaseKey}");
            return req;
        }

        public static async Task<int?> GetDownloadCountAsync(int? recordId, int? appId, string? fileName)
        {
            try
            {
                if (!recordId.HasValue && !appId.HasValue && string.IsNullOrWhiteSpace(fileName))
                    return null;

                var client = SharedHttpClient.Instance;

                string filter;
                if (recordId.HasValue)
                {
                    filter = $"id=eq.{recordId.Value}";
                }
                else if (appId.HasValue)
                {
                    filter = $"app_id=eq.{appId.Value}";
                }
                else
                {
                    filter = $"file_name=eq.{Uri.EscapeDataString(fileName!)}";
                }

                var url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=download_count&{filter}";
                using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);

                var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                    return null;

                var content = await response.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(content) || content == "[]")
                    return null;

                var records = JsonSerializer.Deserialize<List<DownloadCountRecord>>(content, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                return records?.FirstOrDefault()?.DownloadCount;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetDownloadCountAsync error: {ex.Message}");
                return null;
            }
        }

        public static async Task<bool?> GetVersionLockedAsync(int appId)
        {
            if (appId <= 0)
                return null;

            try
            {
                var client = SharedHttpClient.Instance;
                var url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=is_version_locked&app_id=eq.{appId}&limit=1";
                using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

                var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                    return null;

                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                    return null;

                var row = doc.RootElement[0];
                if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("is_version_locked", out var lockEl))
                    return TryParseBooleanLike(lockEl);

                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetVersionLockedAsync error: {ex.Message}");
                return null;
            }
        }

        public static async Task<bool> IncrementDownloadCountAsync(int? recordId, int? appId, string? fileName)
        {
            try
            {
                if (!recordId.HasValue && !appId.HasValue && string.IsNullOrWhiteSpace(fileName))
                {
                    Console.WriteLine("[SupabaseConfig] IncrementDownloadCountAsync skipped: no identifier provided");
                    return false;
                }

                var client = SharedHttpClient.Instance;
                var rpcPayload = new
                {
                    p_record_id = recordId,
                    p_app_id = appId,
                    p_file_name = string.IsNullOrWhiteSpace(fileName) ? null : fileName.Trim()
                };

                var rpcUrl = $"{SupabaseUrl}/rest/v1/rpc/increment_manifest_download_count";
                using var rpcRequest = CreateAuthenticatedRequest(HttpMethod.Post, rpcUrl);
                rpcRequest.Content = new StringContent(
                    JsonSerializer.Serialize(rpcPayload),
                    Encoding.UTF8,
                    "application/json");

                var rpcResponse = await client.SendAsync(rpcRequest);
                Console.WriteLine($"[SupabaseConfig] IncrementDownloadCountAsync status: {(int)rpcResponse.StatusCode}");
                return rpcResponse.IsSuccessStatusCode;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] IncrementDownloadCountAsync error: {ex.Message}");
                Console.WriteLine($"[SupabaseConfig] Stack trace: {ex.StackTrace}");
                return false;
            }
        }

        public static async Task<List<ManifestFile>> GetMostDownloadedManifestFilesAsync(int count)
        {
            try
            {
                var client = SharedHttpClient.Instance;
                string url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=*&order=download_count.desc.nullslast,created_at.desc&limit={count}";
                using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);

                var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[SupabaseConfig] GetMostDownloadedManifestFilesAsync failed with status {response.StatusCode}");
                    return new List<ManifestFile>();
                }

                var content = await response.Content.ReadAsStringAsync();
                return ParseManifestFilesFromJson(content);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetMostDownloadedManifestFilesAsync error: {ex.Message}");
                return new List<ManifestFile>();
            }
        }

        public static async Task<List<ManifestFile>> GetNewestManifestFilesAsync(int count)
        {
            try
            {
                var client = SharedHttpClient.Instance;
                string url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=*&order=created_at.desc.nullslast,id.desc&limit={count}";
                using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                request.Headers.Add("Prefer", "count=exact");

                var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[SupabaseConfig] GetNewestManifestFilesAsync failed with status {response.StatusCode}");
                    return new List<ManifestFile>();
                }

                var content = await response.Content.ReadAsStringAsync();
                return ParseManifestFilesFromJson(content);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetNewestManifestFilesAsync error: {ex.Message}");
                return new List<ManifestFile>();
            }
        }

        public static async Task<List<ManifestFile>> GetRecentlyUpdatedManifestFilesAsync(int count)
        {
            try
            {
                var client = SharedHttpClient.Instance;
                string url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=*&order=updated_date.desc.nullslast,created_at.desc&limit={count}";
                using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

                var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[SupabaseConfig] GetRecentlyUpdatedManifestFilesAsync failed with status {response.StatusCode}");
                    return new List<ManifestFile>();
                }

                var content = await response.Content.ReadAsStringAsync();
                return ParseManifestFilesFromJson(content);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetRecentlyUpdatedManifestFilesAsync error: {ex.Message}");
                return new List<ManifestFile>();
            }
        }

        public static async Task<List<ManifestFile>> GetAllManifestFilesAsync(bool forceRefresh = false, System.Threading.CancellationToken ct = default)
        {
            if (!forceRefresh)
            {
                try
                {
                    var cachedJson = CacheManager.GetHzmCache("hzm_manifest_data");
                    if (!string.IsNullOrWhiteSpace(cachedJson))
                    {
                        var cached = ParseManifestFilesFromJson(cachedJson);
                        if (cached.Count > 0)
                            return cached;
                    }
                }
                catch { }
            }

            try
            {
                var client = SharedHttpClient.Instance;
                const int pageSize = 1000;
                const int maxPages = 20;
                var jsonPages = new List<string>();

                for (int page = 0; page < maxPages; page++)
                {
                    ct.ThrowIfCancellationRequested();
                    int offset = page * pageSize;
                    string url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=*&order=created_at.desc.nullslast,id.desc&limit={pageSize}&offset={offset}";
                    using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);
                    request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

                    using var response = await client.SendAsync(request, ct);
                    if (!response.IsSuccessStatusCode)
                    {
                        if (page == 0)
                        {
                            var fallbackJson = CacheManager.GetHzmCache("hzm_manifest_data");
                            if (!string.IsNullOrWhiteSpace(fallbackJson))
                                return ParseManifestFilesFromJson(fallbackJson);
                            return new List<ManifestFile>();
                        }
                        break;
                    }

                    var content = await response.Content.ReadAsStringAsync(ct);
                    if (string.IsNullOrWhiteSpace(content) || content.Trim() == "[]")
                        break;

                    jsonPages.Add(content);

                    int rowCount;
                    using (var doc = JsonDocument.Parse(content))
                    {
                        rowCount = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
                    }

                    if (rowCount < pageSize)
                        break;
                }

                if (jsonPages.Count == 0)
                    return new List<ManifestFile>();

                string mergedJson;
                if (jsonPages.Count == 1)
                {
                    mergedJson = jsonPages[0];
                }
                else
                {
                    using var stream = new System.IO.MemoryStream();
                    using (var writer = new Utf8JsonWriter(stream))
                    {
                        writer.WriteStartArray();
                        foreach (var pageJson in jsonPages)
                        {
                            using var doc = JsonDocument.Parse(pageJson);
                            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var el in doc.RootElement.EnumerateArray())
                                    el.WriteTo(writer);
                            }
                        }
                        writer.WriteEndArray();
                    }
                    mergedJson = Encoding.UTF8.GetString(stream.ToArray());
                }

                var result = ParseManifestFilesFromJson(mergedJson);
                if (result.Count > 0)
                {
                    try { CacheManager.SaveHzmCache("hzm_manifest_data", mergedJson); } catch { }
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetAllManifestFilesAsync error: {ex.Message}");
                try
                {
                    var fallbackJson = CacheManager.GetHzmCache("hzm_manifest_data");
                    if (!string.IsNullOrWhiteSpace(fallbackJson))
                        return ParseManifestFilesFromJson(fallbackJson);
                }
                catch { }
                return new List<ManifestFile>();
            }
        }

        internal static List<ManifestFile> ParseManifestFilesFromJson(string content)
        {
            var manifests = new List<ManifestFile>();
            if (string.IsNullOrWhiteSpace(content))
                return manifests;

            try
            {
                using var document = JsonDocument.Parse(content);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    return manifests;

                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        continue;

                    var manifest = new ManifestFile();
                    if (item.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var id))
                        manifest.Id = id;

                    if (item.TryGetProperty("app_id", out var appIdElement) && appIdElement.TryGetInt32(out var appId))
                        manifest.AppId = appId;

                    if (item.TryGetProperty("file_name", out var fileNameElement))
                        manifest.FileName = fileNameElement.GetString() ?? "";

                    if (item.TryGetProperty("name", out var nameElement))
                        manifest.Name = nameElement.GetString() ?? "";

                    if (item.TryGetProperty("version", out var versionElement))
                        manifest.Version = versionElement.GetString() ?? "";

                    if (item.TryGetProperty("file_size", out var fileSizeElement))
                        manifest.FileSize = fileSizeElement.GetString() ?? "";

                    if (item.TryGetProperty("updated_date", out var updatedDateElement))
                        manifest.UpdatedDate = updatedDateElement.GetString() ?? "";

                    if (item.TryGetProperty("url", out var urlElement))
                        manifest.FileUrl = urlElement.GetString() ?? "";

                    if (item.TryGetProperty("storage_type", out var storageTypeElement))
                        manifest.StorageType = storageTypeElement.GetString() ?? "zip";

                    if (item.TryGetProperty("folder_path", out var folderPathElement))
                        manifest.FolderPath = folderPathElement.GetString() ?? "";

                    if (item.TryGetProperty("description", out var descriptionElement))
                        manifest.Description = descriptionElement.GetString() ?? "";

                    if (item.TryGetProperty("genre", out var genreElement))
                        manifest.Genre = genreElement.GetString() ?? "";

                    if (item.TryGetProperty("download_count", out var downloadCountElement) && downloadCountElement.TryGetInt32(out var downloadCount))
                        manifest.DownloadCount = downloadCount;

                    if (item.TryGetProperty("minimum_requirements", out var minimumRequirementsElement))
                        manifest.MinimumRequirements = minimumRequirementsElement.GetString() ?? "";

                    if (item.TryGetProperty("recommended_requirements", out var recommendedRequirementsElement))
                        manifest.RecommendedRequirements = recommendedRequirementsElement.GetString() ?? "";

                    if (item.TryGetProperty("is_adult", out var adultElement))
                    {
                        manifest.IsAdult = TryParseBooleanLike(adultElement);
                    }

                    if (item.TryGetProperty("is_version_locked", out var lockElement))
                    {
                        manifest.IsVersionLocked = TryParseBooleanLike(lockElement);
                    }

                    if (item.TryGetProperty("created_at", out var createdAtElement) && createdAtElement.ValueKind == JsonValueKind.String)
                    {
                        if (DateTime.TryParse(createdAtElement.GetString(), out var createdAt))
                            manifest.CreatedAt = createdAt;
                    }

                    if (item.TryGetProperty("thumbnail_path", out var thumbnailPathElement))
                        manifest.ThumbnailPath = thumbnailPathElement.GetString() ?? "";

                    manifests.Add(manifest);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] ParseManifestFilesFromJson failed: {ex.Message}");
            }

            return manifests;
        }

        private static bool TryParseBooleanLike(JsonElement element)
        {
            try
            {
                switch (element.ValueKind)
                {
                    case JsonValueKind.True:
                        return true;
                    case JsonValueKind.False:
                        return false;
                    case JsonValueKind.String:
                        if (bool.TryParse(element.GetString(), out var boolValue))
                            return boolValue;

                        if (int.TryParse(element.GetString(), out var intValue))
                            return intValue != 0;
                        break;
                    case JsonValueKind.Number:
                        if (element.TryGetInt32(out var intNumber))
                            return intNumber != 0;
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] Failed to parse boolean-like value: {ex.Message}");
            }

            return false;
        }

        public static async Task<List<string>> ListBucketFilesAsync(string prefix = "")
        {
            try
            {
                var client = SharedHttpClient.StorageInstance;

                string cleanPrefix = (prefix ?? string.Empty).Trim().Trim('/', '\\');
                var result = new List<string>();

                // Method 1: Use Supabase Storage native object list API: POST /storage/v1/object/list/{bucket}
                try
                {
                    string storageListUrl = $"{SupabaseUrl}/storage/v1/object/list/{StorageBucketName}";
                    string searchPrefix = string.IsNullOrEmpty(cleanPrefix) ? "" : cleanPrefix + "/";

                    var payload = new
                    {
                        prefix = searchPrefix,
                        limit = 1000,
                        offset = 0,
                        sortBy = new { column = "name", order = "asc" }
                    };

                    var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                    using var request = CreateAuthenticatedRequest(HttpMethod.Post, storageListUrl);
                    request.Content = content;
                    var response = await client.SendAsync(request);

                    if (response.IsSuccessStatusCode)
                    {
                        var json = await response.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in doc.RootElement.EnumerateArray())
                            {
                                if (item.TryGetProperty("id", out var idProp) && idProp.ValueKind != JsonValueKind.Null &&
                                    item.TryGetProperty("name", out var nameProp))
                                {
                                    var name = nameProp.GetString();
                                    if (!string.IsNullOrWhiteSpace(name) && !name.EndsWith("/"))
                                    {
                                        string prefixSlash = string.IsNullOrEmpty(cleanPrefix) ? "" : cleanPrefix + "/";
                                        string fullPath = string.IsNullOrEmpty(cleanPrefix) 
                                            ? name 
                                            : (name.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase) 
                                                ? name 
                                                : $"{cleanPrefix}/{name}");
                                        result.Add(fullPath);
                                    }
                                }
                            }
                        }
                    }

                    // If searching for a folder returned no files, and cleanPrefix was non-empty, try exact prefix without trailing slash
                    if (result.Count == 0 && !string.IsNullOrEmpty(cleanPrefix))
                    {
                        var fallbackPayload = new
                        {
                            prefix = cleanPrefix,
                            limit = 1000,
                            offset = 0,
                            sortBy = new { column = "name", order = "asc" }
                        };

                        var fbContent = new StringContent(JsonSerializer.Serialize(fallbackPayload), Encoding.UTF8, "application/json");
                        using var fbRequest = CreateAuthenticatedRequest(HttpMethod.Post, storageListUrl);
                        fbRequest.Content = fbContent;
                        var fbResponse = await client.SendAsync(fbRequest);
                        if (fbResponse.IsSuccessStatusCode)
                        {
                            var json = await fbResponse.Content.ReadAsStringAsync();
                            using var doc = JsonDocument.Parse(json);
                            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in doc.RootElement.EnumerateArray())
                                {
                                    if (item.TryGetProperty("id", out var idProp) && idProp.ValueKind != JsonValueKind.Null &&
                                        item.TryGetProperty("name", out var nameProp))
                                    {
                                        var name = nameProp.GetString();
                                        if (!string.IsNullOrWhiteSpace(name) && !name.EndsWith("/"))
                                        {
                                            string prefixSlash = string.IsNullOrEmpty(cleanPrefix) ? "" : cleanPrefix + "/";
                                            string fullPath = string.IsNullOrEmpty(cleanPrefix)
                                                ? name
                                                : (name.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase)
                                                    ? name
                                                    : $"{cleanPrefix}/{name}");
                                            result.Add(fullPath);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (result.Count > 0)
                    {
                        return result;
                    }
                }
                catch (Exception storageEx)
                {
                    Console.WriteLine($"[SupabaseConfig] Storage API list failed: {storageEx.Message}, trying RPC fallback...");
                }

                // Method 2 (Fallback): RPC list_bucket_files
                string rpcUrl = $"{SupabaseUrl}/rest/v1/rpc/list_bucket_files?bucket_name={StorageBucketName}";
                using var rpcRequest = CreateAuthenticatedRequest(HttpMethod.Get, rpcUrl);
                var rpcResponse = await client.SendAsync(rpcRequest);
                if (rpcResponse.IsSuccessStatusCode)
                {
                    var rpcContent = await rpcResponse.Content.ReadAsStringAsync();
                    using var document = JsonDocument.Parse(rpcContent);
                    var root = document.RootElement;

                    if (root.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in root.EnumerateArray())
                        {
                            if (item.TryGetProperty("name", out var nameElement))
                            {
                                var fileName = nameElement.GetString();
                                if (string.IsNullOrWhiteSpace(fileName))
                                    continue;

                                if (!string.IsNullOrEmpty(prefix))
                                {
                                    if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                                        (!string.IsNullOrEmpty(cleanPrefix) && fileName.StartsWith(cleanPrefix, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        result.Add(fileName);
                                    }
                                }
                                else if (!fileName.EndsWith("/"))
                                {
                                    result.Add(fileName);
                                }
                            }
                        }
                    }
                }

                return result;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] ListBucketFilesAsync error: {ex.Message}");
                return new List<string>();
            }
        }

        public static async Task<int> GetHzManifestFilesCountAsync()
        {
            try
            {
                var client = SharedHttpClient.Instance;
                string url = $"{SupabaseUrl}/rest/v1/hzmanifest_files?select=id";
                using var request = CreateAuthenticatedRequest(HttpMethod.Get, url);
                request.Headers.Add("Prefer", "count=exact");

                var response = await client.SendAsync(request);
                var content = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[SupabaseConfig] Request failed with status {response.StatusCode}");
                    return 0;
                }

                if (response.Headers.TryGetValues("Content-Range", out var values))
                {
                    var range = values.FirstOrDefault();
                    if (range != null)
                    {
                        var parts = range.Split('/');
                        if (parts.Length == 2 && int.TryParse(parts[1], out int total))
                        {
                            return total;
                        }
                    }
                }

                var manifests = JsonSerializer.Deserialize<List<ManifestFile>>(content, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                return manifests?.Count ?? 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SupabaseConfig] GetHzManifestFilesCountAsync error: {ex.Message}");
                Console.WriteLine($"[SupabaseConfig] Stack trace: {ex.StackTrace}");
                return 0;
            }
        }
    }
}
