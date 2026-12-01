using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RvtParamSwapper.Core.Services
{
    public sealed class RevitIniLocation
    {
        public string IniPath { get; set; } = string.Empty;
        public string FolderName { get; set; } = string.Empty;
        public int? RevitYear { get; set; }
        public string? RawSharedParametersFilename { get; set; }
        public string? ResolvedFopPath { get; set; }
    }

    /// <summary>
    /// Discovers Autodesk Revit Revit.ini files (from newest Revit version to oldest) and extracts
    /// [Directories] -> SharedParametersFilename without starting Revit.
    /// Supports UTF-16LE (with/without BOM), UTF-16BE, UTF-8, and ANSI (Windows-1251/1252).
    /// </summary>
    public static class RevitIniLocator
    {
        private static readonly Regex YearRegex = new Regex(@"(20\d{2})", RegexOptions.Compiled);

#if !NETFRAMEWORK
        static RevitIniLocator()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
#endif

        public static string GetDefaultRevitAppDataRoot() =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Autodesk",
                "Revit");

        public static string? FindSharedParametersFile(string? customBaseDir = null)
        {
            var all = LocateAll(customBaseDir);
            var hit = all.FirstOrDefault(loc => !string.IsNullOrWhiteSpace(loc.ResolvedFopPath));
            return hit?.ResolvedFopPath;
        }

        public static RevitIniLocation? LocateLatest(string? customBaseDir = null)
        {
            var all = LocateAll(customBaseDir);
            return all.FirstOrDefault(loc => !string.IsNullOrWhiteSpace(loc.ResolvedFopPath))
                ?? all.FirstOrDefault();
        }

        public static IReadOnlyList<RevitIniLocation> LocateAll(string? customBaseDir = null)
        {
            string baseDir = string.IsNullOrWhiteSpace(customBaseDir)
                ? GetDefaultRevitAppDataRoot()
                : customBaseDir!;

            if (!Directory.Exists(baseDir))
            {
                return Array.Empty<RevitIniLocation>();
            }

            var candidates = new List<RevitIniLocation>();
            foreach (string subDir in Directory.EnumerateDirectories(baseDir))
            {
                string iniPath = Path.Combine(subDir, "Revit.ini");
                if (!File.Exists(iniPath))
                {
                    continue;
                }

                string folderName = Path.GetFileName(subDir) ?? string.Empty;
                int? year = ExtractYear(folderName);
                string? rawValue = TryExtractSharedParametersFilename(iniPath);
                string? resolved = ResolveExistingPath(rawValue, subDir);

                candidates.Add(new RevitIniLocation
                {
                    IniPath = iniPath,
                    FolderName = folderName,
                    RevitYear = year,
                    RawSharedParametersFilename = rawValue,
                    ResolvedFopPath = resolved
                });
            }

            return candidates
                .OrderByDescending(c => c.RevitYear ?? -1)
                .ThenByDescending(c => c.FolderName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static string? TryExtractSharedParametersFilename(string iniPath)
        {
            byte[] raw = File.ReadAllBytes(iniPath);
            if (raw.Length == 0)
            {
                return null;
            }

            string text = DecodeIniBytes(raw);
            string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            string currentSection = string.Empty;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith(";", StringComparison.Ordinal) || line.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    currentSection = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }

                if (!string.Equals(currentSection, "Directories", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int eqIdx = line.IndexOf('=');
                if (eqIdx <= 0)
                {
                    continue;
                }

                string key = line.Substring(0, eqIdx).Trim();
                if (!string.Equals(key, "SharedParametersFilename", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string value = line.Substring(eqIdx + 1).Trim();
                if (value.Length >= 2 && value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal))
                {
                    value = value.Substring(1, value.Length - 2).Trim();
                }

                return string.IsNullOrWhiteSpace(value) ? null : value;
            }

            return null;
        }

        private static string? ResolveExistingPath(string? rawValue, string iniDirectory)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return null;
            }

            string expanded = Environment.ExpandEnvironmentVariables(rawValue!.Trim());
            string candidate;
            try
            {
                candidate = Path.IsPathRooted(expanded)
                    ? Path.GetFullPath(expanded)
                    : Path.GetFullPath(Path.Combine(iniDirectory, expanded));
            }
            catch
            {
                return null;
            }

            return File.Exists(candidate) ? candidate : null;
        }

        private static int? ExtractYear(string folderName)
        {
            Match m = YearRegex.Match(folderName);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int yr))
            {
                return yr;
            }
            return null;
        }

        private static string DecodeIniBytes(byte[] raw)
        {
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
            }
            if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
            }
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
            }

            // Heuristic for BOM-less UTF-16LE
            if (raw.Length >= 4 && raw.Length % 2 == 0)
            {
                int sampleLen = Math.Min(raw.Length, 512);
                int oddZeros = 0;
                int evenZeros = 0;
                for (int i = 0; i < sampleLen; i++)
                {
                    if (raw[i] == 0)
                    {
                        if ((i & 1) == 1) oddZeros++;
                        else evenZeros++;
                    }
                }
                if (oddZeros > sampleLen / 6 && evenZeros == 0)
                {
                    try
                    {
                        var strictLe = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
                        string cand = strictLe.GetString(raw);
                        if (cand.IndexOf('[') >= 0 && cand.IndexOf(']') >= 0)
                        {
                            return cand;
                        }
                    }
                    catch (DecoderFallbackException)
                    {
                        // Fall through
                    }
                }
            }

            try
            {
                var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                return strictUtf8.GetString(raw);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(1251).GetString(raw);
            }
        }
    }
}
