using System;
using System.IO;
using System.Text;
using RvtParamSwapper.Core.Services;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class FopParserTests
    {
#if !NETFRAMEWORK
        static FopParserTests()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
#endif

        private static string SampleFopText() =>
            "# This is a Revit shared parameter file.\r\n" +
            "# Do not edit manually.\r\n" +
            "*META\tVERSION\tMINVERSION\r\n" +
            "META\t2\t1\r\n" +
            "*GROUP\tID\tNAME\r\n" +
            "GROUP\t1\tРазмеры и Геометрия\t\t\t\r\n" +
            "GROUP\t2\tШтамп\r\n" +
            "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\r\n" +
            "PARAM\t{11111111-AAAA-BBBB-CCCC-111111111111}\tADSK_Длина\tLENGTH\t\t1\t1\tДлина элемента\t1\t0\t\t\r\n" +
            "PARAM\t22222222-aaaa-bbbb-cccc-222222222222\tADSK_Подпись\tFAMILYTYPE\t-2000150\t2\t1\t\t0\t1\r\n" +
            "PARAM\t11111111-aaaa-bbbb-cccc-111111111111\tADSK_Дубликат\tLENGTH\t\t1\t1\t\t1\t0\r\n";

        [Theory]
        [InlineData("utf-16-le-bom")]
        [InlineData("utf-16-le-nobom")]
        [InlineData("utf-8-sig")]
        [InlineData("cp1251")]
        public void ParsesAllEncodingsWithCyrillicAndDetectsDuplicates(string encodingMode)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "RvtParamSwapperTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var fopPath = Path.Combine(tempDir, $"fop_{encodingMode}.txt");
                byte[] bytes = encodingMode switch
                {
                    "utf-16-le-bom" => new UnicodeEncoding(false, true).GetPreamble().ConcatBytes(new UnicodeEncoding(false, false).GetBytes(SampleFopText())),
                    "utf-16-le-nobom" => new UnicodeEncoding(false, false).GetBytes(SampleFopText()),
                    "utf-8-sig" => new UTF8Encoding(true).GetPreamble().ConcatBytes(new UTF8Encoding(false).GetBytes(SampleFopText())),
                    "cp1251" => Encoding.GetEncoding(1251).GetBytes(SampleFopText()),
                    _ => throw new ArgumentOutOfRangeException(nameof(encodingMode))
                };
                File.WriteAllBytes(fopPath, bytes);

                var doc = FopParser.ParseFile(fopPath);
                Assert.Equal(2, doc.Groups.Count);
                Assert.Equal("Размеры и Геометрия", doc.Groups["1"].Name);
                Assert.Equal(3, doc.Parameters.Count);
                Assert.Equal(2, doc.ByGuid.Count);

                var p1 = doc.ByGuid["11111111-aaaa-bbbb-cccc-111111111111"];
                Assert.Equal("ADSK_Длина", p1.Name);
                Assert.Equal("LENGTH", p1.DataType);
                Assert.Equal("Double", p1.StorageType);
                Assert.Equal("Размеры и Геометрия", p1.GroupName);
                Assert.Equal("Длина элемента", p1.Description);
                Assert.True(p1.Visible);
                Assert.True(p1.UserModifiable);
                Assert.False(p1.HideWhenNoValue);

                var p2 = doc.ByGuid["22222222-aaaa-bbbb-cccc-222222222222"];
                Assert.Equal("FAMILYTYPE", p2.DataType);
                Assert.Equal("-2000150", p2.DataCategory);
                Assert.Equal("ElementId", p2.StorageType);
                Assert.False(p2.UserModifiable);
                Assert.True(p2.HideWhenNoValue);

                Assert.Contains(doc.Warnings, w => w.IndexOf("Duplicate GUID", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void ParsesRealTestSpFixtureAndRejectsInvalidText()
        {
            var tempBad = Path.GetTempFileName();
            try
            {
                File.WriteAllText(tempBad, "just random text\nnot a shared parameter file\n", Encoding.UTF8);
                Assert.Throws<FopParseException>(() => FopParser.ParseFile(tempBad));
            }
            finally
            {
                File.Delete(tempBad);
            }

            if (!TestPaths.TryGetLocalFixturePath(out var fixtureFop, "fixtures", "real", "test_fop.txt"))
            {
                return;
            }

            var doc = FopParser.ParseFile(fixtureFop);
            Assert.Single(doc.Groups);
            Assert.Equal("\u0422\u0435\u0441\u0442\u043E\u0432\u044B\u0435 \u043F\u0430\u0440\u0430\u043C\u0435\u0442\u0440\u044B", doc.Groups["1"].Name);
            Assert.Equal(3, doc.Parameters.Count);

            var paramB = doc.ByGuid["22222222-aaaa-bbbb-cccc-222222222222"];
            Assert.Equal("TestParam_B", paramB.Name);
            Assert.Equal("LENGTH", paramB.DataType);

            var paramC = doc.ByGuid["33333333-aaaa-bbbb-cccc-333333333333"];
            Assert.Equal("TestParam_VeryLongName_C", paramC.Name);
        }
    }

    internal static class ByteArrayExtensions
    {
        public static byte[] ConcatBytes(this byte[] first, byte[] second)
        {
            var result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }

    internal static class TestPaths
    {
        public static string FindRepoRoot()
        {
            if (TryFindRepoRoot(out string root))
            {
                return root;
            }
            throw new DirectoryNotFoundException("Could not locate repository root from test base directory.");
        }

        public static bool TryFindRepoRoot(out string root)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "dotnet", "RvtParamSwapper.sln")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "schema")))
                {
                    root = dir.FullName;
                    return true;
                }
                dir = dir.Parent;
            }
            root = string.Empty;
            return false;
        }

        public static bool TryGetLocalFixturePath(out string path, params string[] relativeParts)
        {
            if (TryFindRepoRoot(out string root))
            {
                var parts = new string[relativeParts.Length + 1];
                parts[0] = root;
                Array.Copy(relativeParts, 0, parts, 1, relativeParts.Length);
                string candidate = Path.Combine(parts);
                if (File.Exists(candidate))
                {
                    path = candidate;
                    return true;
                }
            }
            path = string.Empty;
            return false;
        }
    }
}
