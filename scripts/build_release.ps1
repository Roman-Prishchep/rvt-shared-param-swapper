<#
.SYNOPSIS
    Builds and packages the standalone portable release of RvtParamSwapper (net48, win-x64).
.DESCRIPTION
    1. Auto-detects dotnet SDK (supports %LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe).
    2. Runs full xUnit test suite (`dotnet test dotnet/RvtParamSwapper.sln -c Release`).
    3. Builds RvtParamSwapper.App (net48, single-file standalone).
    4. Stages clean single-file portable directory `dist/RvtParamSwapper/` (RvtParamSwapper.exe, README.txt, README_RU.txt — all dependencies embedded; CLI excluded from end-user release).
    5. Creates `dist/RvtParamSwapper_v1.0.3_win-x64.zip` and prints size + SHA-256.
#>

[CmdletBinding()]
param(
    [string]$Version = "1.0.3",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

function Resolve-DotNetSdk {
    $candidates = @()
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    $localDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
    if (Test-Path $localDotnet) { $candidates += $localDotnet }

    foreach ($exe in ($candidates | Select-Object -Unique)) {
        try {
            $sdks = & $exe --list-sdks 2>$null
            if ($LASTEXITCODE -eq 0 -and $sdks -and $sdks.Count -gt 0) {
                return $exe
            }
        }
        catch {
            continue
        }
    }
    throw "No .NET SDK found (checked PATH and '$localDotnet'). Install .NET 8.0 SDK first."
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$slnPath = Join-Path $repoRoot "dotnet\RvtParamSwapper.sln"
$appCsproj = Join-Path $repoRoot "dotnet\RvtParamSwapper.App\RvtParamSwapper.App.csproj"

$dotnet = Resolve-DotNetSdk
Write-Host "Using dotnet SDK: $dotnet" -ForegroundColor Cyan

Write-Host "`n[1/4] Building RvtParamSwapper.App (net48, Release, single-file)..." -ForegroundColor Cyan
& $dotnet build $appCsproj -c Release -f net48
if ($LASTEXITCODE -ne 0) {
    Write-Error "RvtParamSwapper.App build failed."
    exit 1
}

if (-not $SkipTests) {
    Write-Host "`n[2/4] Running xUnit test suite (Release, net48 + net8.0)..." -ForegroundColor Cyan
    & $dotnet test $slnPath -c Release
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Tests failed with exit code $LASTEXITCODE. Aborting release build."
        exit 1
    }
}
else {
    Write-Host "`n[2/4] Skipping tests (-SkipTests specified)..." -ForegroundColor Yellow
}

Write-Host "`n[3/4] Staging portable package in dist/RvtParamSwapper/..." -ForegroundColor Cyan
$distRoot = Join-Path $repoRoot "dist"
$stageDir = Join-Path $distRoot "RvtParamSwapper"
$zipName = "RvtParamSwapper_v${Version}_win-x64.zip"
$zipPath = Join-Path $distRoot $zipName

if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$appBin = Join-Path $repoRoot "dotnet\RvtParamSwapper.App\bin\Release\net48"

Copy-Item -Path (Join-Path $appBin "RvtParamSwapper.exe") -Destination (Join-Path $stageDir "RvtParamSwapper.exe") -Force

$readmeContent = @"
==============================================================================
 RVT Shared Parameter Swapper v$Version — Single-File Portable Edition (win-x64)
==============================================================================

No Revit plugin, no installer, no Python, no .NET 8 runtime, and NO adjacent
DLLs or .config files required! All managed dependencies are embedded inside
RvtParamSwapper.exe — you can move/copy the .exe anywhere on Windows 10/11.
Supports closed Autodesk Revit 2020-2027 files (.rvt, .rte, .rfa) out of the box,
plus built-in offline calibration for Revit 2028+.
Models from Autodesk Revit 2019 and earlier are not supported.

QUICK START (SINGLE-SCREEN 1 -> 2 -> 3 WORKFLOW):
1. Launch RvtParamSwapper.exe.
   (If Windows SmartScreen appears, click "More info" -> "Run anyway".)
2. Block 1 (Models & Target Shared Parameter File):
   - Drop closed .rvt / .rte / .rfa files or a folder (subfolders scanned
     automatically; Revit *.0001.* backups are skipped), or drop a
     Shared Parameter File (.txt).
   - Verify your Target Shared Parameter File (.txt).
3. Block 2 (Parameter Mapping):
   - Click 'Auto-Match ▾' and choose 'By Name...' (for migrating onto a new
     Shared Parameter File) or 'By GUID...' (for renaming parameters or
     syncing descriptions without changing GUIDs; already up-to-date
     parameters are skipped automatically), or select target parameters manually.
   - Seamless Update Description: rows where GUID & Name already match your
     Shared Parameter File still update parameter tooltips automatically.
4. Block 3 (Output & Run):
   - Review the Output Folder. By default, the Shared Parameter File (.txt)
     is the single source of truth (empty descriptions clear model tooltips);
     check 'Keep existing description if empty in Shared Parameter File' to
     preserve existing tooltips when the .txt field is empty.
   - Click 'Patch Copies'. Schedule headers (including combined parameters),
     tag label previews, and descriptions are updated automatically.
   - Original files are NEVER modified; each run saves patched copies (preserving
     original filenames) and reports into a fresh sequential Pass_01, Pass_02, ...
     subfolder inside the output folder (default: <Documents>\RvtParamSwapper_Output).

IMPORTANT — REVIT AUDIT & WORKSHARING GATE:
After patching, open the patched copy in Autodesk Revit via:
  File -> Open -> Check 'Audit' (and 'Detach from Central' if workshared).
For workshared Central Models: never overwrite the Central Model in Windows
Explorer; use File -> Save As -> Project (Make this a Central Model after save).

Project repository: https://github.com/Roman-Prishchep/rvt-shared-param-swapper
"@

$readmeRuContent = @"
==============================================================================
 RVT Shared Parameter Swapper v$Version — Портативная версия (win-x64)
==============================================================================

Не требует плагина Revit, установщика, Python, .NET 8 Runtime, соседних DLL
или .config-файлов! Все зависимости встроены внутрь RvtParamSwapper.exe —
файл можно перенести в любую папку на Windows 10/11.
Поддерживаются закрытые файлы Autodesk Revit 2020–2027 (.rvt, .rte, .rfa) из коробки,
а также встроенная офлайн-калибровка для Revit 2028+.
Файлы Revit 2019 и более ранних версий не поддерживаются.

БЫСТРЫЙ СТАРТ (ОДНОЭКРАННЫЙ ПРОЦЕСС 1 -> 2 -> 3):
1. Запустите RvtParamSwapper.exe.
   (При окне Windows SmartScreen нажмите «Подробнее» -> «Выполнить в любом случае».)
2. Блок 1 (Модели и целевой ФОП):
   - Перетащите закрытые файлы .rvt / .rte / .rfa или папку (подпапки
     сканируются рекурсивно; резервные копии *.0001.* пропускаются), либо
     перетащите Файл общих параметров (ФОП, .txt).
   - Проверьте путь к целевому ФОП (.txt).
3. Блок 2 (Таблица сопоставления):
   - Нажмите 'Auto-Match ▾' и выберите 'By Name...' (для переезда на новый ФОП)
     или 'By GUID...' (для переименования и синхронизации описаний без смены
     GUID; уже актуальные параметры пропускаются автоматически), либо выберите
     целевые параметры вручную.
   - Строки, где GUID и имя уже совпадают с ФОП, автоматически обновляют
     описание (DESCRIPTION) при его отличии.
4. Блок 3 (Папка вывода и запуск):
   - Проверьте папку вывода (по умолчанию <Документы>\RvtParamSwapper_Output).
   - По умолчанию ФОП считается единственным источником правды (пустое
     описание в .txt очищает подсказку в модели). Включите галочку
     'Keep existing description if empty in Shared Parameter File', если
     нужно сохранять существующие подсказки при пустом поле в .txt.
   - Нажмите 'Patch Copies'. Заголовки спецификаций (включая объединённые
     параметры), превью меток марок и описания обновляются автоматически.
   - Исходные файлы НИКОГДА не изменяются на месте; каждый прогон сохраняет
     копии с исходными именами и отчёты в новую подпапку Pass_01, Pass_02, ...
     внутри папки вывода.

ВАЖНО — ПРОВЕРКА В REVIT (AUDIT И ФАЙЛ ХРАНИЛИЩА):
1. Откройте полученную копию в Autodesk Revit через «Файл -> Открыть» с
   включённой галочкой «Проверить» (Audit).
2. Для моделей с совместной работой (ФХ):
   - НИКОГДА не копируйте пропатченный файл поверх действующего ФХ в Проводнике!
   - Откройте копию с галочками «Отсоединить от файла хранилища» (Detach from
     Central) и «Проверить» (Audit).
   - Убедитесь, что модель открылась без ошибок, затем сохраните новый ФХ
     штатно через «Файл -> Сохранить как -> Проект».

Репозиторий проекта: https://github.com/Roman-Prishchep/rvt-shared-param-swapper
"@

Set-Content -Path (Join-Path $stageDir "README.txt") -Value $readmeContent -Encoding UTF8
Set-Content -Path (Join-Path $stageDir "README_RU.txt") -Value $readmeRuContent -Encoding UTF8

Write-Host "`n[4/4] Creating archive $zipPath..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -Force

$zipInfo = Get-Item $zipPath
$sha256 = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeMb = [Math]::Round($zipInfo.Length / 1MB, 2)

Write-Host "`n=== Portable Release Ready ===" -ForegroundColor Green
Write-Host "Archive : $zipPath"
Write-Host "Size    : $sizeMb MB ($($zipInfo.Length) bytes)"
Write-Host "SHA-256 : $sha256"
Write-Host "Files   :"
Get-ChildItem -Path $stageDir -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($stageDir.Length + 1)
    Write-Host ("  - {0} ({1:N0} bytes)" -f $rel, $_.Length)
}
