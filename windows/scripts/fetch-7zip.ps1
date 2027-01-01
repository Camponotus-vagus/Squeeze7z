# Puts 7z.exe, 7z.dll and License.txt of the official 7-Zip 26.06 x64 in Vendor\7zip-windows (not in git).
# The installer is downloaded from the 7-Zip releases on GitHub and checked against a fixed SHA-256.
#
# Usage: windows\scripts\fetch-7zip.ps1

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$version = '26.06'
$url = 'https://github.com/ip7z/7zip/releases/download/26.06/7z2606-x64.exe'
$sha256 = '9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec'
$files = @('7z.exe', '7z.dll', 'License.txt')
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$target = Join-Path $repoRoot 'Vendor\7zip-windows'

function Test-Files([string]$folder) {
    foreach ($name in $files) {
        if (-not (Test-Path -LiteralPath (Join-Path $folder $name) -PathType Leaf)) { return $false }
    }
    return $true
}

if (Test-Files $target) {
    $found = (Get-Item -LiteralPath (Join-Path $target '7z.exe')).VersionInfo.FileVersion
    if ("$found".StartsWith($version)) {
        Write-Host "7-Zip $version is already in $target"
        return
    }
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('squeeze7z-7zip-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $installer = Join-Path $work '7z2606-x64.exe'
    Write-Host "Downloading $url"
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $url -OutFile $installer -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    if ($actual -ne $sha256) { throw "SHA-256 of the 7-Zip installer is $actual, expected $sha256" }

    $unpacked = Join-Path $work 'files'
    New-Item -ItemType Directory -Path $unpacked | Out-Null

    # An installed 7-Zip can open the installer, which is a self-extracting 7z: nothing gets installed.
    $sevenZip = $null
    $command = Get-Command '7z.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) {
        $sevenZip = $command.Source
    } elseif ($env:ProgramFiles -and (Test-Path -LiteralPath (Join-Path $env:ProgramFiles '7-Zip\7z.exe'))) {
        $sevenZip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
    }
    if ($sevenZip) {
        & $sevenZip x $installer "-o$unpacked" '7z.exe' '7z.dll' 'License.txt' -y -bso0 -bsp0
        if ($LASTEXITCODE -ne 0) { Write-Host "7z could not open the installer (exit $LASTEXITCODE)" }
    }

    $temporaryInstall = $null
    if (-not (Test-Files $unpacked)) {
        # No 7-Zip on this PC: install into a temporary folder, copy the files, uninstall.
        # /D must be the last switch and must not be quoted.
        $temporaryInstall = Join-Path $work 'install'
        Write-Host 'Running the 7-Zip installer silently into a temporary folder'
        $process = Start-Process -FilePath $installer -ArgumentList "/S /D=$temporaryInstall" -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw "the 7-Zip installer failed with exit code $($process.ExitCode)" }
        if (-not (Test-Files $temporaryInstall)) { throw "the 7-Zip installer did not write the files to $temporaryInstall" }
        $unpacked = $temporaryInstall
    }

    New-Item -ItemType Directory -Path $target -Force | Out-Null
    foreach ($name in $files) {
        Copy-Item -LiteralPath (Join-Path $unpacked $name) -Destination $target -Force
    }

    if ($temporaryInstall) {
        $uninstaller = Join-Path $temporaryInstall 'Uninstall.exe'
        if (Test-Path -LiteralPath $uninstaller) {
            Start-Process -FilePath $uninstaller -ArgumentList '/S' -Wait
        }
    }
    Write-Host "7-Zip $version is in $target"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
