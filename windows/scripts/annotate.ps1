# Turns a log into one GitHub Actions error annotation with its most telling lines, so that a failed
# step can be read from the check run without the full log.
#
# Usage: windows\scripts\annotate.ps1 -Title 'swift test' -LogFile test.log

param(
    [Parameter(Mandatory = $true)][string]$Title,
    [Parameter(Mandatory = $true)][string]$LogFile
)

$lines = @()
if (Test-Path -LiteralPath $LogFile) { $lines = @(Get-Content -LiteralPath $LogFile -Encoding UTF8) }

$pattern = '(?i)(\berror\b|\berror [A-Z]+\d+|fatal|failed|exception|recorded an issue|Expectation)'
$picked = @($lines | Where-Object { $_ -match $pattern } | Select-Object -Unique -First 30)
$picked += '--- last lines ---'
$picked += @($lines | Select-Object -Last 12)

$text = (($picked | ForEach-Object {
    if ($_.Length -gt 300) { $_.Substring(0, 300) } else { $_ }
}) -join "`n")
if ($text.Length -gt 6000) { $text = $text.Substring(0, 6000) }
$text = $text.Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
Write-Host "::error title=$Title::$text"
