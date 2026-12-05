using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Services.API
{
    public static class EdgeFunctionClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public static async Task<string> PostJsonAsync(
            string functionName,
            object payload,
            bool requireAdminSecret = false,
            HttpClient? client = null,
            CancellationToken cancellationToken = default)
        {
            var supabaseUrl = SupabaseConfig.SupabaseUrl?.TrimEnd('/');
            var anonKey = SupabaseConfig.AnonKey;
            if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(anonKey))
            {
                throw new InvalidOperationException("Supabase public URL and AnonKey must be configured.");
            }

            if (requireAdminSecret && !AdminSessionService.HasAdminSecret)
            {
                throw new UnauthorizedAccessException("Administrator passphrase is required for this action.");
            }

            var url = $"{supabaseUrl}/functions/v1/{functionName}";
            var json = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            request.Headers.Add("apikey", anonKey);
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {anonKey}");

            if (requireAdminSecret)
            {
                request.Headers.Add("x-admin-secret", AdminSessionService.GetAdminSecret());
            }

            var http = client ?? SharedHttpClient.Instance;
            using var response = await http.SendAsync(request, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                if (requireAdminSecret && (int)response.StatusCode == 401)
                {
                    AdminSessionService.Clear();
                }

                string errorMsg = TryExtractErrorMessage(responseBody)
                    ?? $"Edge function '{functionName}' failed (HTTP {(int)response.StatusCode}).";
                throw new HttpRequestException(errorMsg, null, response.StatusCode);
            }

            return responseBody;
        }

        public static async Task<T> PostJsonAsync<T>(
            string functionName,
            object payload,
            bool requireAdminSecret = false,
            HttpClient? client = null,
            CancellationToken cancellationToken = default)
        {
            var body = await PostJsonAsync(functionName, payload, requireAdminSecret, client, cancellationToken);
            return JsonSerializer.Deserialize<T>(body, JsonOptions)
                ?? throw new JsonException($"Edge function '{functionName}' returned an empty response.");
        }

        private static string? TryExtractErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out var errEl))
                {
                    return errEl.GetString();
                }
            }
            catch
            {
                // Ignore non-JSON error body
            }

            return null;
        }
    }
}
