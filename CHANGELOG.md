# Changelog

All notable changes to **RVT Shared Parameter Swapper** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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
