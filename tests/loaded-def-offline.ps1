#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [string]$Output = (Join-Path $PSScriptRoot '..\runs')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$evidence = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$reader = Get-Content -LiteralPath $evidence -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
if ($reader.source -cne 'offline-production-reader-with-verse-stubs' -or
    $reader.failed -ne 0 -or $reader.gameStarted -ne $false) { throw 'Expected successful offline reader evidence.' }

$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('loaded-def-' + [guid]::NewGuid().ToString('N')))).FullName
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$ns = 'RimWorldAutoTestHarness.Controller'
$parser = $assembly.GetType("$ns.TestPlans.TestPlanParser", $true)
$validator = $assembly.GetType("$ns.TestPlans.TestPlanValidator", $true)
$json = $assembly.GetType("$ns.Bridge.JsonValue", $true)
$flags = [Reflection.BindingFlags]'NonPublic,Public,Static'
$verify = $assembly.GetType("$ns.TestPlans.LoadedDefEvidence", $true).GetMethod('Verify', $flags)
$execute = $assembly.GetType("$ns.TestPlans.Steps.StepExecutors", $true).GetMethod('ExecuteAsync', $flags)
$contextType = $assembly.GetType("$ns.TestPlans.TestPlanContext", $true)
$cases = [Collections.Generic.List[object]]::new()

function Test-Case([string]$Name, [string]$Expected, [scriptblock]$Action) {
    try {
        $observed = & $Action
        $matched = $Expected -ceq 'pass'
    } catch {
        $errorCause = $_.Exception.GetBaseException()
        $observed = @{ type=$errorCause.GetType().Name; message=$errorCause.Message }
        $matched = $Expected -ceq $observed.type
    }
    $cases.Add([ordered]@{name=$Name; expected=$Expected; matched=$matched; observed=$observed})
    if (!$matched) { Write-Host "FAIL $Name $($observed | ConvertTo-Json -Depth 4 -Compress)" }
}

function Confirm-Reply($Sample, $Request) {
    $value = $json::Parse((ConvertTo-Json -InputObject $Sample -Depth 12 -Compress)).AsObject()
    $null = $verify.Invoke($null, @($value, $Request.defType, $Request.defName, [string[]]$Request.fields))
    $Sample.status
}

$captures = @{}
foreach ($case in $reader.cases) {
    if ($null -eq $case.sample -or $null -eq $case.request) { continue }
    $captures.Add($case.name, $case)
    Test-Case "reader-$($case.name)" pass { Confirm-Reply $case.sample $case.request }
}
foreach ($name in 'known-job','same-name-thing','same-name-hediff','optional-disabled','recipe-reference','research-list') {
    if (!$captures.ContainsKey($name)) { throw "Missing reader capture: $name" }
}

function Test-ChangedReply([string]$Name, [string]$Source, [scriptblock]$Edit) {
    $capture = $captures[$Source]
    $reply = $capture.sample | ConvertTo-Json -Depth 12 | ConvertFrom-Json -AsHashtable
    & $Edit
    Test-Case $Name SemanticException { Confirm-Reply $reply $capture.request }
}

Test-ChangedReply wrong-echoed-type known-job { $reply.defType = 'ThingDef' }
Test-ChangedReply wrong-echoed-name known-job { $reply.defName = 'DifferentJob' }
Test-ChangedReply static-source known-job { $reply.source = 'XML' }
Test-ChangedReply owner-missing known-job { $reply.packageId = $null }
Test-ChangedReply actual-type-missing known-job { $reply.actualType = '' }
Test-ChangedReply truncated-fields known-job { $reply.fields.Remove('driverClass') }
Test-ChangedReply unsolicited-field known-job { $reply.fields.extra = $reply.fields.driverClass }
Test-ChangedReply driver-with-empty-type known-job { $reply.fields.driverClass.value = '' }
Test-ChangedReply unauthorized-labeled-as-missing unauthorized-field { $reply.fields.label.status = 'fieldNotFound' }
Test-ChangedReply null-list-labeled-as-absent null-reference-list { $reply.fields.prerequisites.status = 'fieldNotFound' }
Test-ChangedReply unresolved-reference-carries-value null-reference { $reply.fields.researchPrerequisite.value = 'Basic' }
Test-ChangedReply wrong-reference-family research-list { $reply.fields.prerequisites.value[0].defType = 'ThingDef' }
Test-ChangedReply missing-reference-identity research-list { $reply.fields.prerequisites.value[0].packageId = '' }
Test-ChangedReply indeterminate-claimed-absent optional-disabled { $reply.status = 'insufficientSample' }
Test-ChangedReply ambiguous-claimed-absent optional-disabled { $reply.status = 'ambiguousIdentity' }
Test-ChangedReply missing-claimed-present optional-disabled { $reply.exists = $true }
Test-ChangedReply missing-with-actual-type optional-disabled { $reply.actualType = 'Verse.ThingDef' }
Test-ChangedReply missing-with-package optional-disabled { $reply.packageId = 'fixture.content' }
Test-Case unsupported-type-claimed-absent SemanticException {
    $source = $captures['optional-disabled']
    $reply = $source.sample | ConvertTo-Json -Depth 12 | ConvertFrom-Json -AsHashtable
    $request = $source.request | ConvertTo-Json -Depth 12 | ConvertFrom-Json -AsHashtable
    $request.defType = $reply.defType = 'MapDef'
    Confirm-Reply $reply $request
}

function Read-CaseXml([string]$Name, [string]$Step) {
    $path = Join-Path $dir "$Name.xml"
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="{0}"><Act>{1}</Act></TestCase></TestPlan>' -f $Name,$Step))
    $plan = $parser::Parse($path)
    $validator::Validate($plan)
    $plan
}

function Test-Xml([string]$Name, [string]$Attributes, [string]$Expected) {
    Test-Case $Name $Expected {
        $null = Read-CaseXml $Name ('<ReadLoadedDef {0} result="sample"/>' -f $Attributes)
        'valid'
    }
}

Test-Xml minimal 'defType="ThingDef" defName="Steel"' pass
Test-Xml multiple-fields 'defType="RecipeDef" defName="Fixture" fields="recipeUsers, researchPrerequisites"' pass
Test-Xml no-type 'defName="Steel"' TestPlanException
Test-Xml no-name 'defType="ThingDef"' TestPlanException
Test-Xml unknown-attribute 'defType="ThingDef" defName="Steel" xpath="*"' TestPlanException
Test-Xml nested-member 'defType="ThingDef" defName="Steel" fields="thingClass.Name"' TestPlanException
Test-Xml repeated-field 'defType="ThingDef" defName="Steel" fields="recipes,recipes"' TestPlanException
Test-Xml empty-list-item 'defType="RecipeDef" defName="Fixture" fields="recipeUsers,"' TestPlanException

Test-Case example-plan pass {
    $plan = $parser::Parse((Join-Path $repo 'examples/testplans/loaded-def.xml'))
    $validator::Validate($plan)
    'valid'
}

function Test-Assertion([string]$Name, [string]$Capture, [string]$Xml, [string]$Expected) {
    $plan = Read-CaseXml $Name $Xml
    $context = [Activator]::CreateInstance($contextType)
    $sample = $json::Parse((ConvertTo-Json -InputObject $captures[$Capture].sample -Compress -Depth 12)).AsObject()
    $context.SetResult('sample', $sample, 'ReadLoadedDef')
    Test-Case $Name $Expected {
        $result = $execute.Invoke($null, @($null, $context, $plan.Cases[0].Act[0], [Threading.CancellationToken]::None)).GetAwaiter().GetResult()
        if ($result.ToJsonString() -notmatch '"ok":true') { throw 'Expected a successful assertion receipt.' }
        'passed'
    }
}

Test-Assertion correct-reference-family recipe-reference '<AssertEquals actual="$sample.fields.addsHediff.value.defType" expected="HediffDef"/>' pass
Test-Assertion wrong-family-same-name recipe-reference '<AssertEquals actual="$sample.fields.addsHediff.value.defType" expected="ThingDef"/>' TestPlanException
Test-Assertion optional-registered optional-enabled '<AssertTrue value="$sample.exists"/>' pass
Test-Assertion optional-unregistered optional-disabled '<AssertFalse value="$sample.exists"/>' pass
Test-Assertion unknown-is-not-missing database-not-ready '<AssertFalse value="$sample.exists"/>' TestPlanException

# 直接执行已注册的 XML 步骤；没有游戏端能力时不能产生缺失样本。
$step = (Read-CaseXml 'no-runtime' '<ReadLoadedDef defType="JobDef" defName="DoBill" result="job"/>').Cases[0].Act[0]
Test-Case no-runtime CapabilityMissingException {
    $context = [Activator]::CreateInstance($contextType)
    $execute.Invoke($null, @($null, $context, $step, [Threading.CancellationToken]::None)).GetAwaiter().GetResult()
}

$failed = @($cases | Where-Object { !$_.matched })
$report = [ordered]@{
    source='production Controller reply verifier and XML steps on offline reader evidence'
    gameStarted=$false; transport='none'; passed=$cases.Count-$failed.Count; total=$cases.Count
    readerEvidence=$evidence; readerSha256=(Get-FileHash -LiteralPath $evidence).Hash
    controllerSha256=(Get-FileHash -LiteralPath $exe).Hash; cases=$cases
}
$file = Join-Path $dir 'summary.json'
[IO.File]::WriteAllText($file, (ConvertTo-Json -Depth 12 -InputObject $report))
Write-Host "Loaded Def offline: $($report.passed)/$($report.total) $file"
if ($failed.Count) { throw ('Unexpected results: ' + ($failed.name -join ', ')) }
