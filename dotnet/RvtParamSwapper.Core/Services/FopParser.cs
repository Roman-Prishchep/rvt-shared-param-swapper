using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RvtParamSwapper.Core.Models;

namespace RvtParamSwapper.Core.Services
{
    /// <summary>
    /// Raised when an Autodesk Revit Shared Parameter file (.txt) cannot be decoded or parsed.
    /// </summary>
    public sealed class FopParseException : Exception
    {
        public FopParseException(string message) : base(message) { }
        public FopParseException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>
    /// Shared parameter group definition from *GROUP / GROUP rows.
    /// </summary>
    public sealed class FopGroup
    {
        public string GroupId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// Shared parameter definition from *PARAM / PARAM rows in a Shared Parameter (.txt) file.
    /// </summary>
    public sealed class FopParameter
    {
        public string Guid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string DataCategory { get; set; } = string.Empty;
        public string StorageType { get; set; } = "Unknown";
        public string GroupId { get; set; } = string.Empty;
        public string GroupName { get; set; } = string.Empty;
        public bool Visible { get; set; } = true;
        public string Description { get; set; } = string.Empty;
        public bool UserModifiable { get; set; } = true;
        public bool HideWhenNoValue { get; set; }

        public string DisplayLabel => $"{Name} [{DataType}] ({Guid})";

        public override string ToString() => DisplayLabel;
    }

    /// <summary>
    /// Parsed representation of an Autodesk Revit Shared Parameter (.txt) file.
    /// </summary>
    public sealed class FopDocument
    {
        public string SourcePath { get; set; } = string.Empty;
        public Dictionary<string, FopGroup> Groups { get; } = new Dictionary<string, FopGroup>(StringComparer.Ordinal);
        public List<FopParameter> Parameters { get; } = new List<FopParameter>();
        public Dictionary<string, FopParameter> ByGuid { get; } = new Dictionary<string, FopParameter>(StringComparer.Ordinal);
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Parser for Autodesk Revit Shared Parameter files (UTF-16LE with/without BOM, UTF-16BE, UTF-8-SIG, UTF-8, Windows-1251).
    /// </summary>
    public static class FopParser
    {
#if !NETFRAMEWORK
        static FopParser()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
#endif

        public static FopDocument ParseFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Shared Parameter File path must not be empty.", nameof(path));
            }
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Shared Parameter File not found: {path}", path);
            }

            var raw = File.ReadAllBytes(path);
            var text = DecodeFopBytes(raw, path);
            return ParseText(text, path);
        }

        public static FopDocument ParseText(string text, string sourcePath = "<memory>")
        {
            var doc = new FopDocument { SourcePath = sourcePath };

            var groupCols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = 1,
                ["NAME"] = 2
            };
            var paramCols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["GUID"] = 1,
                ["NAME"] = 2,
                ["DATATYPE"] = 3,
                ["DATACATEGORY"] = 4,
                ["GROUP"] = 5,
                ["VISIBLE"] = 6,
                ["DESCRIPTION"] = 7,
                ["USERMODIFIABLE"] = 8,
                ["HIDEWHENNOVALUE"] = 9
            };

            bool sawFopMarker = false;
            var lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);

            for (int idx = 0; idx < lines.Length; idx++)
            {
                int lineNo = idx + 1;
                var rawLine = lines[idx];
                var stripped = rawLine.Trim();
                if (stripped.Length == 0 || stripped.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                var cols = rawLine.Split('\t');
                var tag = cols[0].Trim().ToUpperInvariant();

                if (tag == "*META" || tag == "META")
                {
                    sawFopMarker = true;
                    continue;
                }

                if (tag == "*GROUP")
                {
                    sawFopMarker = true;
                    groupCols = BuildHeaderMap(cols);
                    continue;
                }

                if (tag == "*PARAM")
                {
                    sawFopMarker = true;
                    paramCols = BuildHeaderMap(cols);
                    continue;
                }

                if (tag == "GROUP")
                {
                    sawFopMarker = true;
                    var gid = GetField(cols, groupCols, "ID", 1);
                    var gname = GetField(cols, groupCols, "NAME", 2);
                    if (string.IsNullOrEmpty(gid))
                    {
                        doc.Warnings.Add($"Line {lineNo}: GROUP row missing ID.");
                        continue;
                    }
                    doc.Groups[gid] = new FopGroup { GroupId = gid, Name = gname };
                    continue;
                }

                if (tag == "PARAM")
                {
                    sawFopMarker = true;
                    var rawGuid = GetField(cols, paramCols, "GUID", 1);
                    if (string.IsNullOrEmpty(rawGuid))
                    {
                        doc.Warnings.Add($"Line {lineNo}: PARAM row missing GUID.");
                        continue;
                    }
                    if (!GuidNormalizer.TryNormalize(rawGuid, out var normGuid))
                    {
                        doc.Warnings.Add($"Line {lineNo}: invalid PARAM GUID '{rawGuid}'.");
                        continue;
                    }

                    var name = GetField(cols, paramCols, "NAME", 2);
                    var dataType = GetField(cols, paramCols, "DATATYPE", 3).ToUpperInvariant();
                    var dataCategory = GetField(cols, paramCols, "DATACATEGORY", 4);
                    var groupId = GetField(cols, paramCols, "GROUP", 5);
                    var groupName = doc.Groups.TryGetValue(groupId, out var grp) ? grp.Name : string.Empty;
                    var visible = ParseFopBool(GetField(cols, paramCols, "VISIBLE", 6), defaultVal: true);
                    var description = GetField(cols, paramCols, "DESCRIPTION", 7);
                    var userModifiable = ParseFopBool(GetField(cols, paramCols, "USERMODIFIABLE", 8), defaultVal: true);
                    var hideWhenNoValue = ParseFopBool(GetField(cols, paramCols, "HIDEWHENNOVALUE", 9), defaultVal: false);

                    var param = new FopParameter
                    {
                        Guid = normGuid,
                        Name = name,
                        DataType = dataType,
                        DataCategory = dataCategory,
                        StorageType = FopDataTypeCatalog.ResolveFopStorageType(dataType),
                        GroupId = groupId,
                        GroupName = groupName,
                        Visible = visible,
                        Description = description,
                        UserModifiable = userModifiable,
                        HideWhenNoValue = hideWhenNoValue
                    };

                    doc.Parameters.Add(param);
                    if (doc.ByGuid.TryGetValue(normGuid, out var prev))
                    {
                        doc.Warnings.Add(
                            $"Duplicate GUID {normGuid} in Shared Parameter File at line {lineNo}: '{name}' conflicts with earlier '{prev.Name}'; keeping first definition.");
                    }
                    else
                    {
                        doc.ByGuid[normGuid] = param;
                    }
                }
            }

            if (!sawFopMarker)
            {
                throw new FopParseException(
                    $"File '{sourcePath}' does not look like a Revit shared parameter file (*META/*GROUP/*PARAM).");
            }

            return doc;
        }

        public static string DecodeFopBytes(byte[] raw, string path = "<memory>")
        {
            if (raw == null)
            {
                throw new ArgumentNullException(nameof(raw));
            }
            if (raw.Length == 0)
            {
                throw new FopParseException($"Shared Parameter File '{path}' is empty.");
            }

            // BOM checks: UTF-16LE, UTF-16BE, UTF-8-SIG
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

            // Heuristic for BOM-less UTF-16LE (common in Windows/Revit exports)
            if (raw.Length >= 4 && raw.Length % 2 == 0)
            {
                int sampleLen = Math.Min(raw.Length, 512);
                int oddZeros = 0;
                int evenZeros = 0;
                for (int i = 0; i < sampleLen; i++)
                {
                    if (raw[i] == 0)
                    {
                        if ((i & 1) == 1)
                        {
                            oddZeros++;
                        }
                        else
                        {
                            evenZeros++;
                        }
                    }
                }

                if (oddZeros > sampleLen / 6 && evenZeros == 0)
                {
                    try
                    {
                        var strictUtf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
                        var candidate = strictUtf16Le.GetString(raw);
                        if (candidate.IndexOf("PARAM\t", StringComparison.Ordinal) >= 0 ||
                            candidate.IndexOf("*PARAM", StringComparison.Ordinal) >= 0 ||
                            candidate.IndexOf("GROUP\t", StringComparison.Ordinal) >= 0 ||
                            candidate.IndexOf("*META", StringComparison.Ordinal) >= 0)
                        {
                            return candidate;
                        }
                    }
                    catch (DecoderFallbackException)
                    {
                        // Fall through to UTF-8 / cp1251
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
                // Fall back to Windows-1251
            }

            try
            {
                return Encoding.GetEncoding(1251).GetString(raw);
            }
            catch (Exception ex)
            {
                throw new FopParseException($"Unable to decode Shared Parameter File '{path}' with supported encodings.", ex);
            }
        }

        private static Dictionary<string, int> BuildHeaderMap(string[] cols)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < cols.Length; i++)
            {
                var key = cols[i].Trim().ToUpperInvariant();
                if (key.Length > 0 && !map.ContainsKey(key))
                {
                    map[key] = i;
                }
            }
            return map;
        }

        private static string GetField(string[] cols, Dictionary<string, int> idxMap, string key, int fallbackIdx)
        {
            int idx = idxMap.TryGetValue(key, out var mappedIdx) ? mappedIdx : fallbackIdx;
            if (idx < 0 || idx >= cols.Length)
            {
                return string.Empty;
            }
            return cols[idx].Trim();
        }

        private static bool ParseFopBool(string val, bool defaultVal)
        {
            var cleaned = val.Trim().ToLowerInvariant();
            if (cleaned.Length == 0)
            {
                return defaultVal;
            }
            if (cleaned == "1" || cleaned == "true" || cleaned == "yes")
            {
                return true;
            }
            if (cleaned == "0" || cleaned == "false" || cleaned == "no")
            {
                return false;
            }
            return defaultVal;
        }
    }
}
