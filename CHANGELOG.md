# Changelog

All notable changes to **RVT Shared Parameter Swapper** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.4] - 2026-12-06

### Improved
- Relocated the parameter search bar (`TxtMappingSearch`) to its own left-aligned strip between the `Auto-Match ▾` action bar and the mapping grid, directly above the `Project Parameter` name column for immediate visibility.
- Added a prominent top-of-page **Download Latest Release** button linking directly to `releases/latest` at the top of `README.md` and `README.ru.md` (while keeping the `Quick Start` / `Releases` section intact).

## [1.0.3] - 2026-12-04

### Added
- Seamless multi-pass iterative patching within a single desktop session: each run writes copies with original filenames and batch reports into a fresh sequential `Pass_01`, `Pass_02`, ... subfolder inside the Output Folder without touching original source files or previous passes.
- Automatic post-pass rescan of patched outputs so the mapping grid immediately reflects updated parameter names/GUIDs/descriptions and clears completed selections for the next iteration.
- Subtle `★` marker with pass-history tooltip next to already-processed parameters in the mapping grid.
- Searchable Target Shared Parameter dropdown (`SearchableCandidatePicker`) in every mapping row with instant live partial-match filtering by name, group, or GUID and keyboard navigation (`Down`/`Up`/`Enter`/`Esc`).
- Prominent main parameter search bar (`Ctrl+F`, quick clear `×`, `Esc` to clear, filtered row counter) powered by `ParameterSearchMatcher` with live partial-match filtering by name and GUID (standard dashed, braced `{...}`, or compact 32-hex) across both project and target parameters.
- `IterativePassSession` state manager and `BatchRunner.AllocateNextPassDirectory` / `BatchFileInput` overload.

## [1.0.2] - 2026-12-04

### Fixed
- Recalculated enclosing `ElementEnvelope` `Adler-32` checksums for **all** modified `0x66` elements — including non-`SharedParameterElement` records (embedded families, filters, schedules, `ExtensibleStorage`) and UTF-16LE URI edits (`revit.local.shared:` and `autodesk.parameter.aec.revit.external.*`), eliminating `Post-write ElementEnvelope Adler-32 check failed` errors on complex production models.
- Added multi-chunk `0x66` element stitching (`>= 128 KB`) during patching and post-write verification.
- Preserved exact numeric namespace prefix and byte length when patching `autodesk.parameter.aec.revit.external.<id>:` URIs, and enabled dual URI scanning across Revit 2022–2027 upgraded models.
- Switched file writing to atomic `.tmp` staging with guaranteed cleanup on verification failure or cancellation so unverified output files are never left on disk.
- Scoped post-write `ElementEnvelope` `Adler-32` verification strictly to modified `0x66` chunks/groups (preserving untouched chunks and preventing false failures on pre-existing non-standard stamps).
- Populated `revit_version` and `profile_source` in `batch_report.json` even when a file fails or is skipped, and included `CombinedScheduleParamNamesUpdated` in `SecondaryCachesUpdated`.

### Improved
- Enhanced `PatchSummaryWindow` with explicit red error / amber warning banners, inline error & collision details box, `Copy Details` and `Open Report` buttons, and output filename highlighting when `_swapped` suffix is applied.
- Added overwrite confirmation prompt in `MainWindow` before replacing existing files in the output folder during repeat runs.
- Aligned `RvtParamSwapper.Cli` version to `1.0.2`.

## [1.0.1] - 2026-12-02

### Added
- Dropdown **`Auto-Match ▾`** menu (**`By Name...`** / **`By GUID...`**) on `MainWindow` for explicit separation between name/fuzzy Shared Parameter File migration and strict GUID-preserving rename & description sync workflows.
- Mode selector (`By Name`, `By GUID`, `All (GUID + Name)`), skipped-identical / blocked-type-mismatch summary counters, and GUID search inside `AutoMatchWindow`.
- Core `AutoMatchMode` enum (`All`, `ByName`, `ByGuid`), `AutoMatchResult` model, and `MappingValidator.SuggestMatchesDetailed(...)` API with deterministic skip counting.
- **Typical Scenarios** usage tables in `README.md` and `README.ru.md` covering Rename & Standardize Names, Sync Parameter Descriptions, Corporate Standard Migration, and GUID-Only Swap.

## [1.0.0] - 2026-12-02

### Added
- Full built-in support for all 8 Autodesk Revit releases from **2020 through 2027** (including pre-Forge 32-bit layouts in 2020–2021, 2022–2023 32-bit Forge layouts, and 2024–2027 64-bit Forge layouts) across `.rvt`, `.rte`, and `.rfa` files.
- Complete Shared Parameter data type catalog coverage (`DATATYPE` normalization, `StorageType` resolution, and `FAMILYTYPE` category validation).
- Built-in offline calibration workflow (`CalibrateVersionWindow`) for **Autodesk Revit 2028+** using a closed model and its source Shared Parameter File (`.txt`).
- Single-file portable WPF desktop application (`RvtParamSwapper.exe`, `.NET Framework 4.8`, `win-x64`) with embedded dependencies, custom application icon, multi-file/recursive folder drag-and-drop, and `FuzzySharp` Auto-Match preview.
- Automatic secondary cache updates for `ViewSchedule` column headings (including combined schedule parameters with strict `ElementId`-level homonym protection) and Tag Family label preview texts/RTFs, operating conservatively (fail-closed) on manual custom headers and non-standard table layouts.
- `SharedParameterElement` `DESCRIPTION` synchronization with empty-description source-of-truth behavior and opt-in preservation toggle.
- Strict pre-flight Shared Parameter Guard blocking incompatible type swaps, `2 -> 1` GUID collisions, and accidental in-place mutation, plus post-write structural and `CRCIO` ECC / `Adler-32` / `OLE2` verification.
- Developer CLI (`RvtParamSwapper.Cli`) with `inspect-params`, `validate-mapping`, `patch`, `batch`, and `sync-descriptions` subcommands.
- GitHub Actions CI and automated Release packaging workflows.
