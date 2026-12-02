using System.Collections.Generic;
using System.Linq;
using RvtParamSwapper.Core.Models;
using RvtParamSwapper.Core.Services;
using Xunit;

namespace RvtParamSwapper.Tests
{
    public sealed class MappingValidatorTests
    {
        private static ProjectSharedParameter MakeProjectParam(
            string guid,
            string name,
            string fopDataType,
            string storageType,
            string dataCategory = "",
            long elementId = 100,
            string description = "") => new ProjectSharedParameter
            {
                ElementId = elementId,
                Guid = guid,
                Name = name,
                FopDataType = fopDataType,
                StorageType = storageType,
                DataCategory = dataCategory,
                Description = description
            };

        private static FopParameter MakeFopParam(
            string guid,
            string name,
            string dataType,
            string dataCategory = "",
            string description = "") => new FopParameter
            {
                Guid = guid,
                Name = name,
                DataType = dataType,
                DataCategory = dataCategory,
                StorageType = FopDataTypeCatalog.ResolveFopStorageType(dataType),
                Description = description
            };

        [Theory]
        [InlineData("NUMBER", "Double", "INTEGER")]
        [InlineData("INTEGER", "Integer", "CURRENCY")]
        [InlineData("TEXT", "String", "LENGTH")]
        [InlineData("LENGTH", "Double", "NUMBER")]
        public void BlocksIncompatibleDataTypesAndStorageTypes(
            string projType,
            string projStorage,
            string fopType)
        {
            var proj = MakeProjectParam("11111111-aaaa-bbbb-cccc-111111111111", "GP_Test", projType, projStorage);
            var fop = MakeFopParam("aaaaaaaa-1111-1111-1111-111111111111", "UZ_Test", fopType);

            bool ok = MappingValidator.IsTypeCompatible(proj, fop, out var reason);
            Assert.False(ok);
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }

        [Fact]
        public void BlocksMismatchedFamilyTypeCategory()
        {
            var proj = MakeProjectParam("11111111-aaaa-bbbb-cccc-111111111111", "GP_Fam", "FAMILYTYPE", "ElementId", "-2000150");
            var fopSame = MakeFopParam("aaaaaaaa-1111-1111-1111-111111111111", "UZ_FamOk", "FAMILYTYPE", "-2000150");
            var fopDiff = MakeFopParam("bbbbbbbb-1111-1111-1111-111111111111", "UZ_FamBad", "FAMILYTYPE", "-2000011");

            Assert.True(MappingValidator.IsTypeCompatible(proj, fopSame, out _));
            Assert.False(MappingValidator.IsTypeCompatible(proj, fopDiff, out _));
        }

        [Fact]
        public void BlocksTwoProjectParamsMappedToOneFopParam()
        {
            const string g1 = "11111111-aaaa-bbbb-cccc-111111111111";
            const string g2 = "22222222-aaaa-bbbb-cccc-222222222222";
            const string gTarget = "aaaaaaaa-aaaa-bbbb-cccc-111111111111";

            var p1 = MakeProjectParam(g1, "GP_Len1", "LENGTH", "Double", elementId: 101);
            var p2 = MakeProjectParam(g2, "GP_Len2", "LENGTH", "Double", elementId: 102);
            var target = MakeFopParam(gTarget, "UZ_Len", "LENGTH");

            var projectByGuid = new Dictionary<string, ProjectSharedParameter>
            {
                [g1] = p1,
                [g2] = p2
            };
            var assigned = new Dictionary<string, string>
            {
                [gTarget] = g1
            };

            var candForP2 = MappingValidator.EvaluateCandidate(p2, target, projectByGuid, assigned);
            Assert.False(candForP2.IsSelectable);
            Assert.Contains("Already assigned to GP_Len1", candForP2.DisplayText);

            var usageCounts = new Dictionary<string, int> { [gTarget] = 2 };
            var evalP2 = MappingValidator.EvaluateAssignment(p2, target, projectByGuid, usageCounts);
            Assert.True(evalP2.HasError);
            Assert.False(evalP2.IsExportable);
        }

        [Fact]
        public void BlocksGuidOccupiedByOtherParamButAllowsOwnGuidRenameOnly()
        {
            const string g1 = "11111111-aaaa-bbbb-cccc-111111111111";
            const string g2 = "22222222-aaaa-bbbb-cccc-222222222222";

            var p1 = MakeProjectParam(g1, "Param_One", "LENGTH", "Double", elementId: 201);
            var p2 = MakeProjectParam(g2, "TestParam_B", "LENGTH", "Double", elementId: 202);
            var projectByGuid = new Dictionary<string, ProjectSharedParameter>
            {
                [g1] = p1,
                [g2] = p2
            };

            // Selecting p1's GUID for p2 must be blocked
            var fop1 = MakeFopParam(g1, "Param_One", "LENGTH");
            var candCollision = MappingValidator.EvaluateCandidate(p2, fop1, projectByGuid);
            Assert.False(candCollision.IsSelectable);
            Assert.Contains("Occupied by another project param: Param_One", candCollision.DisplayText);

            // Selecting p2's own GUID with a different (longer) name must be ALLOWED (Scenario 2: Rename-only)
            var fopRenameLong = MakeFopParam(g2, "TestParam_VeryLongName_C", "LENGTH");
            var candOwn = MappingValidator.EvaluateCandidate(p2, fopRenameLong, projectByGuid);
            Assert.True(candOwn.IsSelectable);
            Assert.Contains("[Rename by GUID]", candOwn.DisplayText);

            var evalRename = MappingValidator.EvaluateAssignment(p2, fopRenameLong, projectByGuid);
            Assert.Equal(MappingScenario.RenameOnly, evalRename.Scenario);
            Assert.True(evalRename.PatchName);
            Assert.True(evalRename.IsExportable);

            // Selecting p2's own GUID with identical name -> AlreadyMatchesFop (non-exportable, not an error)
            var fopSame = MakeFopParam(g2, "TestParam_B", "LENGTH");
            var evalMatch = MappingValidator.EvaluateAssignment(p2, fopSame, projectByGuid);
            Assert.Equal(MappingScenario.AlreadyMatchesFop, evalMatch.Scenario);
            Assert.False(evalMatch.IsExportable);
            Assert.False(evalMatch.HasError);
        }

        [Fact]
        public void SuggestMatchesHandlesPrefixAndGroupChangeAndFuzzySimilarity()
        {
            const string gRename = "11111111-1111-1111-1111-111111111111";
            const string gExact = "22222222-2222-2222-2222-222222222222";
            const string gPrefixGroup = "33333333-3333-3333-3333-333333333333";
            const string gFuzzy = "44444444-4444-4444-4444-444444444444";
            const string gBadType = "55555555-5555-5555-5555-555555555555";

            const string fExact = "aaaaaaaa-2222-2222-2222-222222222222";
            const string fPrefixGroup = "bbbbbbbb-3333-3333-3333-333333333333";
            const string fFuzzy = "cccccccc-4444-4444-4444-444444444444";
            const string fBadInt = "dddddddd-5555-5555-5555-555555555555";

            var projectParams = new List<ProjectSharedParameter>
            {
                MakeProjectParam(gRename, "OldName", "LENGTH", "Double", elementId: 1),
                MakeProjectParam(gExact, "ADSK_Thickness", "LENGTH", "Double", elementId: 2),
                MakeProjectParam(gPrefixGroup, "ORG_01_Floor", "TEXT", "String", elementId: 3),
                MakeProjectParam(gFuzzy, "ORG_02_Room_Height", "LENGTH", "Double", elementId: 4),
                MakeProjectParam(gBadType, "ORG_Code", "NUMBER", "Double", elementId: 5)
            };

            var fopDoc = new FopDocument();
            fopDoc.Parameters.Add(MakeFopParam(gRename, "RenamedViaGuid_Long", "LENGTH"));
            fopDoc.Parameters.Add(MakeFopParam(fExact, "ADSK_Thickness", "LENGTH"));
            fopDoc.Parameters.Add(MakeFopParam(fPrefixGroup, "STD_08_Floor", "TEXT"));
            fopDoc.Parameters.Add(MakeFopParam(fFuzzy, "STD_09_Room Height", "LENGTH"));
            fopDoc.Parameters.Add(MakeFopParam(fBadInt, "STD_Code", "INTEGER"));
            foreach (var fp in fopDoc.Parameters)
            {
                fopDoc.ByGuid[fp.Guid] = fp;
            }

            var suggestions = MappingValidator.SuggestMatches(projectParams, fopDoc, minFuzzyScore: 55);

            var sRename = suggestions.Single(s => s.ProjectParam.Guid == gRename);
            Assert.Equal(AutoMatchKind.GuidMatch, sRename.MatchKind);
            Assert.Equal(100, sRename.Score);
            Assert.True(sRename.IsRecommendedChecked);

            var sExact = suggestions.Single(s => s.ProjectParam.Guid == gExact);
            Assert.Equal(fExact, sExact.TargetFop.Guid);
            Assert.Equal(AutoMatchKind.ExactName, sExact.MatchKind);
            Assert.Equal(100, sExact.Score);
            Assert.True(sExact.IsRecommendedChecked);

            // ORG_01_Floor -> STD_08_Floor matches with 95% Core Match even when both prefix and group digits changed!
            var sPrefixGroup = suggestions.Single(s => s.ProjectParam.Guid == gPrefixGroup);
            Assert.Equal(fPrefixGroup, sPrefixGroup.TargetFop.Guid);
            Assert.Equal(AutoMatchKind.NormalizedCoreMatch, sPrefixGroup.MatchKind);
            Assert.Equal(95, sPrefixGroup.Score);
            Assert.True(sPrefixGroup.IsRecommendedChecked);

            // Fuzzy match handles separator/wording variation
            var sFuzzy = suggestions.Single(s => s.ProjectParam.Guid == gFuzzy);
            Assert.Equal(fFuzzy, sFuzzy.TargetFop.Guid);
            Assert.True(sFuzzy.Score >= 85);

            // Incompatible NUMBER -> INTEGER must never appear
            Assert.DoesNotContain(suggestions, s => s.ProjectParam.Guid == gBadType);
        }

        [Fact]
        public void SuggestMatchesSkipsAlreadyAssignedRowsAndPenalizesInstanceTypeMismatch()
        {
            const string gAlready = "11111111-1111-1111-1111-111111111111";
            const string gPending = "22222222-2222-2222-2222-222222222222";
            const string fAlreadyClaimed = "aaaaaaaa-1111-1111-1111-111111111111";
            const string fType = "bbbbbbbb-2222-2222-2222-222222222222";
            const string fInst = "cccccccc-2222-2222-2222-222222222222";

            var projectParams = new List<ProjectSharedParameter>
            {
                MakeProjectParam(gAlready, "ORG_01_Floor", "TEXT", "String", elementId: 1),
                MakeProjectParam(gPending, "ORG_02_Work_Code_Inst", "TEXT", "String", elementId: 2)
            };

            var fopDoc = new FopDocument();
            fopDoc.Parameters.Add(MakeFopParam(fAlreadyClaimed, "STD_08_Floor", "TEXT"));
            fopDoc.Parameters.Add(MakeFopParam(fType, "STD_08_Work_Code_Type", "TEXT"));
            fopDoc.Parameters.Add(MakeFopParam(fInst, "STD_08_Work_Code_Inst", "TEXT"));
            foreach (var fp in fopDoc.Parameters)
            {
                fopDoc.ByGuid[fp.Guid] = fp;
            }

            var suggestions = MappingValidator.SuggestMatches(
                projectParams,
                fopDoc,
                alreadyAssignedProjectGuids: new[] { gAlready },
                alreadyClaimedFopGuids: new[] { fAlreadyClaimed });

            Assert.Single(suggestions);
            Assert.Equal(gPending, suggestions[0].ProjectParam.Guid);
            Assert.Equal(fInst, suggestions[0].TargetFop.Guid);
            Assert.Equal(95, suggestions[0].Score);
        }

        [Fact]
        public void SuggestMatchesDetailedByGuidMatchesOnlySameGuidAndSkipsIdentical()
        {
            const string gRename = "11111111-1111-1111-1111-111111111111";
            const string gDescDiff = "22222222-2222-2222-2222-222222222222";
            const string gIdentical = "33333333-3333-3333-3333-333333333333";
            const string gEmptyDescInFop = "44444444-4444-4444-4444-444444444444";
            const string gTypeMismatch = "55555555-5555-5555-5555-555555555555";
            const string gSameNameOtherGuidProj = "66666666-6666-6666-6666-666666666666";
            const string gSameNameOtherGuidFop = "77777777-7777-7777-7777-777777777777";

            var projectParams = new List<ProjectSharedParameter>
            {
                MakeProjectParam(gRename, "OldTypo_Name", "TEXT", "String", elementId: 1, description: "Desc 1"),
                MakeProjectParam(gDescDiff, "Param_DescSync", "TEXT", "String", elementId: 2, description: "Old tooltip"),
                MakeProjectParam(gIdentical, "Param_UpToDate", "TEXT", "String", elementId: 3, description: "Same tooltip"),
                MakeProjectParam(gEmptyDescInFop, "Param_EmptyFopDesc", "TEXT", "String", elementId: 4, description: "Model tooltip"),
                MakeProjectParam(gTypeMismatch, "Param_TypeConflict", "TEXT", "String", elementId: 5),
                MakeProjectParam(gSameNameOtherGuidProj, "ExactHomonym_NoGuidMatch", "TEXT", "String", elementId: 6)
            };

            var fopDoc = new FopDocument();
            fopDoc.Parameters.Add(MakeFopParam(gRename, "Fixed_Name", "TEXT", description: "Desc 1"));
            fopDoc.Parameters.Add(MakeFopParam(gDescDiff, "Param_DescSync", "TEXT", description: "New tooltip"));
            fopDoc.Parameters.Add(MakeFopParam(gIdentical, "Param_UpToDate", "TEXT", description: "Same tooltip"));
            fopDoc.Parameters.Add(MakeFopParam(gEmptyDescInFop, "Param_EmptyFopDesc", "TEXT", description: ""));
            fopDoc.Parameters.Add(MakeFopParam(gTypeMismatch, "Param_TypeConflict", "LENGTH"));
            fopDoc.Parameters.Add(MakeFopParam(gSameNameOtherGuidFop, "ExactHomonym_NoGuidMatch", "TEXT"));
            foreach (var fp in fopDoc.Parameters)
            {
                fopDoc.ByGuid[fp.Guid] = fp;
            }

            // Case A: overwriteEmptyDescriptions = true (UI default)
            var resOverwrite = MappingValidator.SuggestMatchesDetailed(
                projectParams,
                fopDoc,
                updateDescriptions: true,
                overwriteEmptyDescriptions: true,
                mode: AutoMatchMode.ByGuid);

            Assert.Equal(3, resOverwrite.Suggestions.Count);
            Assert.Equal(1, resOverwrite.SkippedAlreadyMatchingCount);
            Assert.Equal(1, resOverwrite.SkippedTypeMismatchCount);

            var s1 = resOverwrite.Suggestions.Single(s => s.ProjectParam.Guid == gRename);
            Assert.Equal(AutoMatchKind.GuidMatch, s1.MatchKind);
            Assert.Equal(100, s1.Score);
            Assert.Equal("Rename Only", s1.ScenarioLabel);

            var s2 = resOverwrite.Suggestions.Single(s => s.ProjectParam.Guid == gDescDiff);
            Assert.Equal(AutoMatchKind.GuidMatch, s2.MatchKind);
            Assert.Equal("Update Description", s2.ScenarioLabel);

            var s4 = resOverwrite.Suggestions.Single(s => s.ProjectParam.Guid == gEmptyDescInFop);
            Assert.Equal(AutoMatchKind.GuidMatch, s4.MatchKind);
            Assert.Equal("Update Description", s4.ScenarioLabel);

            Assert.DoesNotContain(resOverwrite.Suggestions, s => s.ProjectParam.Guid == gIdentical);
            Assert.DoesNotContain(resOverwrite.Suggestions, s => s.ProjectParam.Guid == gTypeMismatch);
            Assert.DoesNotContain(resOverwrite.Suggestions, s => s.ProjectParam.Guid == gSameNameOtherGuidProj);

            // Case B: overwriteEmptyDescriptions = false (preserve existing description when FOP is empty)
            var resKeep = MappingValidator.SuggestMatchesDetailed(
                projectParams,
                fopDoc,
                updateDescriptions: true,
                overwriteEmptyDescriptions: false,
                mode: AutoMatchMode.ByGuid);

            Assert.Equal(2, resKeep.Suggestions.Count);
            Assert.Equal(2, resKeep.SkippedAlreadyMatchingCount);
            Assert.Equal(1, resKeep.SkippedTypeMismatchCount);
            Assert.DoesNotContain(resKeep.Suggestions, s => s.ProjectParam.Guid == gEmptyDescInFop);
        }

        [Fact]
        public void SuggestMatchesDetailedByNameExcludesGuidOnlyMatchesAndSkipsAlreadyMatching()
        {
            const string gGuidOnly = "11111111-aaaa-1111-1111-111111111111";
            const string gSwapProj = "22222222-aaaa-2222-2222-222222222222";
            const string gSwapFop = "bbbbbbbb-2222-2222-2222-222222222222";
            const string gAlready = "33333333-aaaa-3333-3333-333333333333";

            var projectParams = new List<ProjectSharedParameter>
            {
                MakeProjectParam(gGuidOnly, "OldTypo_X", "TEXT", "String", elementId: 1),
                MakeProjectParam(gSwapProj, "Corp_Width", "LENGTH", "Double", elementId: 2),
                MakeProjectParam(gAlready, "Corp_ExactSame", "TEXT", "String", elementId: 3, description: "Identical")
            };

            var fopDoc = new FopDocument();
            fopDoc.Parameters.Add(MakeFopParam(gGuidOnly, "CompletelyDifferentName_Y", "TEXT"));
            fopDoc.Parameters.Add(MakeFopParam(gSwapFop, "Corp_Width", "LENGTH"));
            fopDoc.Parameters.Add(MakeFopParam(gAlready, "Corp_ExactSame", "TEXT", description: "Identical"));
            foreach (var fp in fopDoc.Parameters)
            {
                fopDoc.ByGuid[fp.Guid] = fp;
            }

            var res = MappingValidator.SuggestMatchesDetailed(
                projectParams,
                fopDoc,
                minFuzzyScore: 55,
                updateDescriptions: true,
                overwriteEmptyDescriptions: true,
                mode: AutoMatchMode.ByName);

            Assert.Single(res.Suggestions);
            Assert.Equal(1, res.SkippedAlreadyMatchingCount);
            Assert.Equal(0, res.SkippedTypeMismatchCount);

            var match = res.Suggestions[0];
            Assert.Equal(gSwapProj, match.ProjectParam.Guid);
            Assert.Equal(gSwapFop, match.TargetFop.Guid);
            Assert.Equal(AutoMatchKind.ExactName, match.MatchKind);
            Assert.Equal("GUID Swap", match.ScenarioLabel);

            Assert.DoesNotContain(res.Suggestions, s => s.ProjectParam.Guid == gGuidOnly);
            Assert.DoesNotContain(res.Suggestions, s => s.ProjectParam.Guid == gAlready);
        }
    }
}
