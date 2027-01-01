# Installs the built Setup exe into a temporary folder and uses the installed command line tool and app,
# with no Swift on PATH, so that a DLL missing from the package shows. Also checks the signature check
# of the updater and a silent update that restarts the app. Needs network access. Meant for CI: it installs and
# uninstalls Squeeze7z for the current user.
#
# Usage: windows\scripts\smoke-test.ps1 [-Screenshot FILE.png]

param([string]$Screenshot)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$outDir = Join-Path $repoRoot 'build\windows'
if (-not $Screenshot) { $Screenshot = Join-Path $outDir 'screenshot.png' }

# Found before PATH is cleaned; used only to check the results.
$sevenZip = (Get-Command '7z.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $sevenZip) { $sevenZip = Join-Path $repoRoot 'Vendor\7zip-windows\7z.exe' }

$env:Path = (($env:Path -split ';') | Where-Object { $_ -and $_ -notmatch 'swift' }) -join ';'
Remove-Item Env:SDKROOT -ErrorAction SilentlyContinue
Remove-Item Env:SQUEEZE7Z_7ZZ -ErrorAction SilentlyContinue
if (Get-Command 'swiftCore.dll' -ErrorAction SilentlyContinue) { throw 'swiftCore.dll is still on PATH' }

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('squeeze7z smoke ' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

# Accented letters as code points, so this file stays ASCII.
$e = [string][char]0x00E9
$a = [string][char]0x00E0

function New-TestFolder([string]$name) {
    $root = Join-Path $work $name
    $sub = Join-Path $root "Citt$a e perch$e"
    New-Item -ItemType Directory -Path $sub -Force | Out-Null
    $utf8 = New-Object System.Text.UTF8Encoding $false
    foreach ($n in 1..12) {
        $text = New-Object System.Text.StringBuilder
        foreach ($i in 1..1500) { [void]$text.AppendLine("line $i of file ${n}: the quick brown fox jumps over the lazy dog") }
        [System.IO.File]::WriteAllText((Join-Path $sub "nota $n $e.txt"), $text.ToString(), $utf8)
    }
    $random = New-Object byte[] 65536
    (New-Object System.Random 42).NextBytes($random)
    [System.IO.File]::WriteAllBytes((Join-Path $root "dati $a caso.bin"), $random)
    return $root
}

function Get-Hashes([string]$root) {
    $prefix = (Get-Item -LiteralPath $root).FullName.Length + 1
    Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName | ForEach-Object {
        '{0} {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash, $_.FullName.Substring($prefix)
    }
}

# Runs a process with its standard input held open, as the app does, and returns exit code and output.
function Invoke-Engine([string]$exe, [string]$arguments, [int]$seconds) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.Arguments = $arguments
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = New-Object System.Text.UTF8Encoding $false
    $info.StandardErrorEncoding = New-Object System.Text.UTF8Encoding $false
    $process = [System.Diagnostics.Process]::Start($info)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit($seconds * 1000)) {
        $process.Kill()
        throw "$exe did not finish in $seconds s"
    }
    $process.WaitForExit()
    return @{ Code = $process.ExitCode; Out = $stdout.Result; Err = $stderr.Result }
}

$installDir = Join-Path $work 'Installed Squeeze7z'
$setup = @(Get-ChildItem -Path (Join-Path $outDir 'Squeeze7z-*-Setup.exe'))
if ($setup.Count -ne 1) { throw "expected one Setup exe in $outDir, found $($setup.Count)" }

Write-Host "==> Installing $($setup[0].Name)"
$log = Join-Path $outDir 'setup.log'
$process = Start-Process -FilePath $setup[0].FullName -Wait -PassThru `
    -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CURRENTUSER /DIR=`"$installDir`" /LOG=`"$log`""
if ($process.ExitCode -ne 0) { throw "Setup failed with exit code $($process.ExitCode)" }
$expected = @('Squeeze7z.exe', 'LICENSE.txt', 'engine\squeeze7z-cli.exe', 'engine\7zip\7z.exe',
    'engine\7zip\7z.dll', 'engine\7zip\License.txt')
foreach ($name in $expected) {
    if (-not (Test-Path -LiteralPath (Join-Path $installDir $name))) { throw "not installed: $name" }
}
$sendTo = Join-Path ([Environment]::GetFolderPath('SendTo')) 'Squeeze7z.lnk'
if (-not (Test-Path -LiteralPath $sendTo)) { throw "no Send to shortcut: $sendTo" }

Write-Host '==> Command line tool'
$folder = New-TestFolder "Prova con spazi $e"
$cli = Join-Path $installDir 'engine\squeeze7z-cli.exe'
$run = Invoke-Engine $cli "optimize --events --cancel-on-stdin-close `"$folder`"" 600
Write-Host $run.Out
if ($run.Code -ne 0) { throw "squeeze7z-cli exit code $($run.Code) (0x$('{0:X8}' -f $run.Code)): $($run.Out) $($run.Err)" }
$results = @($run.Out -split "`n" | Where-Object { $_.Trim().StartsWith('{') } | ForEach-Object { $_ | ConvertFrom-Json } |
    Where-Object { $_.event -eq 'result' })
if ($results.Count -ne 1) { throw "expected one result line, got $($results.Count): $($run.Out)" }
if ($results[0].outcome -ne 'optimized') { throw "outcome is $($results[0].outcome)" }
$archive = $results[0].output
if (-not (Test-Path -LiteralPath $archive)) { throw "the output $archive does not exist" }

$extracted = Join-Path $work 'extracted'
& $sevenZip x $archive "-o$extracted" -y -bso0 -bsp0
if ($LASTEXITCODE -ne 0) { throw "7z could not extract $archive (exit $LASTEXITCODE)" }
$want = @(Get-Hashes $folder)
$got = @(Get-Hashes (Join-Path $extracted (Split-Path -Leaf $folder)))
if (Compare-Object $want $got -CaseSensitive) {
    throw "extracted files differ from the source:`n$(Compare-Object $want $got -CaseSensitive | Out-String)"
}

Write-Host '==> Signature check of the updater'
# The Mac zip of v0.2.2 is signed with the same key as the Windows updates; appcast.xml has its signature.
$feed = New-Object System.Xml.XmlDocument
$feed.Load((Join-Path $repoRoot 'appcast.xml'))
$ns = 'http://www.andymatuschak.org/xml-namespaces/sparkle'
$names = New-Object System.Xml.XmlNamespaceManager $feed.NameTable
$names.AddNamespace('sparkle', $ns)
$enclosure = $feed.SelectSingleNode("//item[sparkle:version='0.2.2']/enclosure", $names)
if (-not $enclosure) { throw 'no 0.2.2 item in appcast.xml' }
$signature = $enclosure.GetAttribute('edSignature', $ns)
$signed = Join-Path $work 'signed update.zip'
$ProgressPreference = 'SilentlyContinue'
Invoke-WebRequest -Uri $enclosure.GetAttribute('url') -OutFile $signed -UseBasicParsing
$changed = Join-Path $work 'changed update.zip'
$content = [System.IO.File]::ReadAllBytes($signed)
$middle = [int][math]::Floor($content.Length / 2)
$content[$middle] = $content[$middle] -bxor 1
[System.IO.File]::WriteAllBytes($changed, $content)
$app = Join-Path $installDir 'Squeeze7z.exe'
foreach ($case in @(@{ File = $signed; Code = 0 }, @{ File = $changed; Code = 1 })) {
    $process = Start-Process -FilePath $app -PassThru -ArgumentList "--verify-update `"$($case.File)`" $signature"
    $null = $process.Handle
    if (-not $process.WaitForExit(120 * 1000)) {
        $process.Kill()
        throw "--verify-update did not exit in 120 s for $($case.File)"
    }
    if ($process.ExitCode -ne $case.Code) {
        throw "--verify-update exit code $($process.ExitCode) for $($case.File), expected $($case.Code)"
    }
}

Write-Host '==> App'
$folder = New-TestFolder "Seconda prova $a"
if (Test-Path -LiteralPath $Screenshot) { Remove-Item -LiteralPath $Screenshot }
$started = Get-Date
$process = Start-Process -FilePath $app -PassThru -ArgumentList "`"$folder`" --start --screenshot `"$Screenshot`""
$null = $process.Handle # without this ExitCode stays empty
$finished = $process.WaitForExit(300 * 1000)
if ($finished -and $process.ExitCode -eq 0) {
    if (-not (Test-Path -LiteralPath $Screenshot)) { throw 'the app wrote no screenshot' }
    if (-not (Test-Path -LiteralPath "$folder.7z")) { throw "the app wrote no $folder.7z" }
} else {
    if ($finished) { $what = "exit code $($process.ExitCode)" } else { $what = 'no exit after 300 s'; $process.Kill() }
    # A crash of the app leaves its reason in the Application event log.
    $events = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started; Level = 1, 2 } `
        -ErrorAction SilentlyContinue | Select-Object -First 3 | ForEach-Object { $_.Message }
    $crash = Join-Path $env:LOCALAPPDATA 'Squeeze7z\crash.log'
    $reason = ''
    if (Test-Path -LiteralPath $crash) { $reason = (Get-Content -LiteralPath $crash -Tail 15) -join "`n" }
    throw "the app failed: $what`n$reason`n$($events -join "`n")"
}

Write-Host '==> Silent update with relaunch'
if (Get-Process -Name 'Squeeze7z' -ErrorAction SilentlyContinue) { throw 'Squeeze7z is already running' }
$updateLog = Join-Path $outDir 'setup-update.log'
# Not Start-Process -Wait: that would also wait for the app that Setup starts.
$process = Start-Process -FilePath $setup[0].FullName -PassThru `
    -ArgumentList "/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1 /DIR=`"$installDir`" /LOG=`"$updateLog`""
$null = $process.Handle
if (-not $process.WaitForExit(300 * 1000)) {
    $process.Kill()
    throw 'the silent update did not finish in 300 s'
}
if ($process.ExitCode -ne 0) { throw "the silent update failed with exit code $($process.ExitCode)" }
$running = $null
foreach ($i in 1..60) {
    $running = @(Get-Process -Name 'Squeeze7z' -ErrorAction SilentlyContinue)
    if ($running) { break }
    Start-Sleep -Seconds 1
}
if (-not $running) { throw 'Squeeze7z did not start after the update' }
Start-Sleep -Seconds 5
$running = @(Get-Process -Name 'Squeeze7z' -ErrorAction SilentlyContinue)
if (-not $running) { throw 'Squeeze7z started after the update and stopped again within 5 s' }

Write-Host '==> Silent update while the app is open'
$process = Start-Process -FilePath $setup[0].FullName -PassThru `
    -ArgumentList "/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1 /DIR=`"$installDir`""
$null = $process.Handle
if (-not $process.WaitForExit(120 * 1000)) {
    $process.Kill()
    throw 'the update did not give up although the app stayed open'
}
if ($process.ExitCode -eq 0) { throw 'the update went on although the app was open' }
if (-not (Get-Process -Name 'Squeeze7z' -ErrorAction SilentlyContinue)) { throw 'the update closed an open app' }

foreach ($instance in $running) {
    [void]$instance.CloseMainWindow()
    if (-not $instance.WaitForExit(15 * 1000)) {
        $instance.Kill()
        $instance.WaitForExit()
    }
}

Write-Host '==> Uninstalling'
$process = Start-Process -FilePath (Join-Path $installDir 'unins000.exe') -Wait -PassThru `
    -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
if ($process.ExitCode -ne 0) { throw "uninstall failed with exit code $($process.ExitCode)" }
if (Test-Path -LiteralPath $app) { throw 'Squeeze7z.exe is still there after uninstalling' }
if (Test-Path -LiteralPath $sendTo) { throw 'the Send to shortcut is still there after uninstalling' }

Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
Write-Host '==> Smoke test passed'
