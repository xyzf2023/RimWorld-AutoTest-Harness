$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$helper = Join-Path $repoRoot "launcher\lib\LauncherFileSystem.ps1"
if (-not (Test-Path -LiteralPath $helper)) {
    throw "Launcher filesystem helper missing: $helper"
}
. $helper

$pass = 0
$fail = 0

function Pass([string]$Name) {
    $script:pass++
    Write-Host "[PASS] $Name"
}

function Fail([string]$Name, [string]$Details) {
    $script:fail++
    Write-Host "[FAIL] $Name"
    if (-not [string]::IsNullOrWhiteSpace($Details)) {
        Write-Host $Details
    }
}

function New-TestTree([string]$Root) {
    $assemblies = Join-Path $Root "1.7\Assemblies"
    New-Item -ItemType Directory -Path $assemblies -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $assemblies "README.md"), "launcher cleanup smoke")
    [IO.File]::WriteAllBytes((Join-Path $assemblies "RimWorldAutoTestHarness.dll"), [byte[]](1, 2, 3, 4))
    return $assemblies
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ("rath-launcher-cleanup-" + [Guid]::NewGuid().ToString("N"))

try {
    try {
        $root = Join-Path $tempRoot "readonly"
        $assemblies = New-TestTree $root
        $readme = Get-Item -LiteralPath (Join-Path $assemblies "README.md")
        $readme.Attributes = $readme.Attributes -bor [IO.FileAttributes]::ReadOnly

        Remove-HarnessDeployDirectory -Path $root -MaxAttempts 2 -InitialDelayMilliseconds 20
        if (-not (Test-Path -LiteralPath $root)) {
            Pass "read-only README.md tree is removed"
        }
        else {
            Fail "read-only README.md tree is removed" "Deployment directory still exists."
        }
    }
    catch {
        Fail "read-only README.md tree is removed" $_.Exception.ToString()
    }

    $lockedStream = $null
    try {
        $root = Join-Path $tempRoot "locked"
        $assemblies = New-TestTree $root
        $lockedPath = Join-Path $assemblies "README.md"
        $lockedStream = [IO.File]::Open(
            $lockedPath,
            [IO.FileMode]::Open,
            [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::None)

        $failedClosed = $false
        try {
            Remove-HarnessDeployDirectory -Path $root -MaxAttempts 2 -InitialDelayMilliseconds 20
        }
        catch {
            $failedClosed = $true
        }

        if ($failedClosed -and (Test-Path -LiteralPath $root)) {
            Pass "locked deployment fails closed instead of copying over residue"
        }
        else {
            Fail "locked deployment fails closed instead of copying over residue" "Expected cleanup to throw while README.md is exclusively locked."
        }
    }
    catch {
        Fail "locked deployment fails closed instead of copying over residue" $_.Exception.ToString()
    }
    finally {
        if ($null -ne $lockedStream) {
            $lockedStream.Dispose()
        }
    }

    try {
        $root = Join-Path $tempRoot "locked"
        Remove-HarnessDeployDirectory -Path $root -MaxAttempts 3 -InitialDelayMilliseconds 20
        if (-not (Test-Path -LiteralPath $root)) {
            Pass "cleanup succeeds after transient lock is released"
        }
        else {
            Fail "cleanup succeeds after transient lock is released" "Deployment directory still exists after releasing the lock."
        }
    }
    catch {
        Fail "cleanup succeeds after transient lock is released" $_.Exception.ToString()
    }

    try {
        $missing = Join-Path $tempRoot "does-not-exist"
        Remove-HarnessDeployDirectory -Path $missing
        Pass "cleanup is idempotent for a missing deployment directory"
    }
    catch {
        Fail "cleanup is idempotent for a missing deployment directory" $_.Exception.ToString()
    }
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        try {
            Remove-HarnessDeployDirectory -Path $tempRoot -MaxAttempts 3 -InitialDelayMilliseconds 20
        }
        catch {
            Write-Warning "Could not remove smoke temp directory: $($_.Exception.Message)"
        }
    }
}

Write-Host "Launcher deploy cleanup smoke: PASS=$pass FAIL=$fail"
if ($fail -gt 0) { exit 1 }
Write-Host "Launcher deploy cleanup regression: PASS"
exit 0
