using System;
using System.Text;

namespace RvtParamSwapper.Core.Services
{
    /// <summary>
    /// Live partial-match search helper supporting parameter names, groups, statuses,
    /// and GUIDs in standard dashed, braced, or compact 32-hex formats.
    /// </summary>
    public static class ParameterSearchMatcher
    {
        public static bool Matches(
            string? query,
            string? projectName,
            string? projectGuid,
            string? projectTypeDisplay,
            string? projectGroupName,
            string? targetName,
            string? targetGuid,
            string? statusLabel)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return true;
            }

            string q = query!.Trim();
            if (ContainsIgnoreCase(projectName, q) ||
                ContainsIgnoreCase(projectGuid, q) ||
                ContainsIgnoreCase(targetName, q) ||
                ContainsIgnoreCase(targetGuid, q) ||
                ContainsIgnoreCase(projectTypeDisplay, q) ||
                ContainsIgnoreCase(projectGroupName, q) ||
                ContainsIgnoreCase(statusLabel, q))
            {
                return true;
            }

            if (TryGetCompactHexQuery(q, out string compactQuery))
            {
                return CompactContains(projectGuid, compactQuery) ||
                       CompactContains(targetGuid, compactQuery);
            }

            return false;
        }

        public static bool MatchesCandidate(
            string? query,
            string? candidateName,
            string? candidateGuid,
            string? candidateGroupName = null)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return true;
            }

            string q = query!.Trim();
            if (ContainsIgnoreCase(candidateName, q) ||
                ContainsIgnoreCase(candidateGuid, q) ||
                ContainsIgnoreCase(candidateGroupName, q))
            {
                return true;
            }

            if (TryGetCompactHexQuery(q, out string compactQuery))
            {
                return CompactContains(candidateGuid, compactQuery);
            }

            return false;
        }

        private static bool ContainsIgnoreCase(string? text, string needle) =>
            !string.IsNullOrEmpty(text) && text!.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool TryGetCompactHexQuery(string query, out string compactHex)
        {
            string cleaned = StripGuidFormatting(query);
            if (cleaned.Length < 4)
            {
                compactHex = string.Empty;
                return false;
            }

            for (int i = 0; i < cleaned.Length; i++)
            {
                if (!IsHexChar(cleaned[i]))
                {
                    compactHex = string.Empty;
                    return false;
                }
            }

            compactHex = cleaned;
            return true;
        }

        private static bool CompactContains(string? rawGuid, string compactHexQuery)
        {
            if (string.IsNullOrWhiteSpace(rawGuid))
            {
                return false;
            }

            string compactTarget = StripGuidFormatting(rawGuid!);
            return compactTarget.IndexOf(compactHexQuery, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string StripGuidFormatting(string value)
        {
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '-' || c == '{' || c == '}' || c == '(' || c == ')' || char.IsWhiteSpace(c))
                {
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool IsHexChar(char c) =>
            (c >= '0' && c <= '9') ||
            (c >= 'a' && c <= 'f') ||
            (c >= 'A' && c <= 'F');
    }
}
