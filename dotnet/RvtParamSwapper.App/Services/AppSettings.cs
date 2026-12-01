using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RvtParamSwapper.App.Services
{
    public sealed class AppSettings
    {
        public const int CurrentSettingsVersion = 3;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("settings_version")]
        public int SettingsVersion { get; set; } = CurrentSettingsVersion;

        [JsonPropertyName("last_fop_path")]
        public string? LastFopPath { get; set; }

        [JsonPropertyName("last_output_directory")]
        public string? LastOutputDirectory { get; set; }

        [JsonPropertyName("keep_existing_description_if_empty")]
        public bool KeepExistingDescriptionIfEmpty { get; set; } = false;

        public static string GetDefaultSettingsPath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "RvtParamSwapper", "settings.json");
        }

        public static AppSettings Load(string? customPath = null)
        {
            string path = string.IsNullOrWhiteSpace(customPath) ? GetDefaultSettingsPath() : customPath!;
            try
            {
                if (!File.Exists(path))
                {
                    return new AppSettings();
                }

                string json = File.ReadAllText(path, Encoding.UTF8);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return new AppSettings();
                }

                int fileVersion = 1;
                if (root.TryGetProperty("settings_version", out var verEl) &&
                    verEl.ValueKind == JsonValueKind.Number &&
                    verEl.TryGetInt32(out int parsedVer))
                {
                    fileVersion = parsedVer;
                }

                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();

                // Migrate v1/v2 settings.json -> v3 (new default: clear empty descriptions unless explicitly kept)
                if (fileVersion < CurrentSettingsVersion)
                {
                    settings.SettingsVersion = CurrentSettingsVersion;
                    settings.KeepExistingDescriptionIfEmpty = false;
                    settings.Save(path);
                }

                return settings;
            }
            catch
            {
                return new AppSettings();
            }
        }

        public void Save(string? customPath = null)
        {
            string path = string.IsNullOrWhiteSpace(customPath) ? GetDefaultSettingsPath() : customPath!;
            try
            {
                SettingsVersion = CurrentSettingsVersion;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string json = JsonSerializer.Serialize(this, JsonOptions);
                File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // Non-fatal if settings directory is read-only
            }
        }
    }
}
