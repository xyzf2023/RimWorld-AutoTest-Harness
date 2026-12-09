#requires -Version 5.1
$ErrorActionPreference = 'Stop'

# The Controller targets .NET Framework 4.7.2. When this smoke is launched from
# PowerShell 7, re-run the reflection portion under Windows PowerShell so assembly
# loading uses the same CLR family as the built executable.
if ($PSVersionTable.PSEdition -eq 'Core') {
    $windowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $windowsPowerShell -PathType Leaf)) {
        throw "Windows PowerShell was not found: $windowsPowerShell"
    }

    & $windowsPowerShell -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath
    exit $LASTEXITCODE
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$assemblyPath = Join-Path $repoRoot 'bin\controller\RimWorldAutoTestHarness.Controller.exe'
$sourcePath = Join-Path $repoRoot 'src\Harness.Controller\Bridge\JsonValue.cs'

if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
    throw "Controller assembly not found: $assemblyPath. Run build.bat first."
}
if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
    throw "JsonValue source not found: $sourcePath"
}

$source = Get-Content -LiteralPath $sourcePath -Raw
if ($source -notmatch 'char\.IsSurrogate\(c\)') {
    throw 'JsonValue serializer does not explicitly escape UTF-16 surrogate code units.'
}

$assembly = [System.Reflection.Assembly]::LoadFrom($assemblyPath)
$jsonValueType = $assembly.GetType('RimWorldAutoTestHarness.Controller.Bridge.JsonValue', $true)
$quote = $jsonValueType.GetMethod(
    'Quote',
    [System.Reflection.BindingFlags]'Static,NonPublic')
if ($null -eq $quote) {
    throw 'Could not reflect JsonValue.Quote.'
}

$loneHigh = [string]([char]0xD800)
$loneLow  = [string]([char]0xDC00)
$pair = [string]([char]0xD83D) + [string]([char]0xDE00)

$cases = @(
    @{ Name = 'lone-high'; Input = 'A' + $loneHigh + 'B'; Expected = '"A\ud800B"' },
    @{ Name = 'lone-low';  Input = 'A' + $loneLow  + 'B'; Expected = '"A\udc00B"' },
    @{ Name = 'pair';      Input = 'A' + $pair     + 'B'; Expected = '"A\ud83d\ude00B"' }
)

foreach ($case in $cases) {
    $quoted = [string]$quote.Invoke($null, @([string]$case.Input))
    if ($quoted -cne [string]$case.Expected) {
        throw "Unexpected JSON quote result for $($case.Name). actual=$quoted expected=$($case.Expected)"
    }

    foreach ($ch in $quoted.ToCharArray()) {
        if ([char]::IsSurrogate($ch)) {
            throw "Raw surrogate leaked into serialized JSON for $($case.Name)."
        }
    }
}

# Regression for the runtime failure: a terminal lone surrogate must not consume
# or corrupt the JSON string's closing quote when stdout is UTF-8 encoded.
$terminal = [string]$quote.Invoke($null, @('Tail' + $loneHigh))
if ($terminal -cne '"Tail\ud800"') {
    throw "Terminal surrogate did not preserve the JSON closing quote. actual=$terminal"
}

Write-Host 'Controller JSON surrogate smoke PASS.'
