using System.IO;
using System.Text.Json;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Tests;

public class ServiceConfigurationSecurityTests
{
    [Fact]
    public void ServiceConfigModel_DefaultsContainNoSensitiveCredentials()
    {
        var model = new ServiceConfigModel();

        Assert.Equal(string.Empty, model.Supabase.ServiceRoleKey);
        Assert.Equal(string.Empty, model.CloudflareR2.AccessKey);
        Assert.Equal(string.Empty, model.CloudflareR2.SecretKey);
        Assert.Equal(string.Empty, model.OnlineFixCloudflareR2.AccessKey);
        Assert.Equal(string.Empty, model.OnlineFixCloudflareR2.SecretKey);
        Assert.Equal(string.Empty, model.Discord.GameRequestWebhookUrl);
        Assert.Equal(string.Empty, model.Discord.BugReportWebhookUrl);
        Assert.Equal(string.Empty, model.Hubcap.ApiKey);
        Assert.Equal(string.Empty, model.ResourceSource.Username);
        Assert.Equal(string.Empty, model.ResourceSource.Password);
    }

    [Fact]
    public void PublicConfigFile_ContainsOnlyNonSecretSupabaseFields()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string publicConfigPath = Path.Combine(repoRoot, "Config", "service-config.public.json");
        Assert.True(File.Exists(publicConfigPath), $"Expected public config file at '{publicConfigPath}'.");

        string json = File.ReadAllText(publicConfigPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("Supabase", out var supabaseEl));
        Assert.False(root.TryGetProperty("CloudflareR2", out _));
        Assert.False(root.TryGetProperty("OnlineFixCloudflareR2", out _));
        Assert.False(root.TryGetProperty("Discord", out _));
        Assert.False(root.TryGetProperty("Hubcap", out _));

        Assert.False(supabaseEl.TryGetProperty("ServiceRoleKey", out _));
        Assert.True(supabaseEl.TryGetProperty("Url", out var urlEl) && !string.IsNullOrWhiteSpace(urlEl.GetString()));
        Assert.True(supabaseEl.TryGetProperty("AnonKey", out var anonEl) && !string.IsNullOrWhiteSpace(anonEl.GetString()));
    }

    [Fact]
    public void BackupCryptoService_WorksWithoutEnvFileOrEnvVar()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"hzbak_test_{Guid.NewGuid():N}.hzbak");
        string? prevEnv = Environment.GetEnvironmentVariable("SPM_BACKUP_PASSWORD");
        try
        {
            Environment.SetEnvironmentVariable("SPM_BACKUP_PASSWORD", null);
            byte[] payload = "730.lua-backup-content"u8.ToArray();
            using (var input = new MemoryStream(payload))
            {
                BackupCryptoService.EncryptStream(input, tempFile);
            }

            using var decrypted = BackupCryptoService.DecryptStream(tempFile);
            Assert.Equal(payload, decrypted.ToArray());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SPM_BACKUP_PASSWORD", prevEnv);
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }
}
