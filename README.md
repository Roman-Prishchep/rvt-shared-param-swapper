**English** | [Русский](README.ru.md)

<p align="center">
  <img src="assets/logo.svg" alt="RVT Shared Parameter Swapper" width="96" />
</p>

# RVT Shared Parameter Swapper (`RvtParamSwapper.exe`)

<p align="center">
  <a href="https://github.com/Roman-Prishchep/rvt-shared-param-swapper/releases/latest">
    <img src="https://img.shields.io/badge/Download_Latest_Release-Windows_x64_(Portable_EXE)-2ea44f?style=for-the-badge&logo=windows&logoColor=white" alt="Download Latest Release (Windows x64 Portable EXE)" />
  </a>
  <br />
  <sub>Free &amp; Open Source (MIT) &bull; Revit 2020&ndash;2027 &bull; No Install Required &bull; <a href="https://github.com/Roman-Prishchep/rvt-shared-param-swapper/releases">All Releases</a></sub>
</p>

Standalone, zero-install Windows desktop tool for batch-replacing **Shared Parameters** (GUID, Name, and `DESCRIPTION` tooltips) directly inside closed Autodesk Revit files (`.rvt`, `.rte`, `.rfa`) across **Autodesk Revit 2020–2027** (plus built-in offline calibration for **Revit 2028+**) — **without launching Revit**, without Revit plugins, without Python, and without `.NET 8` runtime dependencies.

> **Supported versions:** Autodesk Revit 2020–2027 (all 8 versions built-in, full Shared Parameter data type coverage) + built-in offline calibration for Revit 2028+. Revit 2019 and earlier are not supported.

> **Safety First:** Original files are **never** modified in place. Every operation writes patched copies to a separate output folder, followed by post-write structural verification.

---

## Key Features

- **Single-File Portable (`RvtParamSwapper.exe`):** All managed dependencies are embedded inside a single `.NET Framework 4.8` (`win-x64`) executable. Runs out-of-the-box on Windows 10/11.
- **No Revit Required (Revit 2020–2027 + 2028+ Calibration):** Reads and patches OLE2 (`ole32.dll` `StgOpenStorageEx` with full container compaction), compressed streams (`gzip`/`zlib`), `CRCIO` ECC blocks, and `ElementEnvelope` records (`32-bit` in 2020–2023, `64-bit` in 2024+) with `Adler-32` checksums offline. Newer releases (`2028+`) can be calibrated directly from the desktop app using a closed model and its Shared Parameter File (`.txt`).
- **Projects, Templates & Families:** Supports `.rvt`, `.rte`, and `.rfa` files (including `FamilyManager` `ownerEid` parameter prefixes in families).
- **Multi-Model Aggregation & Auto-Match Modes (`Auto-Match ▾`):** Drop multiple files or folders at once (Revit `*.0001.*` backups are skipped automatically) and auto-match parameters against a target **Shared Parameter File (`.txt`)** using **`By Name...`** (exact/prefix-normalized/`FuzzySharp` migration) or **`By GUID...`** (strict rename & `DESCRIPTION` sync while preserving GUIDs and skipping already up-to-date parameters).
- **Seamless Multi-Pass Iterative Patching & Live Search:** Patch parameter groups across sequential passes in one session (`Pass_01`, `Pass_02`, ... with original filenames, automatic grid refresh, and `★` processed markers), and filter both the mapping grid (`Ctrl+F`) and Target Shared Parameter dropdowns in real time by partial name, group, or GUID in any format.
- **Automatic Secondary Caches & Tooltip Sync:** Automatically updates Schedule column headers (including **combined schedule parameters** with strict `ElementId`-level homonym protection), Tag label preview text/RTF, and parameter `DESCRIPTION` tooltips from the target Shared Parameter File (treated as the single source of truth).
- **Strict Type Guard:** Blocks incompatible `DATATYPE` swaps and `2 -> 1` many-to-one GUID collisions before any file is written.

---

## Typical Scenarios

| Scenario | What Changes | Auto-Match Mode | Typical Use Case |
| :--- | :--- | :--- | :--- |
| **Rename & Standardize Names** | Name *(GUID kept)* | **By GUID** | Fix typos, unify casing or company prefixes, or translate parameter names across models and families without breaking bindings or losing values. |
| **Sync Parameter Descriptions** | Description *(GUID & Name kept)* | **By GUID** | Bulk-populate or refresh missing/outdated `DESCRIPTION` tooltips across projects, templates, and family libraries from the target Shared Parameter File. |
| **Corporate Standard Migration** | GUID + Name + Description | **By Name** or manual | Migrate legacy or third-party `.rvt`, `.rte`, and `.rfa` files onto a unified corporate Shared Parameter File while preserving values, schedules, and tags. |
| **GUID-Only Swap** | GUID *(Name kept)* | **By Name** | Consolidate duplicate homonym parameters with conflicting GUIDs across families, detach from third-party GUIDs without rewriting name-dependent scripts/formulas/filters, or relink legacy files to a recreated Shared Parameter File. |

---

## Quick Start (End Users)

1. Download `RvtParamSwapper_v1.0.4_win-x64.zip` from [Releases](../../releases) and extract `RvtParamSwapper.exe` to any folder.
2. Launch `RvtParamSwapper.exe`.

> [!WARNING]
> **Windows SmartScreen Notice:** Because `RvtParamSwapper.exe` is an unsigned open-source binary, Windows Defender SmartScreen may display *"Windows protected your PC"*. Click **More info** -> **Run anyway** to launch the application.

3. Follow the single-screen **1 -> 2 -> 3** workflow:
   - **1. Models & Target Shared Parameter File:** Drag & drop closed `.rvt` / `.rte` / `.rfa` files (or a folder) and verify your target **Shared Parameter File (`.txt`)** (auto-detected from `Revit.ini` if present).
   - **2. Parameter Mapping:** Click **`Auto-Match ▾`** and select **`By Name...`** (to migrate onto a new Shared Parameter File) or **`By GUID...`** (to rename or sync descriptions without changing GUIDs — already up-to-date parameters are skipped automatically), or search and assign target parameters manually inside each searchable Target Shared Parameter dropdown (or use `Ctrl+F` in the top search bar). Your Shared Parameter File acts as the single source of truth for names and `DESCRIPTION` tooltips. You can also import/export mappings as JSON or CSV.
   - **3. Output & Run:** Choose the output directory (default: `<Documents>\RvtParamSwapper_Output`). By default, the Shared Parameter File is treated as the single source of truth (empty descriptions in `.txt` clear existing tooltips in the model); check *Keep existing description if empty in Shared Parameter File* if you want to preserve them. Click **Patch Copies** — each pass saves copies (with original filenames) into `Pass_01`, `Pass_02`, ... and automatically refreshes the grid with `★` markers on processed parameters so you can continue mapping remaining parameters in the same session.
4. **Revit Audit Gate (Recommended):** Open the patched copies in Autodesk Revit using **File -> Open -> Audit** (and **Detach from Central** for workshared models, then **File -> Save As -> Project** — never overwrite an active Central Model in Windows Explorer) to confirm zero warnings.

---

## UI Overview

The desktop application (`RvtParamSwapper.App`) is organized as a single-screen 3-step workspace:
1. **Top Panel (`1. Models & Target Shared Parameter File`):** Drag-and-drop file/folder loader, file list with workshared indicator, and target Shared Parameter File (`.txt`) selector.
2. **Center Grid (`2. Parameter Mapping`):** Parameter mapping table with live search (`Ctrl+F`, partial name/GUID matching, `Showing X of Y` counter), quick filters (`All`, `Ready`, `Unassigned`, `Matched`, `Issues`), `★` pass-history markers on processed parameters, searchable Target Shared Parameter dropdowns (`SearchableCandidatePicker`), **`Auto-Match ▾`** (`By Name...` / `By GUID...`, with mode switching, GUID search, and skipped-identical counters inside the preview dialog), and JSON/CSV import/export.
3. **Bottom Bar (`3. Output & Run`):** Output folder picker, *Keep existing description if empty in Shared Parameter File* toggle, real-time progress bar, `Patch N Copies` action button, and `PatchSummaryWindow` report.

---

## Limitations

- **Supported Revit versions:** Autodesk Revit 2020–2027 are supported out of the box (with built-in offline calibration for Revit 2028+); Revit 2019 and earlier are not supported.
- **Schedule headers (fail-closed):** Schedule header updates operate conservatively (fail-closed): manual custom headers and non-standard table layouts are safely skipped, while parameter GUIDs, names, and descriptions are updated completely.

---

## Building from Source (Developers)

### Prerequisites
- Windows 10/11 (x64)
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (builds both `net48` and `net8.0` targets without Visual Studio):
  ```powershell
  winget install Microsoft.DotNet.SDK.8
  ```

### Build & Package Portable Release
```powershell
# Runs xUnit tests (net48 + net8.0), builds single-file RvtParamSwapper.exe, and packages dist/RvtParamSwapper_v1.0.4_win-x64.zip
powershell -ExecutionPolicy Bypass -File scripts/build_release.ps1
```

### Run .NET Build & Tests Manually
```powershell
dotnet build dotnet/RvtParamSwapper.sln -c Release
dotnet test dotnet/RvtParamSwapper.sln -c Release
```

---

## Repository Structure

- `dotnet/RvtParamSwapper.Core/` — Core binary engine (`CrcioEccCodec`, `RevitStreamCodec`, `ElementEnvelopeCodec`, `OleStreamManager`, `RvtParamBinaryInspector`, `NamePatcher`, `SecondaryCachePatcher`, `DescriptionPatcher`, `RvtGuidPatcher`, `BatchRunner`, `RevitVersionCalibrator`, Shared Parameter Guard) and mapping/Shared Parameter File services.
- `dotnet/RvtParamSwapper.App/` — Standalone WPF desktop application (`RvtParamSwapper.exe`, `net48` single-file).
- `dotnet/RvtParamSwapper.Cli/` — Developer/CI CLI runner (`inspect-params`, `validate-mapping`, `patch`, `batch`, `sync-descriptions`).
- `dotnet/RvtParamSwapper.Tests/` — xUnit test suite (`net48` and `net8.0`).
- `assets/logo.svg` — Application vector logo.
- `schema/mapping.schema.json` — JSON Schema (`schema_version: "1.0"`) for mapping files.
- `scripts/build_release.ps1` — Automated test, single-file build, and ZIP packaging script.
- `.github/workflows/` — GitHub Actions CI and Release workflows.

---

## License

This project is licensed under the [MIT License](LICENSE).
