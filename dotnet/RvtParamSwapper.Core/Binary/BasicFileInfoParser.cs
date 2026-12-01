using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class BasicFileInfoData
    {
        public string RawText { get; set; } = string.Empty;
        public string? RevitVersion { get; set; }
        public bool? IsWorkshared { get; set; }
        public string? WorksharingStatus { get; set; }
        public string? CentralPath { get; set; }
    }

    /// <summary>
    /// Parses Autodesk Revit BasicFileInfo OLE2 stream supporting both even and odd UTF-16LE alignments.
    /// </summary>
    public static class BasicFileInfoParser
    {
        private static readonly Regex FormatVersionRegex = new Regex(
            @"(?:Format:\s*(?:Autodesk\s*Revit\s*)?|Revit\s+)(\d{4})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BuildVersionRegex = new Regex(
            @"Build:\s*(\d{4})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex WorksharingRegex = new Regex(
            @"Worksharing:\s*([^\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex IsWorksharedRegex = new Regex(
            @"IsWorkshared:\s*(true|false)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CentralPathRegex = new Regex(
            @"(?:Central(?:\s*Model)?\s*Path|CentralPath):\s*([^\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static BasicFileInfoData Parse(byte[] rawBytes)
        {
            if (rawBytes == null) throw new ArgumentNullException(nameof(rawBytes));

            string evenText = CleanUtf16LeText(rawBytes, 0);
            string oddText = rawBytes.Length > 1 ? CleanUtf16LeText(rawBytes, 1) : string.Empty;

            var (revEven, wsEven, wsRawEven, cpEven) = ExtractFields(evenText);
            var (revOdd, wsOdd, wsRawOdd, cpOdd) = ExtractFields(oddText);

            string? revitVersion = revEven ?? revOdd;
            bool? isWorkshared = wsEven ?? wsOdd;
            string? wsStatus = wsRawEven ?? wsRawOdd;
            string? centralPath = cpEven ?? cpOdd;

            string cleanText = (!string.IsNullOrEmpty(oddText) &&
                                (revEven == null || wsEven == null) &&
                                (revOdd != null || wsOdd != null))
                ? oddText
                : evenText;

            return new BasicFileInfoData
            {
                RawText = cleanText,
                RevitVersion = revitVersion,
                IsWorkshared = isWorkshared,
                WorksharingStatus = wsStatus,
                CentralPath = centralPath
            };
        }

        private static string CleanUtf16LeText(byte[] rawBytes, int offset)
        {
            int usableLen = ((rawBytes.Length - offset) / 2) * 2;
            if (usableLen <= 0)
            {
                return string.Empty;
            }

            string decoded = Encoding.Unicode.GetString(rawBytes, offset, usableLen);
            var lines = decoded.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            var result = new List<string>();
            var sb = new StringBuilder();

            for (int i = 0; i < lines.Length; i++)
            {
                sb.Clear();
                string line = lines[i];
                for (int c = 0; c < line.Length; c++)
                {
                    char ch = line[c];
                    if (ch == '\t' || ch == ' ' || (!char.IsControl(ch) && ch != '\uFFFD'))
                    {
                        sb.Append(ch);
                    }
                }
                string cleaned = sb.ToString().Trim();
                if (cleaned.Length > 0)
                {
                    result.Add(cleaned);
                }
            }

            return string.Join("\n", result);
        }

        private static (string? Version, bool? IsWorkshared, string? WsStatus, string? CentralPath) ExtractFields(string text)
        {
            string? revitVersion = null;
            var vm = FormatVersionRegex.Match(text);
            if (vm.Success)
            {
                revitVersion = vm.Groups[1].Value;
            }
            else
            {
                var bm = BuildVersionRegex.Match(text);
                if (bm.Success)
                {
                    revitVersion = bm.Groups[1].Value;
                }
            }

            bool? isWorkshared = null;
            string? wsRaw = null;
            var wm = WorksharingRegex.Match(text);
            if (wm.Success)
            {
                wsRaw = wm.Groups[1].Value.Trim();
                string val = wsRaw.ToLowerInvariant();
                if (val.Contains("notenabled") ||
                    val.Contains("not enabled") ||
                    val.Contains("disabled") ||
                    val.Contains("false") ||
                    val.Contains("none"))
                {
                    isWorkshared = false;
                }
                else if (val.Contains("enabled") ||
                         val.Contains("central") ||
                         val.Contains("local") ||
                         val.Contains("true"))
                {
                    isWorkshared = true;
                }
            }
            else
            {
                var iwm = IsWorksharedRegex.Match(text);
                if (iwm.Success)
                {
                    wsRaw = iwm.Groups[1].Value.Trim();
                    isWorkshared = string.Equals(wsRaw, "true", StringComparison.OrdinalIgnoreCase);
                }
            }

            string? centralPath = null;
            var cm = CentralPathRegex.Match(text);
            if (cm.Success)
            {
                string cp = cm.Groups[1].Value.Trim();
                if (cp.Length > 0)
                {
                    centralPath = cp;
                }
            }

            return (revitVersion, isWorkshared, wsRaw, centralPath);
        }
    }
}
