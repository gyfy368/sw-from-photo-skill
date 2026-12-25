# run_sw.ps1 - Compile and run SwBuilder (JSON-driven SolidWorks modeler)
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File run_sw.ps1 -Plan plan.json -DraftDir <draft-folder> [-SelfTest] [-AllowLaunch] [-SwExe <path>]
param(
    [Parameter(Mandatory=$true)][string]$Plan,
    [Parameter(Mandatory=$true)][string]$DraftDir,
    [switch]$SelfTest,
    [switch]$AllowLaunch,
    [string]$SwExe = ""
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# UTF-8 BOM safety note: this script itself must be saved as UTF-8 with BOM when it contains Chinese string literals.
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
New-Item -ItemType Directory -Path $DraftDir -Force | Out-Null

# 1. Locate SolidWorks installation folder and official Interop DLLs
$swDir = $null
if ($SwExe -and (Test-Path $SwExe)) { $swDir = Split-Path -Parent $SwExe }
if (-not $swDir) {
    $proc = Get-Process SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc) {
        try {
            $cim = Get-CimInstance Win32_Process -Filter "ProcessId=$($proc.Id)"
            if ($cim.ExecutablePath) { $swDir = Split-Path -Parent $cim.ExecutablePath }
        } catch {}
    }
}
if (-not $swDir) {
    foreach ($root in @('C:\Program Files\SOLIDWORKS Corp','D:\Program Files\SOLIDWORKS Corp','E:\Program Files\SOLIDWORKS Corp','F:\Program Files\SOLIDWORKS Corp')) {
        $cand = Join-Path $root 'SOLIDWORKS'
        if (Test-Path (Join-Path $cand 'SolidWorks.Interop.sldworks.dll')) { $swDir = $cand; break }
    }
}
if (-not $swDir) { throw "找不到 SolidWorks 安装目录（含 SolidWorks.Interop.sldworks.dll）。请用 -SwExe 指定 SLDWORKS.exe 的完整路径。" }

$dllMain = Join-Path $swDir 'SolidWorks.Interop.sldworks.dll'
$dllConst = Join-Path $swDir 'SolidWorks.Interop.swconst.dll'
if (-not (Test-Path $dllMain)) { throw "缺少 $dllMain" }

# Copy interop DLLs next to output exe so runtime binding works without GAC
Copy-Item $dllMain $DraftDir -Force
if (Test-Path $dllConst) { Copy-Item $dllConst $DraftDir -Force }

# 2. Locate .NET Framework csc.exe
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw "找不到 csc.exe（.NET Framework 4.0 编译器）。" }

# 3. Compile SwCore.cs + SwBuilder.cs into DraftDir (never pollute deliverable folders)
$exePath = Join-Path $DraftDir 'SwBuilder.exe'
$coreSrc = Join-Path $scriptDir 'SwCore.cs'
$builderSrc = Join-Path $scriptDir 'SwBuilder.cs'
$dimSrc = Join-Path $scriptDir 'ShowDimensions.cs'

$refs = @('/r:"' + $dllMain + '"', '/r:"' + $dllConst + '"')
Write-Output "Compiling SwBuilder.exe into $DraftDir ..."
& $csc /nologo /utf8output /target:exe /platform:x64 "/out:$exePath" "/r:$dllMain" "/r:$dllConst" $coreSrc $builderSrc $dimSrc
if ($LASTEXITCODE -ne 0) {
    throw "编译失败 (exit=$LASTEXITCODE)。请检查上方编译器报错信息。"
}
Write-Output "编译成功: $exePath"

# 4. Run
$planFull = (Resolve-Path $Plan).Path
$argsList = @($planFull)
if ($SelfTest) { $argsList += 'selftest' }
if ($AllowLaunch) { $argsList += '-AllowLaunch' } else { $argsList += '' }
$argsList += $SwExe

Write-Output "Running SwBuilder ..."
& $exePath @argsList
if ($LASTEXITCODE -ne 0) {
    Write-Output "SwBuilder exited with code $LASTEXITCODE. Check log: $(Join-Path $DraftDir 'sw_run_log.txt') (or next to plan.json)"
    exit $LASTEXITCODE
}
Write-Output "Done."
