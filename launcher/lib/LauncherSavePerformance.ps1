function Initialize-HarnessSavePerformanceInputs([string]$RunDirectory, [IO.FileInfo]$Save, [string]$ModsConfig, [string]$SourceConfigHash) {
    $saves = Join-Path $RunDirectory 'Profile\Saves'
    $copied = @(Copy-PoolInputFiles $Save.DirectoryName $saves @($Save) -Append -PassThru)[0]
    $saveStem = 'HarnessSavePerformance'
    $runSave = Join-Path $saves "$saveStem.rws"
    $copiedPath = Join-Path $saves $copied.Path
    if ($copiedPath -ne $runSave) { [IO.File]::Move($copiedPath, $runSave) }

    $config = Read-HarnessWorkshopXml $ModsConfig
    Add-HarnessProfilingMods $config
    $config.Save($ModsConfig)
    $inputRecord = [ordered]@{
        sourceSaveName=$Save.Name; saveName=$saveStem; saveBytes=$copied.Length; saveSha256=$copied.Sha256
        sourceModsConfigSha256=$SourceConfigHash; effectiveModsConfigSha256=(Get-FileSha256 $ModsConfig)
        activePackageIds=@($config.SelectNodes('/ModsConfigData/activeMods/li') | ForEach-Object { $_.InnerText.Trim() })
    }
    Write-PoolSyncDocument (Join-Path $RunDirectory 'SavePerfInputs.json') $inputRecord
    Set-HarnessRunSummary ([IO.Path]::GetFileName($RunDirectory)) @{savePerformanceInputs=$inputRecord}
}

function Get-HarnessSavePerformanceMeasurement([string]$RunDirectory, [string]$Controller, $Inputs, [switch]$Deep) {
    $mode = if ($Deep) { 'instrumented' } else { 'baseline' }
    try {
        $arguments = @('--run-dir',$RunDirectory,'--discover-timeout','10','profile-save','--save-name',$Inputs.saveName)
        if ($Deep) { $arguments += '--deep-save-profile' }
        $raw = & $Controller @arguments | Out-String
        $capture = $raw | ConvertFrom-Json -ErrorAction Stop
        if ($LASTEXITCODE -ne 0 -or (Get-OptionalProp $capture 'status') -cnotin @('complete','blocked') -or
            (Get-OptionalProp $capture 'mode') -cne $mode) {
            $message = Get-OptionalProp $capture 'message'
            if ($null -eq $message) { $message = "Controller did not return a save performance report (exit=$LASTEXITCODE)." }
            throw $message
        }
        foreach ($phase in $capture.phases) {
            if ($phase.status -eq 'complete' -and ($phase.capture.activeModPackageIds -join ';') -ine ($Inputs.activePackageIds -join ';')) {
                $phase.status = 'blocked'
                $phase.reason = 'runtime_mod_order_differs_from_snapshot'
                $capture.status = 'blocked'
                if (!$capture.reason) { $capture.reason = $phase.reason }
            }
        }
        return $capture
    } catch {
        return [pscustomobject]@{mode=$mode; status='blocked'; reason=$_.Exception.Message; phases=@()}
    }
}

function Invoke-HarnessSavePerformance([string]$RunDirectory, [string]$Controller, [string]$ProfileConfigSha256, [string]$ExecutionMode = 'Standard', [string]$LaunchMode = 'NoWindow', [switch]$Deep) {
    $null = Get-HarnessModeRunsRoot -ExecutionMode $ExecutionMode -ReadOnly
    $evidencePrefix = if ($ExecutionMode -eq 'Lightweight') { 'lightweight/runs' } else { 'runs' }
    $inputs = Read-HarnessResultObject (Join-Path $RunDirectory 'SavePerfInputs.json')
    $id = [IO.Path]::GetFileName($RunDirectory)
    $run = Read-HarnessRunSummary $id
    $baseline = Get-HarnessSavePerformanceMeasurement $RunDirectory $Controller $inputs
    $report = [ordered]@{
        version=2; runId=$id; gameVersion=$run.gameVersion; gameFingerprint=$run.gameFingerprint
        launchMode=$LaunchMode; input=$inputs; profileConfigSha256=$ProfileConfigSha256; dependencies=$run.dependencies
        status=$baseline.status; reason=$baseline.reason; measurement=$baseline; deepRequested=[bool]$Deep; deepMeasurement=$null
    }
    $null = Get-HarnessModeRunsRoot -ExecutionMode $ExecutionMode -ReadOnly
    $reportPath = Join-Path $RunDirectory 'SavePerfReport.json'
    # 先写入基线再开始插桩，保留已经取得的实机证据。
    if ($Deep -and $baseline.status -eq 'complete') {
        $report.status = 'deep_pending'
        Write-PoolSyncDocument $reportPath $report -Depth 18
        Set-HarnessRunSummary $id @{savePerformanceStatus=$report.status; savePerformanceEvidence="$evidencePrefix/$id/SavePerfReport.json"}
        Write-Host '[Harness Launcher] Baseline saved. Starting bounded method profiling.'
        $report.deepMeasurement = Get-HarnessSavePerformanceMeasurement $RunDirectory $Controller $inputs -Deep
        $report.status = $report.deepMeasurement.status
        $report.reason = $report.deepMeasurement.reason
    }
    $null = Get-HarnessModeRunsRoot -ExecutionMode $ExecutionMode -ReadOnly
    Write-PoolSyncDocument $reportPath $report -Depth 18
    Set-HarnessRunSummary $id @{savePerformanceStatus=$report.status; savePerformanceCause=$report.reason; savePerformanceEvidence="$evidencePrefix/$id/SavePerfReport.json"}

    $lines = @('# Save performance', '', "Run $id | $($run.gameVersion) | $LaunchMode", '', "Status $($report.status)")
    if ($report.reason) { $lines += @('', ([string]$report.reason -replace '\r?\n', ' ')) }
    foreach ($capture in @($baseline, $report.deepMeasurement)) {
        if ($null -eq $capture) { continue }
        $lines += @('', ('## ' + $capture.mode), '', '| Speed | Status | Frames | Mean frame (ms) | P95 (ms) | FPS | TPS | Ticks advanced |',
            '| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |')
        foreach ($phase in $capture.phases) {
            $summary = Get-OptionalProp $phase.window 'summary'
            $metrics = Get-OptionalProp $phase.window 'saveMetrics'
            $values = foreach ($value in @($phase.speed,$phase.status,(Get-OptionalProp $summary 'sampleCount'),
                    (Get-OptionalProp $summary 'meanMs'),(Get-OptionalProp $summary 'p95Ms'),(Get-OptionalProp $metrics 'fps'),
                    (Get-OptionalProp $metrics 'tps'),(Get-OptionalProp $metrics 'ticksAdvanced'))) {
                if ($null -eq $value) { '-' }
                elseif ($value -is [double]) { $value.ToString('0.00',[Globalization.CultureInfo]::InvariantCulture) }
                else { $value }
            }
            $lines += '| ' + ($values -join ' | ') + ' |'
        }
    }
    [IO.File]::WriteAllLines((Join-Path $RunDirectory 'SavePerfSummary.md'), [string[]]$lines, [Text.UTF8Encoding]::new($false))
    Write-Host "[Harness Launcher] Save performance $($report.status): $reportPath"
    return $report
}
