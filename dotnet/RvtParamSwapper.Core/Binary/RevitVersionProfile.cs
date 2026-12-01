using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class UnsupportedRevitVersionException : PatcherException
    {
        public int RevitYear { get; }

        public UnsupportedRevitVersionException(int revitYear)
            : base(RevitVersionProfileRegistry.FormatUnsupportedMessage(revitYear))
        {
            RevitYear = revitYear;
        }
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RevitBinaryEra
    {
        PreForge2020,
        Hybrid2021,
        ForgeExternal2022,
        RevitLocalShared32Bit2023,
        Forge64Bit2024Plus
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RevitExternalUriKind
    {
        None,
        ExternalV1,
        RevitLocalSharedDocEid,
        RevitLocalSharedParamGuid
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RevitProfileSource
    {
        BuiltIn,
        UserCalibrated
    }

    /// <summary>
    /// Declarative binary layout profile for a specific Autodesk Revit major version (2020–2027 built-in, 2028+ user-calibrated).
    /// </summary>
    public sealed class RevitVersionProfile
    {
        private static readonly byte[] TagBridgeMarker16 =
        {
            0x00, 0x00, 0x00, 0x00,
            0xFF, 0xFF, 0xFF, 0xFF,
            0x00, 0x00, 0x00, 0x00,
            0x01, 0x00, 0x00, 0x00
        };

        private static readonly byte[] TagBridgeMarker12 =
        {
            0x00, 0x00, 0x00, 0x00,
            0xFF, 0xFF, 0xFF, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF
        };

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        [JsonPropertyName("year")]
        public int Year { get; set; }

        [JsonPropertyName("era")]
        public RevitBinaryEra Era { get; set; }

        [JsonPropertyName("source")]
        public RevitProfileSource Source { get; set; } = RevitProfileSource.BuiltIn;

        [JsonPropertyName("partition_magic")]
        public ushort PartitionMagic { get; set; }

        [JsonPropertyName("partition_chain_tag")]
        public ushort PartitionChainTag { get; set; }

        [JsonPropertyName("is_32bit_element_id")]
        public bool Is32BitElementId { get; set; }

        [JsonPropertyName("shared_param_body_magic")]
        public uint SharedParamBodyMagic { get; set; }

        [JsonPropertyName("description_len_rel_offset")]
        public int DescriptionLenRelativeOffset { get; set; }

        [JsonPropertyName("external_uri_kind")]
        public RevitExternalUriKind ExternalUriKind { get; set; }

        [JsonPropertyName("external_id_prefix")]
        public string ExternalIdPrefix { get; set; } = string.Empty;

        [JsonPropertyName("has_group_forge_id")]
        public bool HasGroupForgeId { get; set; }

        [JsonPropertyName("guid_to_name_marker_len")]
        public int GuidToNameMarkerLen { get; set; }

        [JsonPropertyName("after_uri_element_id_offset")]
        public int AfterUriElementIdOffset { get; set; }

        [JsonPropertyName("schedule_section_marker")]
        public ushort ScheduleSectionMarker { get; set; }

        [JsonPropertyName("schedule_field_marker1_rel")]
        public int ScheduleFieldMarker1Rel { get; set; }

        [JsonPropertyName("schedule_field_ff4_rel")]
        public int ScheduleFieldFf4Rel { get; set; }

        [JsonPropertyName("schedule_field_marker2_rel")]
        public int ScheduleFieldMarker2Rel { get; set; }

        [JsonPropertyName("schedule_field_param_eid_rel")]
        public int ScheduleFieldParamEidRel { get; set; }

        [JsonPropertyName("schedule_field_zeros_len")]
        public int ScheduleFieldZerosLen { get; set; }

        [JsonPropertyName("schedule_combined_component_has_param_name")]
        public bool ScheduleCombinedComponentHasParamName { get; set; } = true;

        [JsonPropertyName("schedule_table_cell_has_forge_units")]
        public bool ScheduleTableCellHasForgeUnits { get; set; } = true;

        [JsonPropertyName("schedule_table_cell_trailing_ff_bytes")]
        public int ScheduleTableCellTrailingFfBytes { get; set; } = 16;

        [JsonPropertyName("tag_bridge_len")]
        public int TagBridgeLen { get; set; } = 12;

        [JsonPropertyName("forge_base_class_tag")]
        public ushort? ForgeBaseClassTag { get; set; }

        [JsonPropertyName("class_tags")]
        public Dictionary<string, string> ClassTags { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("legacy_unit_type_map")]
        public Dictionary<uint, string>? LegacyUnitTypeMap { get; set; }

        [JsonPropertyName("calibrated_at_utc")]
        public string? CalibratedAtUtc { get; set; }

        [JsonPropertyName("calibration_notes")]
        public string? CalibrationNotes { get; set; }

        [JsonIgnore]
        public int DescriptionTextRelativeOffset => DescriptionLenRelativeOffset + 4;

        [JsonIgnore]
        public int RefStride => Is32BitElementId ? 4 : 8;

        [JsonIgnore]
        public int ScheduleFieldFooterTotalLen => ScheduleFieldParamEidRel + (Is32BitElementId ? 4 : 8);

        public byte[] GetPartitionMagicBytes() =>
            new[] { (byte)(PartitionMagic & 0xFF), (byte)(PartitionMagic >> 8) };

        public byte[] GetEndBucketMarkerBytes() =>
            new byte[] { (byte)(PartitionMagic & 0xFF), (byte)(PartitionMagic >> 8), 0x00, 0x00, 0x00, 0x00 };

        public byte[] GetScheduleSectionMarkerBytes() =>
            new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, (byte)(ScheduleSectionMarker & 0xFF), (byte)(ScheduleSectionMarker >> 8) };

        public byte[] GetTagBridgeMarkerBytes() =>
            TagBridgeLen == 16 ? TagBridgeMarker16 : TagBridgeMarker12;

        public Dictionary<ushort, string> BuildClassTagMap()
        {
            var map = new Dictionary<ushort, string>();
            if (ClassTags == null) return map;
            foreach (var kvp in ClassTags)
            {
                if (TryParseHexUShort(kvp.Key, out ushort tag) && !string.IsNullOrWhiteSpace(kvp.Value))
                {
                    map[tag] = kvp.Value.Trim().ToUpperInvariant();
                }
            }
            return map;
        }

        public void SetClassTagMap(IDictionary<ushort, string> map)
        {
            ClassTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in map.OrderBy(k => k.Key))
            {
                ClassTags[$"0x{kvp.Key:X4}"] = kvp.Value.Trim().ToUpperInvariant();
            }
        }

        public bool TryResolveClassTag(ushort classTag, out string fopDataType)
        {
            var map = BuildClassTagMap();
            if (map.TryGetValue(classTag, out var val))
            {
                fopDataType = val;
                return true;
            }
            fopDataType = string.Empty;
            return false;
        }

        public bool IsFamilyTypeClassTag(ushort classTag)
        {
            return TryResolveClassTag(classTag, out var dt) &&
                   string.Equals(dt, "FAMILYTYPE", StringComparison.OrdinalIgnoreCase);
        }

        public bool IsFixtureUnitClassTag(ushort classTag)
        {
            return TryResolveClassTag(classTag, out var dt) &&
                   string.Equals(dt, "FIXTUREUNIT", StringComparison.OrdinalIgnoreCase);
        }

        public RevitVersionProfile Clone()
        {
            var json = ToJson();
            return FromJson(json);
        }

        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        public static RevitVersionProfile FromJson(string json)
        {
            var p = JsonSerializer.Deserialize<RevitVersionProfile>(json, JsonOptions);
            if (p == null)
            {
                throw new InvalidDataException("Failed to deserialize RevitVersionProfile JSON.");
            }
            p.ClassTags ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return p;
        }

        public static bool TryParseHexUShort(string raw, out ushort value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return ushort.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            }
            return ushort.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }

    public sealed class PartitionStreamSpec
    {
        public byte MagicLo { get; set; }
        public byte MagicHi { get; set; }
        public ushort ChainTag { get; set; }
        public byte[] EndBucketMarker { get; set; } = Array.Empty<byte>();
    }

    /// <summary>
    /// Central version profile registry containing all 8 empirically verified built-in Revit profiles (2020–2027)
    /// and loading user-calibrated JSON profiles for Revit 2028+ from %LocalAppData%\RvtParamSwapper\profiles\revit_&lt;year&gt;.json.
    /// </summary>
    public static class RevitVersionProfileRegistry
    {
        public const int MinSupportedRevitYear = 2020;
        public const int MaxBuiltInRevitYear = 2027;

        private static readonly object SyncLock = new object();
        private static readonly Dictionary<int, RevitVersionProfile> BuiltInProfiles = CreateBuiltInProfiles();
        private static readonly ConcurrentDictionary<int, RevitVersionProfile> UserProfiles = new ConcurrentDictionary<int, RevitVersionProfile>();
        private static bool _userProfilesLoaded;

        public static string DefaultUserProfilesDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RvtParamSwapper", "profiles");

        public static string FormatUnsupportedMessage(int year) =>
            $"Autodesk Revit {year} is not supported. Supported versions: Revit 2020–2027 (plus calibration for 2028+).";

        public static bool IsBuiltInYear(int year) => BuiltInProfiles.ContainsKey(year);

        public static bool IsSupportedOrCalibrated(int year) => TryGetProfile(year, out _);

        public static void EnsureSupportedOrThrow(int? revitYear)
        {
            if (revitYear.HasValue && revitYear.Value < MinSupportedRevitYear)
            {
                throw new UnsupportedRevitVersionException(revitYear.Value);
            }
        }

        public static bool TryGetProfile(int year, out RevitVersionProfile? profile)
        {
            if (BuiltInProfiles.TryGetValue(year, out var builtIn))
            {
                profile = builtIn;
                return true;
            }

            EnsureUserProfilesLoaded();
            if (UserProfiles.TryGetValue(year, out var userProf))
            {
                profile = userProf;
                return true;
            }

            profile = null;
            return false;
        }

        public static RevitVersionProfile GetProfileOrThrow(int year)
        {
            EnsureSupportedOrThrow(year);
            if (TryGetProfile(year, out var prof) && prof != null)
            {
                return prof;
            }
            throw new KeyNotFoundException($"No binary profile registered for Autodesk Revit {year}.");
        }

        public static IReadOnlyList<RevitVersionProfile> GetAllProfiles()
        {
            EnsureUserProfilesLoaded();
            return BuiltInProfiles.Values
                .Concat(UserProfiles.Values)
                .OrderBy(p => p.Year)
                .ToList();
        }

        public static IReadOnlyList<PartitionStreamSpec> GetAllPartitionSpecs()
        {
            var seen = new HashSet<(ushort Magic, ushort ChainTag)>();
            var list = new List<PartitionStreamSpec>();
            foreach (var p in GetAllProfiles())
            {
                if (p.PartitionMagic == 0 || p.PartitionChainTag == 0) continue;
                if (seen.Add((p.PartitionMagic, p.PartitionChainTag)))
                {
                    list.Add(new PartitionStreamSpec
                    {
                        MagicLo = (byte)(p.PartitionMagic & 0xFF),
                        MagicHi = (byte)(p.PartitionMagic >> 8),
                        ChainTag = p.PartitionChainTag,
                        EndBucketMarker = p.GetEndBucketMarkerBytes()
                    });
                }
            }
            return list;
        }

        public static void ReloadUserProfiles(string? customDirectory = null)
        {
            lock (SyncLock)
            {
                UserProfiles.Clear();
                string dir = string.IsNullOrWhiteSpace(customDirectory) ? DefaultUserProfilesDirectory : customDirectory!;
                if (Directory.Exists(dir))
                {
                    foreach (string file in Directory.GetFiles(dir, "revit_*.json"))
                    {
                        try
                        {
                            string json = File.ReadAllText(file);
                            var prof = RevitVersionProfile.FromJson(json);
                            if (prof.Year > MaxBuiltInRevitYear)
                            {
                                prof.Source = RevitProfileSource.UserCalibrated;
                                UserProfiles[prof.Year] = prof;
                            }
                        }
                        catch
                        {
                            // Ignore malformed user profile JSONs safely; fail-closed will treat version as uncalibrated
                        }
                    }
                }
                _userProfilesLoaded = true;
            }
        }

        public static string SaveUserProfile(RevitVersionProfile profile, string? customDirectory = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (profile.Year <= MaxBuiltInRevitYear)
            {
                throw new InvalidOperationException($"Built-in Revit {profile.Year} profiles cannot be overwritten by user calibration.");
            }

            string dir = string.IsNullOrWhiteSpace(customDirectory) ? DefaultUserProfilesDirectory : customDirectory!;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"revit_{profile.Year}.json");
            profile.Source = RevitProfileSource.UserCalibrated;
            File.WriteAllText(path, profile.ToJson(), new System.Text.UTF8Encoding(false));
            UserProfiles[profile.Year] = profile;
            _userProfilesLoaded = true;
            return path;
        }

        public static void RegisterUserProfileInMemory(RevitVersionProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (profile.Year <= MaxBuiltInRevitYear)
            {
                throw new InvalidOperationException($"Cannot override built-in profile for Revit {profile.Year}.");
            }
            profile.Source = RevitProfileSource.UserCalibrated;
            UserProfiles[profile.Year] = profile;
            _userProfilesLoaded = true;
        }

        public static void UnregisterUserProfileInMemory(int year)
        {
            UserProfiles.TryRemove(year, out _);
        }

        private static void EnsureUserProfilesLoaded()
        {
            if (_userProfilesLoaded) return;
            ReloadUserProfiles();
        }

        private static Dictionary<int, RevitVersionProfile> CreateBuiltInProfiles()
        {
            var r2020 = new RevitVersionProfile
            {
                Year = 2020,
                Era = RevitBinaryEra.PreForge2020,
                Source = RevitProfileSource.BuiltIn,
                PartitionMagic = 0x0D70,
                PartitionChainTag = 0x0D69,
                Is32BitElementId = true,
                SharedParamBodyMagic = 0x0ACEu,
                DescriptionLenRelativeOffset = 0x49,
                ExternalUriKind = RevitExternalUriKind.None,
                ExternalIdPrefix = string.Empty,
                HasGroupForgeId = false,
                GuidToNameMarkerLen = 2,
                AfterUriElementIdOffset = 4,
                ScheduleSectionMarker = 0x0ED6,
                ScheduleFieldMarker1Rel = 12,
                ScheduleFieldFf4Rel = 22,
                ScheduleFieldMarker2Rel = 32,
                ScheduleFieldParamEidRel = 58,
                ScheduleFieldZerosLen = 8,
                ScheduleCombinedComponentHasParamName = false,
                ScheduleTableCellHasForgeUnits = false,
                ScheduleTableCellTrailingFfBytes = 4,
                TagBridgeLen = 16,
                ForgeBaseClassTag = 0x0243,
                LegacyUnitTypeMap = CreateR2020UnitTypeMap()
            };
            r2020.SetClassTagMap(new Dictionary<ushort, string>
            {
                [0x023D] = "TEXT",
                [0x04CA] = "LOADCLASSIFICATION",
                [0x0A48] = "FAMILYTYPE",
                [0x0A4D] = "FIXTUREUNIT",
                [0x0A57] = "IMAGE",
                [0x0A5B] = "INTEGER",
                [0x0A74] = "MATERIAL",
                [0x0A79] = "NOOFPOLES",
                [0x0AB5] = "MULTILINETEXT",
                [0x0AB9] = "URL",
                [0x0AC7] = "YESNO"
            });

            var r2021 = new RevitVersionProfile
            {
                Year = 2021,
                Era = RevitBinaryEra.Hybrid2021,
                Source = RevitProfileSource.BuiltIn,
                PartitionMagic = 0x0D74,
                PartitionChainTag = 0x0D6D,
                Is32BitElementId = true,
                SharedParamBodyMagic = 0x0ACEu,
                DescriptionLenRelativeOffset = 0x49,
                ExternalUriKind = RevitExternalUriKind.None,
                ExternalIdPrefix = string.Empty,
                HasGroupForgeId = false,
                GuidToNameMarkerLen = 2,
                AfterUriElementIdOffset = 4,
                ScheduleSectionMarker = 0x0ED8,
                ScheduleFieldMarker1Rel = 12,
                ScheduleFieldFf4Rel = 22,
                ScheduleFieldMarker2Rel = 32,
                ScheduleFieldParamEidRel = 58,
                ScheduleFieldZerosLen = 8,
                ScheduleCombinedComponentHasParamName = false,
                ScheduleTableCellHasForgeUnits = true,
                ScheduleTableCellTrailingFfBytes = 4,
                TagBridgeLen = 16,
                ForgeBaseClassTag = 0x0254
            };
            r2021.SetClassTagMap(new Dictionary<ushort, string>
            {
                [0x024E] = "TEXT",
                [0x04E5] = "LOADCLASSIFICATION",
                [0x0A48] = "FAMILYTYPE",
                [0x0A4D] = "FIXTUREUNIT",
                [0x0A57] = "IMAGE",
                [0x0A5B] = "INTEGER",
                [0x0A74] = "MATERIAL",
                [0x0A79] = "NOOFPOLES",
                [0x0AB5] = "MULTILINETEXT",
                [0x0AB9] = "URL",
                [0x0AC7] = "YESNO"
            });

            var r2022 = new RevitVersionProfile
            {
                Year = 2022,
                Era = RevitBinaryEra.ForgeExternal2022,
                Source = RevitProfileSource.BuiltIn,
                PartitionMagic = 0x0DE9,
                PartitionChainTag = 0x0DE2,
                Is32BitElementId = true,
                SharedParamBodyMagic = 0x0B39u,
                DescriptionLenRelativeOffset = 0x49,
                ExternalUriKind = RevitExternalUriKind.ExternalV1,
                ExternalIdPrefix = "autodesk.parameter.aec.revit.external.-1:",
                HasGroupForgeId = false,
                GuidToNameMarkerLen = 2,
                AfterUriElementIdOffset = 4,
                ScheduleSectionMarker = 0x0F52,
                ScheduleFieldMarker1Rel = 12,
                ScheduleFieldFf4Rel = 22,
                ScheduleFieldMarker2Rel = 36,
                ScheduleFieldParamEidRel = 62,
                ScheduleFieldZerosLen = 8,
                ScheduleTableCellHasForgeUnits = true,
                ScheduleTableCellTrailingFfBytes = 4,
                TagBridgeLen = 16,
                ForgeBaseClassTag = 0x0264
            };
            r2022.SetClassTagMap(new Dictionary<ushort, string>
            {
                [0x025E] = "TEXT",
                [0x050B] = "LOADCLASSIFICATION",
                [0x0AB1] = "FAMILYTYPE",
                [0x0AB6] = "FIXTUREUNIT",
                [0x0AC0] = "IMAGE",
                [0x0AC4] = "INTEGER",
                [0x0ADD] = "MATERIAL",
                [0x0AE2] = "NOOFPOLES",
                [0x0B20] = "MULTILINETEXT",
                [0x0B24] = "URL",
                [0x0B32] = "YESNO"
            });

            var r2023 = new RevitVersionProfile
            {
                Year = 2023,
                Era = RevitBinaryEra.RevitLocalShared32Bit2023,
                Source = RevitProfileSource.BuiltIn,
                PartitionMagic = 0x0E4E,
                PartitionChainTag = 0x0E47,
                Is32BitElementId = true,
                SharedParamBodyMagic = 0x0B94u,
                DescriptionLenRelativeOffset = 0x49,
                ExternalUriKind = RevitExternalUriKind.RevitLocalSharedDocEid,
                ExternalIdPrefix = "revit.local.shared:",
                HasGroupForgeId = false,
                GuidToNameMarkerLen = 6,
                AfterUriElementIdOffset = 4,
                ScheduleSectionMarker = 0x0FBC,
                ScheduleFieldMarker1Rel = 12,
                ScheduleFieldFf4Rel = 22,
                ScheduleFieldMarker2Rel = 36,
                ScheduleFieldParamEidRel = 62,
                ScheduleFieldZerosLen = 8,
                ScheduleTableCellHasForgeUnits = true,
                ScheduleTableCellTrailingFfBytes = 4,
                TagBridgeLen = 16,
                ForgeBaseClassTag = 0x0295
            };
            r2023.SetClassTagMap(new Dictionary<ushort, string>
            {
                [0x028D] = "TEXT",
                [0x0545] = "LOADCLASSIFICATION",
                [0x0B06] = "FAMILYTYPE",
                [0x0B0B] = "FILL_PATTERN",
                [0x0B0C] = "FIXTUREUNIT",
                [0x0B18] = "IMAGE",
                [0x0B1C] = "INTEGER",
                [0x0B36] = "MATERIAL",
                [0x0B3B] = "NOOFPOLES",
                [0x0B7A] = "MULTILINETEXT",
                [0x0B7E] = "URL",
                [0x0B8D] = "YESNO"
            });

            var r2024 = CreateForge64Profile(
                year: 2024,
                partMagic: 0x0E7C,
                partChain: 0x0E75,
                bodyMagic: 0x0BC0u,
                schedMarker: 0x0FEC,
                forgeBase: 0x02A8,
                classTags: new Dictionary<ushort, string>
                {
                    [0x0202] = "INTEGER",
                    [0x02A0] = "TEXT",
                    [0x056D] = "LOADCLASSIFICATION",
                    [0x0B37] = "FAMILYTYPE",
                    [0x0B3C] = "FILL_PATTERN",
                    [0x0B3D] = "FIXTUREUNIT",
                    [0x0B4A] = "IMAGE",
                    [0x0B64] = "MATERIAL",
                    [0x0B69] = "NOOFPOLES",
                    [0x0BA7] = "MULTILINETEXT",
                    [0x0BAB] = "URL",
                    [0x0BBA] = "YESNO"
                });

            var r2025 = CreateForge64Profile(
                year: 2025,
                partMagic: 0x0ED9,
                partChain: 0x0ED2,
                bodyMagic: 0x0C12u,
                schedMarker: 0x104D,
                forgeBase: 0x02BC,
                classTags: new Dictionary<ushort, string>
                {
                    [0x0217] = "INTEGER",
                    [0x02B4] = "TEXT",
                    [0x058B] = "LOADCLASSIFICATION",
                    [0x0B86] = "FAMILYTYPE",
                    [0x0B8B] = "FILL_PATTERN",
                    [0x0B8C] = "FIXTUREUNIT",
                    [0x0B99] = "IMAGE",
                    [0x0BB3] = "MATERIAL",
                    [0x0BB8] = "NOOFPOLES",
                    [0x0BF9] = "MULTILINETEXT",
                    [0x0BFD] = "URL",
                    [0x0C0C] = "YESNO"
                });

            var r2026 = CreateForge64Profile(
                year: 2026,
                partMagic: 0x0F28,
                partChain: 0x0F21,
                bodyMagic: 0x0C4Fu,
                schedMarker: 0x10A1,
                forgeBase: 0x02C6,
                classTags: new Dictionary<ushort, string>
                {
                    [0x021E] = "INTEGER",
                    [0x02BE] = "TEXT",
                    [0x05A5] = "LOADCLASSIFICATION",
                    [0x0BC1] = "FAMILYTYPE",
                    [0x0BC6] = "FILL_PATTERN",
                    [0x0BC7] = "FIXTUREUNIT",
                    [0x0BD3] = "IMAGE",
                    [0x0BEF] = "MATERIAL",
                    [0x0BF4] = "NOOFPOLES",
                    [0x0C37] = "MULTILINETEXT",
                    [0x0C3B] = "URL",
                    [0x0C49] = "YESNO"
                });

            var r2027 = CreateForge64Profile(
                year: 2027,
                partMagic: 0x0F63,
                partChain: 0x0F5C,
                bodyMagic: 0x0C85u,
                schedMarker: 0x10E8,
                forgeBase: 0x02DB,
                classTags: new Dictionary<ushort, string>
                {
                    [0x022E] = "INTEGER",
                    [0x02D3] = "TEXT",
                    [0x05C2] = "LOADCLASSIFICATION",
                    [0x0BF2] = "FAMILYTYPE",
                    [0x0BF7] = "FILL_PATTERN",
                    [0x0BF8] = "FIXTUREUNIT",
                    [0x0C04] = "IMAGE",
                    [0x0C22] = "MATERIAL",
                    [0x0C27] = "NOOFPOLES",
                    [0x0C6B] = "MULTILINETEXT",
                    [0x0C70] = "URL",
                    [0x0C7E] = "YESNO"
                });

            return new Dictionary<int, RevitVersionProfile>
            {
                [2020] = r2020,
                [2021] = r2021,
                [2022] = r2022,
                [2023] = r2023,
                [2024] = r2024,
                [2025] = r2025,
                [2026] = r2026,
                [2027] = r2027
            };
        }

        private static RevitVersionProfile CreateForge64Profile(
            int year,
            ushort partMagic,
            ushort partChain,
            uint bodyMagic,
            ushort schedMarker,
            ushort forgeBase,
            Dictionary<ushort, string> classTags)
        {
            var p = new RevitVersionProfile
            {
                Year = year,
                Era = RevitBinaryEra.Forge64Bit2024Plus,
                Source = RevitProfileSource.BuiltIn,
                PartitionMagic = partMagic,
                PartitionChainTag = partChain,
                Is32BitElementId = false,
                SharedParamBodyMagic = bodyMagic,
                DescriptionLenRelativeOffset = 0x69,
                ExternalUriKind = RevitExternalUriKind.RevitLocalSharedParamGuid,
                ExternalIdPrefix = "revit.local.shared:",
                HasGroupForgeId = true,
                GuidToNameMarkerLen = 6,
                AfterUriElementIdOffset = 0,
                ScheduleSectionMarker = schedMarker,
                ScheduleFieldMarker1Rel = 16,
                ScheduleFieldFf4Rel = 26,
                ScheduleFieldMarker2Rel = 40,
                ScheduleFieldParamEidRel = 62,
                ScheduleFieldZerosLen = 12,
                ScheduleTableCellHasForgeUnits = true,
                ScheduleTableCellTrailingFfBytes = 16,
                TagBridgeLen = 12,
                ForgeBaseClassTag = forgeBase
            };
            p.SetClassTagMap(classTags);
            return p;
        }

        /// <summary>
        /// All 124 measurable UnitType enum integer codes for Revit 2020.
        /// </summary>
        private static Dictionary<uint, string> CreateR2020UnitTypeMap() =>
            new Dictionary<uint, string>
            {
                [0] = "LENGTH",
                [1] = "AREA",
                [2] = "VOLUME",
                [3] = "ANGLE",
                [4] = "NUMBER",
                [7] = "HVAC_DENSITY",
                [8] = "HVAC_ENERGY",
                [9] = "HVAC_FRICTION",
                [10] = "HVAC_POWER",
                [11] = "HVAC_POWER_DENSITY",
                [12] = "HVAC_PRESSURE",
                [13] = "HVAC_TEMPERATURE",
                [14] = "HVAC_VELOCITY",
                [15] = "HVAC_AIR_FLOW",
                [16] = "HVAC_DUCT_SIZE",
                [17] = "HVAC_CROSS_SECTION",
                [18] = "HVAC_HEAT_GAIN",
                [19] = "ELECTRICAL_CURRENT",
                [20] = "ELECTRICAL_POTENTIAL",
                [21] = "ELECTRICAL_FREQUENCY",
                [22] = "ELECTRICAL_ILLUMINANCE",
                [23] = "ELECTRICAL_LUMINOUS_FLUX",
                [24] = "ELECTRICAL_POWER",
                [25] = "HVAC_ROUGHNESS",
                [26] = "FORCE",
                [27] = "LINEAR_FORCE",
                [28] = "AREA_FORCE",
                [29] = "MOMENT",
                [34] = "ELECTRICAL_APPARENT_POWER",
                [35] = "ELECTRICAL_POWER_DENSITY",
                [36] = "PIPING_DENSITY",
                [37] = "PIPING_FLOW",
                [38] = "PIPING_FRICTION",
                [39] = "PIPING_PRESSURE",
                [40] = "PIPING_TEMPERATURE",
                [41] = "PIPING_VELOCITY",
                [42] = "PIPING_VISCOSITY",
                [43] = "PIPE_SIZE",
                [44] = "PIPING_ROUGHNESS",
                [45] = "STRESS",
                [46] = "UNIT_WEIGHT",
                [47] = "THERMAL_EXPANSION_COEFFICIENT",
                [48] = "LINEAR_MOMENT",
                [50] = "POINT_SPRING_COEFFICIENT",
                [51] = "ROTATIONAL_POINT_SPRING_COEFFICIENT",
                [52] = "LINEAR_SPRING_COEFFICIENT",
                [53] = "ROTATIONAL_LINEAR_SPRING_COEFFICIENT",
                [54] = "AREA_SPRING_COEFFICIENT",
                [55] = "PIPING_VOLUME",
                [56] = "HVAC_VISCOSITY",
                [57] = "HVAC_COEFFICIENT_OF_HEAT_TRANSFER",
                [58] = "HVAC_AIRFLOW_DENSITY",
                [59] = "SLOPE",
                [60] = "HVAC_COOLING_LOAD",
                [61] = "HVAC_COOLING_LOAD_DIVIDED_BY_AREA",
                [62] = "HVAC_COOLING_LOAD_DIVIDED_BY_VOLUME",
                [63] = "HVAC_HEATING_LOAD",
                [64] = "HVAC_HEATING_LOAD_DIVIDED_BY_AREA",
                [65] = "HVAC_HEATING_LOAD_DIVIDED_BY_VOLUME",
                [66] = "HVAC_AIRFLOW_DIVIDED_BY_VOLUME",
                [67] = "HVAC_AIRFLOW_DIVIDED_BY_COOLING_LOAD",
                [68] = "HVAC_AREA_DIVIDED_BY_COOLING_LOAD",
                [69] = "WIRE_SIZE",
                [70] = "HVAC_SLOPE",
                [71] = "PIPING_SLOPE",
                [72] = "CURRENCY",
                [73] = "ELECTRICAL_EFFICACY",
                [74] = "ELECTRICAL_WATTAGE",
                [75] = "COLOR_TEMPERATURE",
                [77] = "ELECTRICAL_LUMINOUS_INTENSITY",
                [78] = "ELECTRICAL_LUMINANCE",
                [79] = "HVAC_AREA_DIVIDED_BY_HEATING_LOAD",
                [80] = "HVAC_FACTOR",
                [81] = "ELECTRICAL_TEMPERATURE",
                [82] = "CABLETRAY_SIZE",
                [83] = "CONDUIT_SIZE",
                [84] = "REINFORCEMENT_VOLUME",
                [85] = "REINFORCEMENT_LENGTH",
                [86] = "ELECTRICAL_DEMAND_FACTOR",
                [87] = "HVAC_DUCT_INSULATION_THICKNESS",
                [88] = "HVAC_DUCT_LINING_THICKNESS",
                [89] = "PIPE_INSULATION_THICKNESS",
                [90] = "HVAC_THERMAL_RESISTANCE",
                [91] = "HVAC_THERMAL_MASS",
                [92] = "ACCELERATION",
                [93] = "BAR_DIAMETER",
                [94] = "CRACK_WIDTH",
                [95] = "DISPLACEMENT/DEFLECTION",
                [96] = "ENERGY",
                [97] = "STRUCTURAL_FREQUENCY",
                [98] = "MASS",
                [99] = "MASS_PER_UNIT_LENGTH",
                [100] = "MOMENT_OF_INERTIA",
                [101] = "SURFACE_AREA",
                [102] = "PERIOD",
                [103] = "PULSATION",
                [104] = "REINFORCEMENT_AREA",
                [105] = "REINFORCEMENT_AREA_PER_UNIT_LENGTH",
                [106] = "REINFORCEMENT_COVER",
                [107] = "REINFORCEMENT_SPACING",
                [108] = "ROTATION",
                [109] = "SECTION_AREA",
                [110] = "SECTION_DIMENSION",
                [111] = "SECTION_MODULUS",
                [112] = "SECTION_PROPERTY",
                [113] = "VELOCITY",
                [114] = "WARPING_CONSTANT",
                [115] = "WEIGHT",
                [116] = "WEIGHT_PER_UNIT_LENGTH",
                [117] = "HVAC_THERMAL_CONDUCTIVITY",
                [118] = "HVAC_SPECIFIC_HEAT",
                [119] = "HVAC_SPECIFIC_HEAT_OF_VAPORIZATION",
                [120] = "HVAC_PERMEABILITY",
                [121] = "ELECTRICAL_RESISTIVITY",
                [122] = "MASS_DENSITY",
                [123] = "MASS_PER_UNIT_AREA",
                [124] = "PIPE_DIMENSION",
                [125] = "PIPE_MASS",
                [126] = "PIPE_MASS_PER_UNIT_LENGTH",
                [127] = "HVAC_TEMPERATURE_DIFFERENCE",
                [128] = "PIPING_TEMPERATURE_DIFFERENCE",
                [129] = "ELECTRICAL_TEMPERATURE_DIFFERENCE",
                [130] = "TIMEINTERVAL",
                [131] = "SPEED"
            };
    }
}
