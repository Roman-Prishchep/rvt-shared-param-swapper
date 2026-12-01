using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RvtParamSwapper.Core.Models
{
    /// <summary>
    /// Raised when a mapping JSON or CSV file violates schema or uniqueness constraints.
    /// </summary>
    public sealed class MappingContractException : Exception
    {
        public MappingContractException(string message) : base(message) { }
        public MappingContractException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>
    /// GUID normalization helper aligned with Python rvt_swapper.guid_utils.normalize_guid.
    /// </summary>
    public static class GuidNormalizer
    {
        private static readonly Regex GuidPattern = new Regex(
            @"^\{?[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\}?$",
            RegexOptions.Compiled);

        public static string Normalize(string rawGuid)
        {
            if (!TryNormalize(rawGuid, out var normalized))
            {
                throw new MappingContractException($"Invalid GUID string: '{rawGuid}'.");
            }
            return normalized;
        }

        public static bool TryNormalize(string? rawGuid, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(rawGuid))
            {
                return false;
            }
            var trimmed = rawGuid!.Trim();
            if (!GuidPattern.IsMatch(trimmed))
            {
                return false;
            }
            if (!Guid.TryParse(trimmed, out var parsed))
            {
                return false;
            }
            normalized = parsed.ToString("D").ToLowerInvariant();
            return true;
        }
    }

    /// <summary>
    /// Optional binary patching options synced with schema/mapping.schema.json.
    /// </summary>
    public sealed class MappingOptions
    {
        [JsonPropertyName("update_schedule_headers")]
        public bool UpdateScheduleHeaders { get; set; }

        [JsonPropertyName("update_tag_label_previews")]
        public bool UpdateTagLabelPreviews { get; set; }

        [JsonPropertyName("update_descriptions")]
        public bool UpdateDescriptions { get; set; }
    }

    /// <summary>
    /// Single shared parameter mapping row matching mapping.schema.json.
    /// </summary>
    public sealed class MappingEntry
    {
        [JsonPropertyName("old_guid")]
        public string OldGuid { get; set; } = string.Empty;

        [JsonPropertyName("new_guid")]
        public string NewGuid { get; set; } = string.Empty;

        [JsonPropertyName("old_name")]
        public string? OldName { get; set; }

        [JsonPropertyName("new_name")]
        public string? NewName { get; set; }

        [JsonPropertyName("data_type")]
        public string? DataType { get; set; }

        [JsonPropertyName("element_id")]
        public long? ElementId { get; set; }

        [JsonPropertyName("patch_name")]
        public bool PatchName { get; set; }

        [JsonIgnore]
        public bool IsRenameOnly =>
            GuidNormalizer.TryNormalize(OldGuid, out var og) &&
            GuidNormalizer.TryNormalize(NewGuid, out var ng) &&
            string.Equals(og, ng, StringComparison.Ordinal);
    }

    /// <summary>
    /// Root mapping contract synchronized with schema/mapping.schema.json (schema_version 1.0).
    /// </summary>
    public sealed class MappingSpec
    {
        public const string SupportedSchemaVersion = "1.0";

        private static readonly JsonSerializerOptions WriteJsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("schema_version")]
        public string SchemaVersion { get; set; } = SupportedSchemaVersion;

        [JsonPropertyName("source_project")]
        public string? SourceProject { get; set; }

        [JsonPropertyName("revit_version")]
        public string? RevitVersion { get; set; }

        [JsonPropertyName("target_fop_path")]
        public string? TargetFopPath { get; set; }

        [JsonPropertyName("options")]
        public MappingOptions Options { get; set; } = new MappingOptions();

        [JsonPropertyName("mappings")]
        public List<MappingEntry> Mappings { get; set; } = new List<MappingEntry>();

        /// <summary>
        /// Validate and normalize all fields according to schema/mapping.schema.json and Python contract rules.
        /// </summary>
        public MappingSpec ValidateAndNormalize()
        {
            if (!string.Equals(SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
            {
                throw new MappingContractException(
                    $"Unsupported schema_version '{SchemaVersion}'; expected '{SupportedSchemaVersion}'.");
            }
            if (Mappings == null || Mappings.Count == 0)
            {
                throw new MappingContractException("Mapping list must not be empty.");
            }

            var seenOld = new Dictionary<string, int>(StringComparer.Ordinal);
            var seenNew = new Dictionary<string, int>(StringComparer.Ordinal);
            var normalized = new List<MappingEntry>(Mappings.Count);
            bool allowSameGuidSameNameForDesc = Options?.UpdateDescriptions ?? false;

            for (int i = 0; i < Mappings.Count; i++)
            {
                var item = Mappings[i] ?? throw new MappingContractException($"Mapping item #{i} must not be null.");
                string oldNorm;
                string newNorm;
                try
                {
                    oldNorm = GuidNormalizer.Normalize(item.OldGuid);
                }
                catch (MappingContractException ex)
                {
                    throw new MappingContractException($"Entry #{i}: invalid old_guid '{item.OldGuid}'.", ex);
                }
                try
                {
                    newNorm = GuidNormalizer.Normalize(item.NewGuid);
                }
                catch (MappingContractException ex)
                {
                    throw new MappingContractException($"Entry #{i}: invalid new_guid '{item.NewGuid}'.", ex);
                }

                var oldNameClean = OptionalTrim(item.OldName);
                var newNameClean = OptionalTrim(item.NewName);

                if (oldNorm == newNorm &&
                    (string.IsNullOrEmpty(newNameClean) ||
                     (oldNameClean != null && string.Equals(oldNameClean, newNameClean, StringComparison.Ordinal))))
                {
                    if (!allowSameGuidSameNameForDesc)
                    {
                        throw new MappingContractException(
                            $"Entry #{i}: self-replacement / no-op is not allowed (old_guid == new_guid == {oldNorm} without a distinct new_name).");
                    }
                }

                if (seenOld.TryGetValue(oldNorm, out var prevOldIdx))
                {
                    throw new MappingContractException($"Duplicate old_guid {oldNorm} at entries #{prevOldIdx} and #{i}.");
                }
                seenOld[oldNorm] = i;

                if (seenNew.TryGetValue(newNorm, out var prevNewIdx))
                {
                    throw new MappingContractException($"Duplicate new_guid {newNorm} at entries #{prevNewIdx} and #{i}.");
                }
                seenNew[newNorm] = i;

                normalized.Add(new MappingEntry
                {
                    OldGuid = oldNorm,
                    NewGuid = newNorm,
                    OldName = oldNameClean,
                    NewName = newNameClean,
                    DataType = OptionalTrim(item.DataType),
                    ElementId = item.ElementId,
                    PatchName = item.PatchName
                });
            }

            return new MappingSpec
            {
                SchemaVersion = SchemaVersion,
                SourceProject = OptionalTrim(SourceProject),
                RevitVersion = OptionalTrim(RevitVersion),
                TargetFopPath = OptionalTrim(TargetFopPath),
                Options = new MappingOptions
                {
                    UpdateScheduleHeaders = Options?.UpdateScheduleHeaders ?? false,
                    UpdateTagLabelPreviews = Options?.UpdateTagLabelPreviews ?? false,
                    UpdateDescriptions = Options?.UpdateDescriptions ?? false
                },
                Mappings = normalized
            };
        }

        public string ToJson()
        {
            var normalized = ValidateAndNormalize();
            return JsonSerializer.Serialize(normalized, WriteJsonOptions);
        }

        public void SaveJson(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Output JSON path must not be empty.", nameof(path));
            }
            var json = ToJson();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public string ToCsv(char delimiter = ';')
        {
            var normalized = ValidateAndNormalize();
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(delimiter.ToString(), new[]
            {
                "old_guid", "new_guid", "old_name", "new_name", "data_type", "element_id", "patch_name"
            }));
            foreach (var m in normalized.Mappings)
            {
                sb.AppendLine(string.Join(delimiter.ToString(), new[]
                {
                    CsvEscape(m.OldGuid, delimiter),
                    CsvEscape(m.NewGuid, delimiter),
                    CsvEscape(m.OldName ?? string.Empty, delimiter),
                    CsvEscape(m.NewName ?? string.Empty, delimiter),
                    CsvEscape(m.DataType ?? string.Empty, delimiter),
                    m.ElementId.HasValue ? m.ElementId.Value.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    m.PatchName ? "true" : "false"
                }));
            }
            return sb.ToString();
        }

        public void SaveCsv(string path, char delimiter = ';')
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Output CSV path must not be empty.", nameof(path));
            }
            var csv = ToCsv(delimiter);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            // Write UTF-8 with BOM so Excel on Windows opens Cyrillic cleanly
            File.WriteAllText(path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        public static MappingSpec LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Mapping file path must not be empty.", nameof(path));
            }
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Mapping file not found: {path}", path);
            }

            var text = File.ReadAllText(path, Encoding.UTF8);
            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                return FromJson(text);
            }
            if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
            {
                return FromCsv(text);
            }

            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return trimmed.StartsWith("{", StringComparison.Ordinal) ? FromJson(text) : FromCsv(text);
        }

        public static MappingSpec FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new MappingContractException("Mapping JSON text is empty.");
            }
            var cleaned = json.TrimStart('\uFEFF');
            try
            {
                using var doc = JsonDocument.Parse(cleaned, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false
                });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new MappingContractException("Expected top-level JSON object in mapping file.");
                }

                var allowedTopKeys = new HashSet<string>(StringComparer.Ordinal)
                {
                    "schema_version", "source_project", "revit_version", "target_fop_path", "options", "mappings"
                };
                foreach (var prop in root.EnumerateObject())
                {
                    if (!allowedTopKeys.Contains(prop.Name))
                    {
                        throw new MappingContractException($"Unsupported top-level property '{prop.Name}'.");
                    }
                }

                var schemaVersion = SupportedSchemaVersion;
                if (root.TryGetProperty("schema_version", out var svEl))
                {
                    if (svEl.ValueKind != JsonValueKind.String)
                    {
                        throw new MappingContractException("'schema_version' must be a string.");
                    }
                    schemaVersion = svEl.GetString() ?? string.Empty;
                }
                else
                {
                    throw new MappingContractException("Missing required property 'schema_version'.");
                }

                var options = ParseOptionsElement(root);

                if (!root.TryGetProperty("mappings", out var mappingsEl) || mappingsEl.ValueKind != JsonValueKind.Array)
                {
                    throw new MappingContractException("'mappings' must be a JSON array.");
                }

                var allowedItemKeys = new HashSet<string>(StringComparer.Ordinal)
                {
                    "old_guid", "new_guid", "old_name", "new_name", "data_type", "element_id", "patch_name"
                };

                var entries = new List<MappingEntry>();
                int idx = 0;
                foreach (var itemEl in mappingsEl.EnumerateArray())
                {
                    if (itemEl.ValueKind != JsonValueKind.Object)
                    {
                        throw new MappingContractException($"Mapping item #{idx} must be a JSON object.");
                    }
                    foreach (var itemProp in itemEl.EnumerateObject())
                    {
                        if (!allowedItemKeys.Contains(itemProp.Name))
                        {
                            throw new MappingContractException($"Mapping item #{idx}: unsupported property '{itemProp.Name}'.");
                        }
                    }

                    if (!itemEl.TryGetProperty("old_guid", out var oldEl) || oldEl.ValueKind != JsonValueKind.String)
                    {
                        throw new MappingContractException($"Mapping item #{idx} must contain string 'old_guid'.");
                    }
                    if (!itemEl.TryGetProperty("new_guid", out var newEl) || newEl.ValueKind != JsonValueKind.String)
                    {
                        throw new MappingContractException($"Mapping item #{idx} must contain string 'new_guid'.");
                    }

                    entries.Add(new MappingEntry
                    {
                        OldGuid = oldEl.GetString() ?? string.Empty,
                        NewGuid = newEl.GetString() ?? string.Empty,
                        OldName = GetOptionalString(itemEl, "old_name", idx),
                        NewName = GetOptionalString(itemEl, "new_name", idx),
                        DataType = GetOptionalString(itemEl, "data_type", idx),
                        ElementId = GetOptionalInt64(itemEl, "element_id", idx),
                        PatchName = GetOptionalBool(itemEl, "patch_name", defaultVal: false, $"mappings[{idx}].patch_name")
                    });
                    idx++;
                }

                var spec = new MappingSpec
                {
                    SchemaVersion = schemaVersion,
                    SourceProject = GetOptionalString(root, "source_project", -1),
                    RevitVersion = GetOptionalString(root, "revit_version", -1),
                    TargetFopPath = GetOptionalString(root, "target_fop_path", -1),
                    Options = options,
                    Mappings = entries
                };
                return spec.ValidateAndNormalize();
            }
            catch (JsonException ex)
            {
                throw new MappingContractException($"Invalid JSON in mapping file: {ex.Message}", ex);
            }
        }

        public static MappingSpec FromCsv(string csvText)
        {
            if (string.IsNullOrWhiteSpace(csvText))
            {
                throw new MappingContractException("CSV mapping file is empty.");
            }
            var cleaned = csvText.TrimStart('\uFEFF');
            var delimiter = DetectCsvDelimiter(cleaned);
            var rows = ParseCsvRows(cleaned, delimiter)
                .Where(r => r.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                .ToList();

            if (rows.Count == 0)
            {
                throw new MappingContractException("CSV mapping file is empty.");
            }

            var headerCandidates = rows[0].Select(c => c.Trim().ToLowerInvariant()).ToList();
            bool hasHeader = headerCandidates.Contains("old_guid") && headerCandidates.Contains("new_guid");
            var entries = new List<MappingEntry>();

            if (hasHeader)
            {
                var colIdx = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < headerCandidates.Count; i++)
                {
                    if (!colIdx.ContainsKey(headerCandidates[i]))
                    {
                        colIdx[headerCandidates[i]] = i;
                    }
                }

                for (int r = 1; r < rows.Count; r++)
                {
                    var row = rows[r];
                    string? GetCol(string name)
                    {
                        if (!colIdx.TryGetValue(name, out int idx) || idx < 0 || idx >= row.Count)
                        {
                            return null;
                        }
                        return OptionalTrim(row[idx]);
                    }

                    var oldG = GetCol("old_guid");
                    var newG = GetCol("new_guid");
                    if (string.IsNullOrEmpty(oldG) || string.IsNullOrEmpty(newG))
                    {
                        throw new MappingContractException($"CSV row {r + 1} missing old_guid or new_guid.");
                    }

                    entries.Add(new MappingEntry
                    {
                        OldGuid = oldG!,
                        NewGuid = newG!,
                        OldName = GetCol("old_name"),
                        NewName = GetCol("new_name"),
                        DataType = GetCol("data_type"),
                        ElementId = ParseOptionalInt64String(GetCol("element_id"), "element_id"),
                        PatchName = ParseFlexibleBool(GetCol("patch_name"), defaultVal: false, "patch_name")
                    });
                }
            }
            else
            {
                for (int r = 0; r < rows.Count; r++)
                {
                    var row = rows[r];
                    if (row.Count < 2)
                    {
                        throw new MappingContractException(
                            $"CSV row {r + 1} must have at least 2 columns (old_guid, new_guid).");
                    }

                    entries.Add(new MappingEntry
                    {
                        OldGuid = row[0].Trim(),
                        NewGuid = row[1].Trim(),
                        OldName = row.Count > 2 ? OptionalTrim(row[2]) : null,
                        NewName = row.Count > 3 ? OptionalTrim(row[3]) : null,
                        DataType = row.Count > 4 ? OptionalTrim(row[4]) : null,
                        ElementId = row.Count > 5 ? ParseOptionalInt64String(OptionalTrim(row[5]), "element_id") : null,
                        PatchName = row.Count > 6 && ParseFlexibleBool(OptionalTrim(row[6]), defaultVal: false, "patch_name")
                    });
                }
            }

            return new MappingSpec { Mappings = entries }.ValidateAndNormalize();
        }

        private static MappingOptions ParseOptionsElement(JsonElement root)
        {
            if (!root.TryGetProperty("options", out var optsEl) || optsEl.ValueKind == JsonValueKind.Null)
            {
                return new MappingOptions();
            }
            if (optsEl.ValueKind != JsonValueKind.Object)
            {
                throw new MappingContractException("'options' must be a JSON object.");
            }

            var allowedOptionKeys = new HashSet<string>(StringComparer.Ordinal)
            {
                "update_schedule_headers", "update_tag_label_previews", "update_descriptions"
            };
            foreach (var prop in optsEl.EnumerateObject())
            {
                if (!allowedOptionKeys.Contains(prop.Name))
                {
                    throw new MappingContractException($"Unsupported property '{prop.Name}' inside 'options'.");
                }
            }

            return new MappingOptions
            {
                UpdateScheduleHeaders = GetStrictBool(optsEl, "update_schedule_headers", "options.update_schedule_headers"),
                UpdateTagLabelPreviews = GetStrictBool(optsEl, "update_tag_label_previews", "options.update_tag_label_previews"),
                UpdateDescriptions = GetStrictBool(optsEl, "update_descriptions", "options.update_descriptions")
            };
        }

        private static bool GetStrictBool(JsonElement obj, string propName, string fieldPath)
        {
            if (!obj.TryGetProperty(propName, out var el))
            {
                return false;
            }
            if (el.ValueKind == JsonValueKind.True)
            {
                return true;
            }
            if (el.ValueKind == JsonValueKind.False)
            {
                return false;
            }
            throw new MappingContractException($"Invalid boolean value for '{fieldPath}': expected true or false.");
        }

        private static bool GetOptionalBool(JsonElement obj, string propName, bool defaultVal, string fieldPath)
        {
            if (!obj.TryGetProperty(propName, out var el) || el.ValueKind == JsonValueKind.Null)
            {
                return defaultVal;
            }
            if (el.ValueKind == JsonValueKind.True)
            {
                return true;
            }
            if (el.ValueKind == JsonValueKind.False)
            {
                return false;
            }
            if (el.ValueKind == JsonValueKind.String)
            {
                return ParseFlexibleBool(el.GetString(), defaultVal, fieldPath);
            }
            throw new MappingContractException($"Invalid boolean value for '{fieldPath}'.");
        }

        private static string? GetOptionalString(JsonElement obj, string propName, int idx)
        {
            if (!obj.TryGetProperty(propName, out var el) || el.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (el.ValueKind != JsonValueKind.String)
            {
                var scope = idx >= 0 ? $"Mapping item #{idx}: " : string.Empty;
                throw new MappingContractException($"{scope}'{propName}' must be a string or null.");
            }
            return OptionalTrim(el.GetString());
        }

        private static long? GetOptionalInt64(JsonElement obj, string propName, int idx)
        {
            if (!obj.TryGetProperty(propName, out var el) || el.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var val))
            {
                return val;
            }
            if (el.ValueKind == JsonValueKind.String)
            {
                return ParseOptionalInt64String(OptionalTrim(el.GetString()), propName);
            }
            throw new MappingContractException($"Mapping item #{idx}: invalid integer value for '{propName}'.");
        }

        private static long? ParseOptionalInt64String(string? raw, string fieldName)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
            throw new MappingContractException($"Invalid integer value for {fieldName}: '{raw}'.");
        }

        private static bool ParseFlexibleBool(string? raw, bool defaultVal, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return defaultVal;
            }
            switch (raw!.Trim().ToLowerInvariant())
            {
                case "true":
                case "1":
                case "yes":
                case "y":
                    return true;
                case "false":
                case "0":
                case "no":
                case "n":
                    return false;
                default:
                    throw new MappingContractException($"Invalid boolean value for {fieldName}: '{raw}'.");
            }
        }

        private static string? OptionalTrim(string? value)
        {
            if (value == null)
            {
                return null;
            }
            var trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        private static char DetectCsvDelimiter(string text)
        {
            var firstLine = text
                .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None)
                .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;

            char[] candidates = { ',', ';', '\t' };
            foreach (var delim in candidates)
            {
                var cols = ParseCsvRows(firstLine, delim).FirstOrDefault() ?? new List<string>();
                var lowered = new HashSet<string>(cols.Select(c => c.Trim().ToLowerInvariant()), StringComparer.Ordinal);
                if (lowered.Contains("old_guid") && lowered.Contains("new_guid"))
                {
                    return delim;
                }
            }

            char bestDelim = ',';
            int bestCols = 0;
            foreach (var delim in candidates)
            {
                var cols = ParseCsvRows(firstLine, delim).FirstOrDefault() ?? new List<string>();
                if (cols.Count > bestCols)
                {
                    bestCols = cols.Count;
                    bestDelim = delim;
                }
            }
            return bestDelim;
        }

        private static List<List<string>> ParseCsvRows(string text, char delimiter)
        {
            var rows = new List<List<string>>();
            var currentRow = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(ch);
                    }
                }
                else
                {
                    if (ch == '"')
                    {
                        inQuotes = true;
                    }
                    else if (ch == delimiter)
                    {
                        currentRow.Add(field.ToString());
                        field.Clear();
                    }
                    else if (ch == '\r' || ch == '\n')
                    {
                        if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        {
                            i++;
                        }
                        currentRow.Add(field.ToString());
                        field.Clear();
                        rows.Add(currentRow);
                        currentRow = new List<string>();
                    }
                    else
                    {
                        field.Append(ch);
                    }
                }
            }

            if (field.Length > 0 || currentRow.Count > 0)
            {
                currentRow.Add(field.ToString());
                rows.Add(currentRow);
            }

            return rows;
        }

        private static string CsvEscape(string value, char delimiter)
        {
            bool mustQuote = value.IndexOf(delimiter) >= 0 ||
                             value.IndexOf('"') >= 0 ||
                             value.IndexOf('\n') >= 0 ||
                             value.IndexOf('\r') >= 0;
            if (!mustQuote)
            {
                return value;
            }
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
