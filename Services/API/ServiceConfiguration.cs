using System;
using System.IO;
using System.Text.Json;

namespace SteamPluginManager
{
    public static class ServiceConfiguration
    {
        private static readonly object LockObj = new();
        private static ServiceConfigModel? _cachedConfig;

        public static ServiceConfigModel Current
        {
            get
            {
                if (_cachedConfig != null)
                    return _cachedConfig;

                lock (LockObj)
                {
                    if (_cachedConfig != null)
                        return _cachedConfig;

                    var config = new ServiceConfigModel();
                    var publicConfigPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", "service-config.public.json");

                    if (File.Exists(publicConfigPath))
                    {
                        var json = File.ReadAllText(publicConfigPath);
                        if (!string.IsNullOrWhiteSpace(json))
                        {
                            var fileConfig = JsonSerializer.Deserialize<ServiceConfigModel>(json, new JsonSerializerOptions
                            {
                                PropertyNameCaseInsensitive = true
                            });

                            if (fileConfig != null)
                            {
                                if (!string.IsNullOrWhiteSpace(fileConfig.Supabase.Url))
                                    config.Supabase.Url = fileConfig.Supabase.Url.Trim();
                                if (!string.IsNullOrWhiteSpace(fileConfig.Supabase.AnonKey))
                                    config.Supabase.AnonKey = fileConfig.Supabase.AnonKey.Trim();
                                if (!string.IsNullOrWhiteSpace(fileConfig.Supabase.StorageBucketName))
                                    config.Supabase.StorageBucketName = fileConfig.Supabase.StorageBucketName.Trim();
                            }
                        }
                    }

                    _cachedConfig = config;
                    return _cachedConfig;
                }
            }
        }

        public static void Reload()
        {
            lock (LockObj)
            {
                _cachedConfig = null;
            }
        }
    }

    public class ServiceConfigModel
    {
        public SupabaseSettings Supabase { get; set; } = new();
        public CloudflareR2Settings CloudflareR2 { get; set; } = new();
        public CloudflareR2Settings OnlineFixCloudflareR2 { get; set; } = new();
        public DiscordSettings Discord { get; set; } = new();
        public HubcapSettings Hubcap { get; set; } = new();
        public ResourceSourceSettings ResourceSource { get; set; } = new();
    }

    public class ResourceSourceSettings
    {
        public string UploadsBaseUrl { get; set; } = "https://uploads.online-fix.me:2053";
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string ArchivePassword { get; set; } = "online-fix.me";
        public string StoragePrefix { get; set; } = "onlinefix/";
        public bool AutoProcessOnManifestSuccess { get; set; } = true;
    }

    public class HubcapSettings
    {
        public string ApiKey { get; set; } = string.Empty;
        public string BaseUrl { get; set; } = "https://hubcapmanifest.com/api/v1";
    }

    public class SupabaseSettings
    {
        public string Url { get; set; } = string.Empty;
        public string StorageUrl { get; set; } = string.Empty;
        public string AnonKey { get; set; } = string.Empty;
        public string ServiceRoleKey { get; set; } = string.Empty;
        public string StorageBucketName { get; set; } = string.Empty;
    }

    public class CloudflareR2Settings
    {
        public string Endpoint { get; set; } = string.Empty;
        public string AccessKey { get; set; } = string.Empty;
        public string SecretKey { get; set; } = string.Empty;
        public string Bucket { get; set; } = string.Empty;
    }

    public class DiscordSettings
    {
        public string GameRequestWebhookUrl { get; set; } = string.Empty;
        public string BugReportWebhookUrl { get; set; } = string.Empty;
    }
}

