using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
            checkNoFop.AddRange(Directory.GetFiles(uiDir, "*.xaml", SearchOption.AllDirectories));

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
        public void BrandingAssetsAndAppVersionAreValid()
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

            string appCsproj = File.ReadAllText(
                Path.Combine(root, "dotnet", "RvtParamSwapper.App", "RvtParamSwapper.App.csproj"),
                Encoding.UTF8);
            var verMatch = Regex.Match(appCsproj, @"<Version>([^<]+)</Version>");
            Assert.True(verMatch.Success, "Could not locate <Version> in RvtParamSwapper.App.csproj.");
            string csprojVerStr = verMatch.Groups[1].Value.Trim();
            Version csprojVer = Version.Parse(csprojVerStr);
            Assert.True(csprojVer >= new Version(1, 0, 4), $"Expected App version >= 1.0.4, got {csprojVerStr}");

            Version expectedFourPart = new Version(csprojVer.Major, csprojVer.Minor, Math.Max(0, csprojVer.Build), 0);
            var asmVerMatch = Regex.Match(appCsproj, @"<AssemblyVersion>([^<]+)</AssemblyVersion>");
            Assert.True(asmVerMatch.Success, "Could not locate <AssemblyVersion> in RvtParamSwapper.App.csproj.");
            Assert.Equal(expectedFourPart, Version.Parse(asmVerMatch.Groups[1].Value.Trim()));

            var fileVerMatch = Regex.Match(appCsproj, @"<FileVersion>([^<]+)</FileVersion>");
            Assert.True(fileVerMatch.Success, "Could not locate <FileVersion> in RvtParamSwapper.App.csproj.");
            Assert.Equal(expectedFourPart, Version.Parse(fileVerMatch.Groups[1].Value.Trim()));

            string cliCsproj = File.ReadAllText(
                Path.Combine(root, "dotnet", "RvtParamSwapper.Cli", "RvtParamSwapper.Cli.csproj"),
                Encoding.UTF8);
            var cliVerMatch = Regex.Match(cliCsproj, @"<Version>([^<]+)</Version>");
            Assert.True(cliVerMatch.Success, "Could not locate <Version> in RvtParamSwapper.Cli.csproj.");
            Assert.Equal(csprojVerStr, cliVerMatch.Groups[1].Value.Trim());

            string buildScript = File.ReadAllText(Path.Combine(root, "scripts", "build_release.ps1"), Encoding.UTF8);
            var scriptVerMatch = Regex.Match(buildScript, @"\[string\]\$Version\s*=\s*""([^""]+)""");
            Assert.True(scriptVerMatch.Success, "Could not locate default $Version in scripts/build_release.ps1.");
            Assert.Equal(csprojVerStr, scriptVerMatch.Groups[1].Value.Trim());

            string testAsmDir = Path.GetDirectoryName(typeof(PublicReleaseGuardTests).Assembly.Location) ?? string.Empty;
            string config = Directory.GetParent(testAsmDir)?.Name ?? "Release";
            string appExePath = Path.Combine(root, "dotnet", "RvtParamSwapper.App", "bin", config, "net48", "RvtParamSwapper.exe");
            if (File.Exists(appExePath))
            {
                AssemblyName exeAsm = AssemblyName.GetAssemblyName(appExePath);
                Assert.Equal(expectedFourPart, exeAsm.Version);
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(appExePath);
                Assert.Equal(expectedFourPart.ToString(), fvi.FileVersion);
                Assert.NotNull(fvi.ProductVersion);
                Assert.StartsWith(csprojVerStr, fvi.ProductVersion!, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void MainWindowSearchBarPlacementAndReadmeDownloadCtaAreValid()
        {
            string root = TestPaths.FindRepoRoot();

            string mainWindowXamlPath = Path.Combine(root, "dotnet", "RvtParamSwapper.App", "UI", "MainWindow.xaml");
            Assert.True(File.Exists(mainWindowXamlPath), $"Expected file missing: {mainWindowXamlPath}");
            string xaml = File.ReadAllText(mainWindowXamlPath, Encoding.UTF8);

            XDocument doc = XDocument.Parse(xaml);
            Assert.NotNull(doc.Root);

            int idxAutoMatch = xaml.IndexOf("x:Name=\"BtnAutoMatch\"", StringComparison.Ordinal);
            int idxSearch = xaml.IndexOf("x:Name=\"TxtMappingSearch\"", StringComparison.Ordinal);
            int idxGrid = xaml.IndexOf("x:Name=\"GridMapping\"", StringComparison.Ordinal);

            Assert.True(idxAutoMatch >= 0, "Could not locate x:Name=\"BtnAutoMatch\" in MainWindow.xaml.");
            Assert.True(idxSearch >= 0, "Could not locate x:Name=\"TxtMappingSearch\" in MainWindow.xaml.");
            Assert.True(idxGrid >= 0, "Could not locate x:Name=\"GridMapping\" in MainWindow.xaml.");
            Assert.True(
                idxAutoMatch < idxSearch && idxSearch < idxGrid,
                $"Expected TxtMappingSearch between BtnAutoMatch and GridMapping (indices: AutoMatch={idxAutoMatch}, Search={idxSearch}, Grid={idxGrid}).");

            // Also verify via parsed XML that TxtMappingSearch sits in its own Grid.Row strictly between BtnAutoMatch and GridMapping.
            XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement? gridMappingEl = doc.Descendants().FirstOrDefault(e => string.Equals((string?)e.Attribute(xNs + "Name"), "GridMapping", StringComparison.Ordinal));
            Assert.NotNull(gridMappingEl);
            XElement? block2Grid = gridMappingEl!.Parent;
            Assert.NotNull(block2Grid);

            int? GetBlock2Row(string elementName)
            {
                XElement? el = block2Grid!.Descendants().FirstOrDefault(e => string.Equals((string?)e.Attribute(xNs + "Name"), elementName, StringComparison.Ordinal));
                if (el == null) return null;
                XElement? cur = el;
                while (cur != null && cur.Parent != block2Grid)
                {
                    cur = cur.Parent;
                }
                string? rowStr = (string?)cur?.Attribute("Grid.Row");
                return int.TryParse(rowStr, out int row) ? row : (int?)null;
            }

            int? rowAutoMatch = GetBlock2Row("BtnAutoMatch");
            int? rowSearch = GetBlock2Row("TxtMappingSearch");
            int? rowGrid = GetBlock2Row("GridMapping");
            Assert.True(
                rowAutoMatch.HasValue && rowSearch.HasValue && rowGrid.HasValue &&
                rowAutoMatch.Value < rowSearch.Value && rowSearch.Value < rowGrid.Value,
                $"Expected Grid.Row ordering AutoMatch < Search < Grid, got {rowAutoMatch}, {rowSearch}, {rowGrid}.");

            const string latestReleaseUrl = "https://github.com/Roman-Prishchep/rvt-shared-param-swapper/releases/latest";
            const string releasesQuickStartLink = "[Releases](../../releases)";

            var readmeChecks = new[]
            {
                (Path: Path.Combine(root, "README.md"), FeaturesHeading: "## Key Features"),
                (Path: Path.Combine(root, "README.ru.md"), FeaturesHeading: "## \u041A\u043B\u044E\u0447\u0435\u0432\u044B\u0435 \u0432\u043E\u0437\u043C\u043E\u0436\u043D\u043E\u0441\u0442\u0438")
            };

            foreach (var item in readmeChecks)
            {
                Assert.True(File.Exists(item.Path), $"Expected README missing: {item.Path}");
                string md = File.ReadAllText(item.Path, Encoding.UTF8);

                int idxLatest = md.IndexOf(latestReleaseUrl, StringComparison.Ordinal);
                int idxFeatures = md.IndexOf(item.FeaturesHeading, StringComparison.Ordinal);
                int idxQuickStartReleases = md.IndexOf(releasesQuickStartLink, StringComparison.Ordinal);

                Assert.True(idxLatest >= 0, $"{Path.GetFileName(item.Path)} is missing top download CTA link '{latestReleaseUrl}'.");
                Assert.True(idxFeatures > 0, $"{Path.GetFileName(item.Path)} is missing heading '{item.FeaturesHeading}'.");
                Assert.True(
                    idxLatest < idxFeatures,
                    $"{Path.GetFileName(item.Path)} must place '{latestReleaseUrl}' above '{item.FeaturesHeading}'.");
                Assert.True(
                    idxQuickStartReleases > idxFeatures,
                    $"{Path.GetFileName(item.Path)} must keep '{releasesQuickStartLink}' intact below '{item.FeaturesHeading}'.");
            }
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
