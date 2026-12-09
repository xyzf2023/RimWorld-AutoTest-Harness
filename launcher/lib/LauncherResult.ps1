Set-StrictMode -Version 2.0

# Read-only completion validation. Loading this file never starts a process or
# touches a profile. The caller owns diagnostics and the final exit code.
function Get-HarnessResultField {
    param($Object, [string]$Name, [string]$Location)

    if ($null -eq $Object -or $Object -isnot [pscustomobject]) {
        throw "$Location must be a JSON object."
    }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) {
        throw "$Location.$Name is required."
    }
    # Preserve nested arrays, including empty and single-element arrays.
    return ,$property.Value
}

function Read-HarnessResultObject {
    param([string]$Path)

    $name = [IO.Path]::GetFileName($Path)
    try {
        $raw = [IO.File]::ReadAllText($Path, [Text.Encoding]::UTF8)
    }
    catch {
        throw ("$name could not be read: " + $_.Exception.Message)
    }
    if (-not $raw.TrimStart().StartsWith('{')) {
        throw "$name must contain a JSON object."
    }
    try {
        $value = ConvertFrom-Json -InputObject $raw -ErrorAction Stop
    }
    catch {
        # Do not copy raw JSON (or parser excerpts) into launcher diagnostics.
        throw "$name is not valid JSON."
    }
    if ($null -eq $value -or $value -isnot [pscustomobject]) {
        throw "$name must contain a JSON object."
    }
    return $value
}

function Read-HarnessCompletion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$RunDirectory,
        [Parameter(Mandatory = $true)]
        [string]$ExpectedRunId,
        [string[]]$ExpectedCaseIds = @()
    )

    # The launcher's -All branch supplies an empty pipeline, which binds as
    # null in Windows PowerShell. Normalize before using Count in strict mode.
    if ($null -eq $ExpectedCaseIds) { $ExpectedCaseIds = @() }

    $complete = Read-HarnessResultObject -Path (Join-Path $RunDirectory 'RunComplete.json')
    $result = Read-HarnessResultObject -Path (Join-Path $RunDirectory 'Result.json')
    foreach ($entry in @(
        @{ Object = $complete; Name = 'RunComplete.json' },
        @{ Object = $result; Name = 'Result.json' }
    )) {
        $version = Get-HarnessResultField $entry.Object 'protocolVersion' $entry.Name
        if (($version -isnot [int] -and $version -isnot [long]) -or $version -ne 1) {
            throw "$($entry.Name).protocolVersion must be the integer 1."
        }
        $id = Get-HarnessResultField $entry.Object 'runId' $entry.Name
        if ($id -isnot [string] -or $id -cne $ExpectedRunId) {
            throw "$($entry.Name).runId does not match the requested run."
        }
    }

    $completed = Get-HarnessResultField $complete 'completed' 'RunComplete.json'
    if ($completed -isnot [bool] -or -not $completed) {
        throw 'RunComplete.json.completed must be true.'
    }
    $resultFile = Get-HarnessResultField $complete 'resultFile' 'RunComplete.json'
    if ($resultFile -isnot [string] -or $resultFile -cne 'Result.json') {
        throw 'RunComplete.json.resultFile must be Result.json.'
    }

    $aborted = Get-HarnessResultField $result 'aborted' 'Result.json'
    if ($aborted -isnot [bool]) {
        throw 'Result.json.aborted must be a boolean.'
    }
    $summary = Get-HarnessResultField $result 'summary' 'Result.json'
    $counts = @{}
    foreach ($name in @('total', 'pass', 'fail', 'error', 'skip', 'unsupported')) {
        $count = Get-HarnessResultField $summary $name 'Result.json.summary'
        if (($count -isnot [int] -and $count -isnot [long]) -or $count -lt 0 -or $count -gt [int]::MaxValue) {
            throw "Result.json.summary.$name must be a non-negative Int32."
        }
        $counts[$name] = [long]$count
    }

    $cases = Get-HarnessResultField $result 'cases' 'Result.json'
    if ($cases -isnot [array] -or $cases.Count -eq 0) {
        throw 'Result.json.cases must be a non-empty JSON array; zero-case runs cannot succeed.'
    }
    $actual = @{ pass = 0L; fail = 0L; error = 0L; skip = 0L; unsupported = 0L }
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $expected = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($caseId in $ExpectedCaseIds) { [void]$expected.Add($caseId) }
    foreach ($caseResult in $cases) {
        $caseId = Get-HarnessResultField $caseResult 'caseId' 'Result.json.cases[]'
        if ($caseId -isnot [string] -or [string]::IsNullOrWhiteSpace($caseId)) {
            throw 'Result.json.cases[].caseId must be a non-empty string.'
        }
        if (-not $seen.Add($caseId)) {
            throw 'Result.json.cases contains duplicate case IDs.'
        }
        $status = Get-HarnessResultField $caseResult 'status' 'Result.json.cases[]'
        if ($status -isnot [string] -or $status -cnotin @('PASS', 'FAIL', 'ERROR', 'SKIP', 'UNSUPPORTED')) {
            throw 'Result.json.cases[].status must be PASS, FAIL, ERROR, SKIP or UNSUPPORTED.'
        }
        $actual[$status.ToLowerInvariant()]++
        if ($expected.Count -gt 0 -and -not $expected.Contains($caseId)) {
            throw 'Result.json.cases contains a case outside the targeted request.'
        }
    }
    if ($counts.total -ne $cases.Count) {
        throw 'Result.json.summary.total does not match the case array length.'
    }
    foreach ($name in $actual.Keys) {
        if ($counts[$name] -ne $actual[$name]) {
            throw "Result.json.summary.$name does not match the case statuses."
        }
    }
    if (-not $aborted -and $expected.Count -gt 0) {
        foreach ($caseId in $ExpectedCaseIds) {
            if (-not $seen.Contains($caseId)) {
                throw 'Result.json.cases is missing a targeted case.'
            }
        }
    }

    # Exit 0 retains v1's no-FAIL/ERROR semantics, including SKIP/UNSUPPORTED.
    # An aborted run can never succeed even when FAIL/ERROR counts are zero.
    $exitCode = if ($aborted -or $counts.fail -gt 0 -or $counts.error -gt 0) { 1 } else { 0 }
    $blocker = $null
    foreach ($item in $cases) {
        if ($item.status -cnotin @('FAIL','ERROR')) { continue }
        $primary = $item
        if ($item.PSObject.Properties['primaryFailure'] -and $null -ne $item.primaryFailure) {
            $primary = $item.primaryFailure
            if ($primary.caseId -cne $item.caseId -or $primary.status -cnotin @('FAIL','ERROR')) {
                throw 'Invalid case primary failure identity.'
            }
        }
        $stage = if ($primary.PSObject.Properties['stage'] -and $primary.stage) { [string]$primary.stage } else { 'caseExecution' }
        $cause = if ($primary.PSObject.Properties['message'] -and $primary.message) { [string]$primary.message } else { [string]$primary.status }
        $receipts = if ($item.PSObject.Properties['stageReceipts'] -and $item.stageReceipts -is [array]) { $item.stageReceipts }
        $blocker = [pscustomobject]@{ stage=$stage; cause=$cause; caseId=$item.caseId; receipts=$receipts }
        break
    }
    if (!$blocker -and $aborted) {
        $reason = if ($result.PSObject.Properties['abortReason'] -and $result.abortReason) { $result.abortReason } else { 'Run aborted' }
        $blocker = [pscustomobject]@{ stage='caseExecution'; cause=$reason; caseId=$null; receipts=$null }
    }
    return [pscustomobject]@{ Result = $result; ExitCode = $exitCode; Blocker=$blocker }
}
