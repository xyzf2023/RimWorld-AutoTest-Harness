#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('fast','static','extended','offline-all')][string]$Suite = 'fast',
    [switch]$ListOnly,
    [string]$InputsFile = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'helpers/test-inventory.ps1')
$entries = @(Get-TestInventory)
if ($ListOnly) {
    foreach ($category in @('fast','static','extended','live','utility')) {
        $items = @($entries | Where-Object category -eq $category | Sort-Object path)
        Write-Host "[$category] $($items.Count)"
        foreach ($item in $items) { Write-Host "  $($item.path) — $($item.reason)" }
    }
    Write-Host "总计 $($entries.Count)；offline-all 仅包含 fast + static + extended。"
    exit 0
}
. (Join-Path $PSScriptRoot '../launcher/lib/HarnessStorage.ps1')
# 沿用绑定盘身份、空间、写权限和重解析点检查；禁止继承环境变量改写数据根目录。
if ($env:RATH_DATA_ROOT -or $env:RATH_RECORDS_ROOT) { throw '离线套件必须使用本机已绑定测试盘，请移除 RATH_DATA_ROOT/RATH_RECORDS_ROOT 覆盖。' }
$config = Get-HarnessStorageConfiguration
if ([string]::IsNullOrWhiteSpace($config.DataRoot)) { throw '请先通过 launcher/configure-storage.ps1 绑定专用测试数据目录。' }
$task = Join-Path (Get-HarnessTaskRoot 'offline-checks') ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($task)
$inputs = if ($InputsFile) { Get-Content -LiteralPath $InputsFile -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
$selected = @(Select-OfflineTests -Entries $entries -Suite $Suite)
foreach ($key in $inputs.Keys) {
    if ($key -notin $selected.path -or $inputs[$key] -isnot [System.Collections.IDictionary]) {
        throw "输入只能为当前套件中的脚本提供参数对象：$key"
    }
}
$results = [Collections.Generic.List[object]]::new()
$total = [Diagnostics.Stopwatch]::StartNew()
$shell = Join-Path $PSHOME 'pwsh.exe'
$dispatch = @'
& $args[0] -Script $args[1] -Arguments @($args | Select-Object -Skip 2)
exit $LASTEXITCODE
'@
Write-Host "离线套件 $Suite：$($selected.Count) 项，串行执行；证据目录 $task"
foreach ($item in $selected) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $exitCode = 1
    $status = 'FAIL'
    $message = ''
    $scriptPath = Join-Path $PSScriptRoot $item.path
    $name = [IO.Path]::GetFileNameWithoutExtension($item.path)
    $output = Join-Path $task $name
    try {
        # 每项执行前复核数据盘，交给 invoke-check 为子进程设置专用 TEMP/TMP。
        $null = Get-HarnessTaskRoot 'checks'
        $parameters = @{}
        if ($item.PSObject.Properties['parameters']) {
            foreach ($property in $item.parameters.PSObject.Properties) {
                $parameters[$property.Name] = ([string]$property.Value).Replace('{output}',$output).Replace('{repo}',(Split-Path $PSScriptRoot -Parent))
            }
        }
        if ($inputs.ContainsKey($item.path)) {
            foreach ($key in $inputs[$item.path].Keys) { $parameters[$key] = $inputs[$item.path][$key] }
        }
        $tokens = $null; $errors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$tokens,[ref]$errors)
        if ($errors.Count) { throw $errors[0] }
        $declared = if ($ast.ParamBlock) { @($ast.ParamBlock.Parameters) } else { @() }
        foreach ($parameter in $declared) {
            $parameterName = $parameter.Name.VariablePath.UserPath
            if ($parameter.Extent.Text -match '(?i)Mandatory(?:\s*=\s*\$true)?\s*[\),]' -and
                -not $parameters.ContainsKey($parameterName)) {
                $status = 'BLOCKED'
                throw "缺少必填输入 -$parameterName；请用 -InputsFile 提供离线夹具参数。"
            }
        }
        $arguments = @()
        foreach ($key in $parameters.Keys) {
            if ($key -notin @($declared | ForEach-Object { $_.Name.VariablePath.UserPath })) { throw "未知脚本参数：$key" }
            if ($parameters[$key] -isnot [string]) { throw "参数值须为路径或文本字符串：$key" }
            if ($key -in @('Output','OutputDirectory','OutputFile')) {
                Assert-HarnessDataOutputPath ([string]$parameters[$key]) $config.RunsRoot
            }
            $arguments += "-$key"
            $arguments += [string]$parameters[$key]
        }
        Write-Host "[RUN] $($item.path)"
        # 包装器单独运行，脚本的 exit 和程序集加载不会污染下一项检查。
        & $shell -NoProfile -NonInteractive -CommandWithArgs $dispatch (Join-Path $PSScriptRoot 'invoke-check.ps1') $scriptPath @arguments *> (Join-Path $task "$name.log")
        $exitCode = $LASTEXITCODE
        $status = if ($exitCode -eq 0) { 'PASS' } else { 'FAIL' }
    } catch { $message = $_.Exception.Message }
    $row = [pscustomobject]@{ script=$item.path; status=$status; exitCode=$exitCode; seconds=[Math]::Round($watch.Elapsed.TotalSeconds,3); message=$message }
    $results.Add($row)
    Write-Host "[$status] $($item.path) exit=$exitCode $($row.seconds)s $message"
}
$failed = @($results | Where-Object status -ne 'PASS').Count
$report = [ordered]@{ suite=$Suite; startedAtUtc=[DateTime]::UtcNow.Subtract($total.Elapsed).ToString('o'); seconds=[Math]::Round($total.Elapsed.TotalSeconds,3); passed=$results.Count-$failed; failedOrBlocked=$failed; results=@($results.ToArray()) }
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $task 'summary.json') -Encoding utf8
Write-Host "总计 $($results.Count)：PASS=$($results.Count-$failed) FAIL/BLOCKED=$failed，$($report.seconds)s；$task\summary.json"
if ($failed) { exit 1 }
exit 0
