using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RvtParamSwapper.Core.Models
{
    /// <summary>
    /// Binding classification for a shared parameter extracted from Revit.
    /// </summary>
    public static class ParameterBindingKinds
    {
        public const string ProjectInstance = "ProjectInstance";
        public const string ProjectType = "ProjectType";
        public const string FamilyOrUnbound = "FamilyOrUnbound";
    }

    /// <summary>
    /// Single SharedParameterElement record captured from an open Revit document.
    /// </summary>
    public sealed class ProjectSharedParameter
    {
        [JsonPropertyName("element_id")]
        public long ElementId { get; set; }

        [JsonPropertyName("guid")]
        public string Guid { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("fop_data_type")]
        public string FopDataType { get; set; } = string.Empty;

        [JsonPropertyName("storage_type")]
        public string StorageType { get; set; } = "Unknown";

        [JsonPropertyName("data_category")]
        public string DataCategory { get; set; } = string.Empty;

        [JsonPropertyName("forge_spec_id")]
        public string ForgeSpecId { get; set; } = string.Empty;

        [JsonPropertyName("binding_kind")]
        public string BindingKind { get; set; } = ParameterBindingKinds.FamilyOrUnbound;

        [JsonPropertyName("bound_categories")]
        public List<string> BoundCategories { get; set; } = new List<string>();

        [JsonPropertyName("group_name")]
        public string GroupName { get; set; } = string.Empty;

        [JsonPropertyName("visible")]
        public bool Visible { get; set; } = true;

        [JsonPropertyName("varies_across_groups")]
        public bool VariesAcrossGroups { get; set; }

        [JsonPropertyName("found_in_files_count")]
        public int FoundInFilesCount { get; set; } = 1;

        [JsonPropertyName("total_files_count")]
        public int TotalFilesCount { get; set; } = 1;

        [JsonPropertyName("source_files")]
        public List<string> SourceFiles { get; set; } = new List<string>();

        [JsonPropertyName("element_ids_by_file")]
        public List<string> ElementIdsByFile { get; set; } = new List<string>();

        [JsonPropertyName("is_active")]
        public bool IsActive { get; set; } = true;

        [JsonPropertyName("has_cross_file_conflict")]
        public bool HasCrossFileConflict { get; set; }

        [JsonPropertyName("cross_file_conflict_reason")]
        public string CrossFileConflictReason { get; set; } = string.Empty;

        [JsonPropertyName("has_cross_file_name_variance")]
        public bool HasCrossFileNameVariance { get; set; }

        [JsonPropertyName("cross_file_name_summary")]
        public string CrossFileNameSummary { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("stream_path")]
        public string StreamPath { get; set; } = string.Empty;

        [JsonIgnore]
        public string FilesSummary =>
            TotalFilesCount <= 1
                ? (FoundInFilesCount > 0 ? "1 / 1" : "0 / 1")
                : $"{FoundInFilesCount} / {TotalFilesCount}";

        [JsonIgnore]
        public string FilesTooltip
        {
            get
            {
                if (ElementIdsByFile.Count > 0)
                {
                    var lines = string.Join("\n", ElementIdsByFile);
                    if (HasCrossFileConflict && !string.IsNullOrWhiteSpace(CrossFileConflictReason))
                    {
                        lines += "\n\n⚠ " + CrossFileConflictReason;
                    }
                    if (HasCrossFileNameVariance && !string.IsNullOrWhiteSpace(CrossFileNameSummary))
                    {
                        lines += "\n\nName variance across files:\n" + CrossFileNameSummary;
                    }
                    return lines;
                }
                return SourceFiles.Count > 0
                    ? string.Join("\n", SourceFiles)
                    : $"ElementId: {ElementId}";
            }
        }

        [JsonIgnore]
        public string BindingSummary
        {
            get
            {
                var prefix = BindingKind switch
                {
                    ParameterBindingKinds.ProjectInstance => "Instance",
                    ParameterBindingKinds.ProjectType => "Type",
                    _ => "Family / Unbound"
                };
                if (BoundCategories.Count == 0)
                {
                    return prefix;
                }
                if (BoundCategories.Count <= 3)
                {
                    return $"{prefix}: {string.Join(", ", BoundCategories)}";
                }
                return $"{prefix}: {BoundCategories[0]}, {BoundCategories[1]} (+{BoundCategories.Count - 2})";
            }
        }

        [JsonIgnore]
        public string TypeDisplay =>
            string.IsNullOrWhiteSpace(DataCategory)
                ? $"{FopDataType} ({StorageType})"
                : $"{FopDataType} [{DataCategory}] ({StorageType})";
    }

    /// <summary>
    /// Snapshot of all SharedParameterElements in a Revit document for pre-patch audit and post-Audit verification.
    /// </summary>
    public sealed class ProjectSnapshot
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("schema_version")]
        public string SchemaVersion { get; set; } = "1.0";

        [JsonPropertyName("captured_at_utc")]
        public string CapturedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");

        [JsonPropertyName("project_name")]
        public string ProjectName { get; set; } = string.Empty;

        [JsonPropertyName("project_path")]
        public string ProjectPath { get; set; } = string.Empty;

        [JsonPropertyName("revit_version")]
        public string RevitVersion { get; set; } = string.Empty;

        [JsonPropertyName("is_workshared")]
        public bool IsWorkshared { get; set; }

        [JsonPropertyName("is_family_document")]
        public bool IsFamilyDocument { get; set; }

        [JsonPropertyName("shared_parameters_filename")]
        public string? SharedParametersFilename { get; set; }

        [JsonPropertyName("source_files")]
        public List<string> SourceFiles { get; set; } = new List<string>();

        [JsonPropertyName("total_files_count")]
        public int TotalFilesCount { get; set; } = 1;

        [JsonPropertyName("parameters")]
        public List<ProjectSharedParameter> Parameters { get; set; } = new List<ProjectSharedParameter>();

        public string ToJson()
        {
            return JsonSerializer.Serialize(this, JsonOptions);
        }

        public void SaveToFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Snapshot path must not be empty.", nameof(path));
            }
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public static ProjectSnapshot FromJson(string json)
        {
            var result = JsonSerializer.Deserialize<ProjectSnapshot>(json, JsonOptions);
            return result ?? throw new InvalidDataException("Failed to deserialize ProjectSnapshot JSON.");
        }

        public static ProjectSnapshot LoadFromFile(string path)
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Project snapshot file not found: {path}", path);
            }
            return FromJson(File.ReadAllText(path, Encoding.UTF8));
        }
    }
}
