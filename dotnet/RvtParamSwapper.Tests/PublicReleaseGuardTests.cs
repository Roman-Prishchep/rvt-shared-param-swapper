using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RvtParamSwapper.App.Services;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class PublicReleaseGuardTests
    {
        private static readonly string[] TextExtensions =
        {
            ".cs", ".csproj", ".sln", ".xaml", ".json", ".md", ".ps1", ".yml", ".yaml", ".txt"
        };

        private static string[] BuildBannedLiteralMarkers() => new[]
        {
            "UZ" + "_\u0424\u041E\u041F",
            "\u0413\u041F" + "_\u0424\u041E\u041F",
            "GP_" + "01_",
            "XXX_" + "UZ",
            "-\u041E\u041F\u0421_",
            "real_" + "project",
            "ops_" + "matrix",
            "all_types_" + "fixtures",
            "AllTypes_" + "Master",
            "AllTypes_" + "20",
            "\u041C\u043E\u0439 " + "\u0434\u0438\u0441\u043A",
            "Wibe " + "projects",
            "C:\\" + "Users\\",
            "file:" + "///",
            "RD_" + "FINDINGS",
            "OJRmoqs" + "Vh8",
            "Donate" + "Window",
            "Boo" + "sty",
            "Buy Me " + "a Coffee",
            "TRC-" + "20",
            "RevitAllTypes" + "Seeder",
            "Revit" + "Plugin",
            "archi" + "sad",
            "gen" + "pro"
        };

        [Fact]
        public void PublicSourcesHaveZeroPrivateLeaks()
        {
            string root = TestPaths.FindRepoRoot();
            string[] markers = BuildBannedLiteralMarkers();
            var tributeWordRegex = new Regex(@"\bTri" + @"bute\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var driveGPathRegex = new Regex(@"(?<![A-Za-z])G:[\\/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var violations = new List<string>();
            foreach (string file in EnumeratePublicTextFiles(root))
            {
                if (string.Equals(Path.GetFileName(file), "PublicReleaseGuardTests.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string text = File.ReadAllText(file, Encoding.UTF8);
                foreach (string marker in markers)
                {
                    if (text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        violations.Add($"{MakeRel(root, file)} contains forbidden marker '{marker}'.");
                    }
                }

                if (driveGPathRegex.IsMatch(text))
                {
                    violations.Add($"{MakeRel(root, file)} contains forbidden local drive path (G:).");
                }

                if (tributeWordRegex.IsMatch(text))
                {
                    violations.Add($"{MakeRel(root, file)} contains forbidden standalone marker 'Tri" + "bute'.");
                }
            }

            Assert.True(violations.Count == 0, "Leak scan failed:\n" + string.Join("\n", violations));
        }

        [Fact]
        public void EnglishUserSurfacesHaveZeroFopAndZeroCyrillic()
        {
            string root = TestPaths.FindRepoRoot();
            var fopWordRegex = new Regex(@"\bFOP\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var cyrFopRegex = new Regex("\u0424\u041E\u041F", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var cyrillicRegex = new Regex(@"[\u0400-\u04FF]");

            var checkNoFop = new List<string>
            {
                Path.Combine(root, "README.md"),
                Path.Combine(root, "CHANGELOG.md"),
                Path.Combine(root, "schema", "mapping.schema.json")
            };
            string uiDir = Path.Combine(root, "dotnet", "RvtParamSwapper.App", "UI");
            checkNoFop.AddRange(Directory.GetFiles(uiDir, "*.xaml"));

            var violations = new List<string>();
            foreach (string path in checkNoFop)
            {
                Assert.True(File.Exists(path), $"Expected file missing: {path}");
                string content = File.ReadAllText(path, Encoding.UTF8);

                if (fopWordRegex.IsMatch(content) || cyrFopRegex.IsMatch(content))
                {
                    violations.Add($"{MakeRel(root, path)} contains forbidden 'FOP' terminology.");
                }

                if (string.Equals(Path.GetFileName(path), "README.md", StringComparison.OrdinalIgnoreCase))
                {
                    string scrubbed = content.Replace("[\u0420\u0443\u0441\u0441\u043A\u0438\u0439](README.ru.md)", string.Empty);
                    if (cyrillicRegex.IsMatch(scrubbed))
                    {
                        violations.Add("README.md contains unexpected Cyrillic text.");
                    }
                }
                else if (string.Equals(Path.GetFileName(path), "CHANGELOG.md", StringComparison.OrdinalIgnoreCase) ||
                         path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                {
                    if (cyrillicRegex.IsMatch(content))
                    {
                        violations.Add($"{MakeRel(root, path)} contains unexpected Cyrillic text.");
                    }
                }
            }

            // Also verify the English README.txt template inside scripts/build_release.ps1 has 0 FOP & 0 Cyrillic
            string buildScript = File.ReadAllText(Path.Combine(root, "scripts", "build_release.ps1"), Encoding.UTF8);
            int enStart = buildScript.IndexOf("$readmeContent = @\"", StringComparison.Ordinal);
            int ruStart = buildScript.IndexOf("$readmeRuContent = @\"", StringComparison.Ordinal);
            Assert.True(enStart >= 0 && ruStart > enStart);
            string enBlock = buildScript.Substring(enStart, ruStart - enStart);
            if (fopWordRegex.IsMatch(enBlock) || cyrFopRegex.IsMatch(enBlock) || cyrillicRegex.IsMatch(enBlock))
            {
                violations.Add("scripts/build_release.ps1 English README.txt block contains FOP or Cyrillic.");
            }

            Assert.True(violations.Count == 0, string.Join("\n", violations));
        }

        [Fact]
        public void BrandingAssetsAndAppVersionAreValidForV100()
        {
            string root = TestPaths.FindRepoRoot();

            string logoSvg = Path.Combine(root, "assets", "logo.svg");
            Assert.True(File.Exists(logoSvg), "assets/logo.svg is missing.");
            string svgText = File.ReadAllText(logoSvg, Encoding.UTF8);
            Assert.Contains("<svg", svgText, StringComparison.OrdinalIgnoreCase);

            string icoPath = Path.Combine(root, "dotnet", "RvtParamSwapper.App", "Assets", "app.ico");
            Assert.True(File.Exists(icoPath), "app.ico is missing.");
            byte[] raw = File.ReadAllBytes(icoPath);
            Assert.True(raw.Length > 20480, $"app.ico unexpectedly small: {raw.Length} bytes");

            ushort reserved = BitConverter.ToUInt16(raw, 0);
            ushort type = BitConverter.ToUInt16(raw, 2);
            ushort count = BitConverter.ToUInt16(raw, 4);
            Assert.Equal((ushort)0, reserved);
            Assert.Equal((ushort)1, type);
            Assert.Equal((ushort)7, count);

            var sizes = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                int off = 6 + i * 16;
                int w = raw[off] == 0 ? 256 : raw[off];
                int h = raw[off + 1] == 0 ? 256 : raw[off + 1];
                Assert.Equal(w, h);
                sizes.Add(w);
            }
            Assert.Equal(new[] { 16, 24, 32, 48, 64, 128, 256 }, sizes.OrderBy(x => x).ToArray());

            Assembly appAsm = typeof(AppLinks).Assembly;
            Assert.Equal(new Version(1, 0, 0, 0), appAsm.GetName().Version);
            var infoAttr = appAsm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            Assert.NotNull(infoAttr);
            Assert.StartsWith("1.0.0", infoAttr!.InformationalVersion, StringComparison.Ordinal);
        }

        private static IEnumerable<string> EnumeratePublicTextFiles(string root)
        {
            var topDirs = new[] { "dotnet", "scripts", "schema", ".github" };
            foreach (string top in topDirs)
            {
                string dir = Path.Combine(root, top);
                if (!Directory.Exists(dir)) continue;

                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (file.IndexOf($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        file.IndexOf($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }
                    string ext = Path.GetExtension(file);
                    if (TextExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        yield return file;
                    }
                }
            }

            foreach (string rootFile in new[] { "README.md", "README.ru.md", "CHANGELOG.md", ".gitignore", "LICENSE" })
            {
                string p = Path.Combine(root, rootFile);
                if (File.Exists(p)) yield return p;
            }
        }

        private static string MakeRel(string root, string full) =>
            full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : full;
    }
}
