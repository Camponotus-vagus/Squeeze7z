# Builds Squeeze7z for Windows x64: the engine (Swift), the app (.NET), the folder build\windows\Squeeze7z,
# a portable zip of it and, when Inno Setup is installed, the installer.
# Needs a Swift 6.4 toolchain, the .NET 10 SDK and Visual Studio 2022 with the C++ tools.
#
# Usage: windows\scripts\build.ps1 [-Version 1.2.3]

param([string]$Version)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$outDir = Join-Path $repoRoot 'build\windows'
$stage = Join-Path $outDir 'Squeeze7z'
$engine = Join-Path $stage 'engine'
$vendor = Join-Path $repoRoot 'Vendor\7zip-windows'

function Write-Log([string]$message) { Write-Host "==> $message" }

function Assert-ExitCode([string]$what) {
    if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

if (-not $Version) {
    $match = Select-String -LiteralPath (Join-Path $repoRoot 'scripts\build-app.sh') `
        -Pattern '^readonly VERSION="\$\{SQUEEZE7Z_VERSION:-([^}"]+)\}"' | Select-Object -First 1
    if (-not $match) { throw 'no "readonly VERSION=" line in scripts\build-app.sh' }
    $Version = $match.Matches[0].Groups[1].Value
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "not a version number: $Version" }
$numericVersion = $Version -replace '-.*$', ''

Push-Location $repoRoot
try {
    Write-Log 'Fetching 7-Zip'
    & (Join-Path $PSScriptRoot 'fetch-7zip.ps1')

    Write-Log 'Building the engine'
    # SQUEEZE7Z_APP_BUNDLE leaves out the lookups in this checkout, as in scripts/build-app.sh.
    $swiftArgs = @('build', '-c', 'release', '--product', 'squeeze7z-cli', '-Xswiftc', '-DSQUEEZE7Z_APP_BUNDLE')
    & swift @swiftArgs
    Assert-ExitCode 'swift build'
    $binDir = & swift @swiftArgs --show-bin-path | Select-Object -Last 1
    Assert-ExitCode 'swift build --show-bin-path'
    $cli = Join-Path $binDir 'squeeze7z-cli.exe'
    if (-not (Test-Path -LiteralPath $cli)) { throw "missing $cli" }

    Write-Log "Publishing the app $Version"
    if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
    New-Item -ItemType Directory -Path $stage | Out-Null
    & dotnet publish (Join-Path $repoRoot 'windows\App\Squeeze7z.csproj') -c Release -r win-x64 `
        '-p:Platform=x64' "-p:Version=$Version" -o $stage
    Assert-ExitCode 'dotnet publish'
    if (-not (Test-Path -LiteralPath (Join-Path $stage 'Squeeze7z.exe'))) { throw 'dotnet publish wrote no Squeeze7z.exe' }
    # The machine learning runtime that comes with the Windows App SDK: 40 MB the app never loads.
    foreach ($name in @('onnxruntime.dll', 'onnxruntime_providers_shared.dll', 'Microsoft.ML.OnnxRuntime.dll', 'DirectML.dll')) {
        $file = Join-Path $stage $name
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }

    Write-Log 'Staging the engine'
    New-Item -ItemType Directory -Path (Join-Path $engine '7zip') -Force | Out-Null
    Copy-Item -LiteralPath $cli -Destination $engine
    foreach ($name in @('7z.exe', '7z.dll', 'License.txt')) {
        Copy-Item -LiteralPath (Join-Path $vendor $name) -Destination (Join-Path $engine '7zip')
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $stage 'LICENSE.txt')

    # Swift runtime: every DLL next to the swiftCore.dll found on PATH.
    $swiftCore = Get-Command 'swiftCore.dll' -ErrorAction SilentlyContinue | Select-Object -First 1
    $runtimeDir = $null
    if ($swiftCore) { $runtimeDir = Split-Path -Parent $swiftCore.Source }
    if (-not $runtimeDir) {
        foreach ($entry in ($env:Path -split ';')) {
            if ($entry -and (Test-Path -LiteralPath (Join-Path $entry 'swiftCore.dll'))) { $runtimeDir = $entry; break }
        }
    }
    if (-not $runtimeDir) { throw 'swiftCore.dll is not on PATH' }
    Write-Log "Swift runtime from $runtimeDir"
    Copy-Item -Path (Join-Path $runtimeDir '*.dll') -Destination $engine

    # VC++ runtime, from the newest redistributable of Visual Studio.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw "missing $vswhere (is Visual Studio installed?)" }
    $installations = @(& $vswhere -latest -products '*' -property installationPath)
    Assert-ExitCode 'vswhere'
    if (-not $installations) { throw 'vswhere found no Visual Studio' }
    $crt = Get-ChildItem -Path (Join-Path $installations[0] 'VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT') -Directory |
        Where-Object { $_.Parent.Parent.Name -as [version] } |
        Sort-Object { [version]$_.Parent.Parent.Name } |
        Select-Object -Last 1
    if (-not $crt) { throw 'no VC++ redistributable folder in Visual Studio' }
    Write-Log "VC++ runtime from $($crt.FullName)"
    foreach ($pattern in @('vcruntime140*.dll', 'msvcp140*.dll')) {
        Copy-Item -Path (Join-Path $crt.FullName $pattern) -Destination $engine
    }

    Write-Log 'Making the portable zip'
    $zip = Join-Path $outDir "Squeeze7z-$Version-windows-x64.zip"
    Push-Location $outDir
    try {
        & (Join-Path $vendor '7z.exe') a -tzip -mx9 -bso0 -bsp0 $zip 'Squeeze7z'
        Assert-ExitCode '7z (zip)'
    } finally {
        Pop-Location
    }

    $iscc = $null
    $command = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { $iscc = $command.Source }
    if (-not $iscc) {
        $folders = @(${env:ProgramFiles(x86)}, $env:ProgramFiles)
        if ($env:LOCALAPPDATA) { $folders += Join-Path $env:LOCALAPPDATA 'Programs' }
        foreach ($folder in $folders) {
            foreach ($name in @('Inno Setup 6', 'Inno Setup 7')) {
                if (-not $iscc -and $folder -and (Test-Path -LiteralPath (Join-Path $folder "$name\ISCC.exe"))) {
                    $iscc = Join-Path $folder "$name\ISCC.exe"
                }
            }
        }
    }
    if ($iscc) {
        Write-Log 'Making the installer'
        & $iscc '/Qp' "/DAppVersion=$Version" "/DNumericVersion=$numericVersion" "/DSourceDir=$stage" "/O$outDir" `
            (Join-Path $repoRoot 'windows\installer\Squeeze7z.iss')
        Assert-ExitCode 'ISCC'
    } else {
        Write-Log 'Inno Setup not found: no installer'
    }
    Write-Log "Done: $outDir"
} finally {
    Pop-Location
}
