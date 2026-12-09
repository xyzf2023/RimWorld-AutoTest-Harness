#requires -Version 7
param(
    [Parameter(Mandatory)][string]$ControllerExe,
    [Parameter(Mandatory)][string]$ReaderEvidence,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ControllerExe).Path
$readerPath = (Resolve-Path -LiteralPath $ReaderEvidence).Path
$samples = ([IO.File]::ReadAllText($readerPath) | ConvertFrom-Json -AsHashtable).samples
foreach ($name in 'live','liveAfter','liveZero','dead','bystander','missing','deadReentry','deadFault') {
    if (!$samples[$name]) { throw "Missing Core sample: $name" }
}
$dir = [IO.Directory]::CreateDirectory((Join-Path $Output ('xml-' + [guid]::NewGuid().ToString('N')))).FullName
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$ns = 'RimWorldAutoTestHarness.Controller'
$json = $assembly.GetType("$ns.Bridge.JsonValue",$true)
$parser = $assembly.GetType("$ns.TestPlans.TestPlanParser",$true)
$validator = $assembly.GetType("$ns.TestPlans.TestPlanValidator",$true)
$contextType = $assembly.GetType("$ns.TestPlans.TestPlanContext",$true)
$flags = [Reflection.BindingFlags]'Static,Public,NonPublic'
$verify = $assembly.GetType("$ns.TestPlans.Steps.PawnCapacityTestPlanStep",$true).GetMethod('Verify',$flags)
$execute = $assembly.GetType("$ns.TestPlans.Steps.StepExecutors",$true).GetMethod('ExecuteAsync',$flags)
$checks = [Collections.Generic.List[object]]::new()

function Test-Case([string]$Name, [string]$Expected, [scriptblock]$Action) {
    $observed = $null
    try {
        $observed = & $Action
        $outcome = 'pass'
    } catch {
        $failure = $_.Exception.GetBaseException()
        $observed = $failure.Message
        $outcome = if ($null -ne $failure.Kind) { $failure.Kind.ToString() } else { $failure.GetType().Name }
    }
    $checks.Add([ordered]@{name=$Name; expected=$Expected; outcome=$outcome; matched=($outcome -ceq $Expected); observed=$observed})
}

function Read-Steps([string]$Name, [string]$Xml) {
    $path = Join-Path $dir "$Name.xml"
    [IO.File]::WriteAllText($path, ('<TestPlan version="1"><TestCase id="Capacity"><Act>{0}</Act></TestCase></TestPlan>' -f $Xml))
    $plan = $parser::Parse($path)
    $validator::Validate($plan)
    $plan.Cases[0].Act
}
function Convert-Sample($Shape) {
    $json::Parse((ConvertTo-Json -InputObject $Shape -Compress -Depth 10)).AsObject()
}
function Confirm-Sample($Shape, $Request) {
    $value = Convert-Sample $Shape
    $null = $verify.Invoke($null, @($value, $Request.pawnId, $Request.mapId, $Request.capacityDef))
    $value
}
function Invoke-Step($Step, $Context) {
    $task = $execute.Invoke($null, @($null, $Context, $Step, [Threading.CancellationToken]::None))
    $task.GetAwaiter().GetResult().ToJsonString() | ConvertFrom-Json -AsHashtable
}

$example = Join-Path $PSScriptRoot '../examples/testplans/pawn-capacity.xml'
Test-Case example pass {
    $response = & $exe test-plan-validate --file $example
    if ($LASTEXITCODE -ne 0) { throw ($response -join ' ') }
    $response | ConvertFrom-Json -AsHashtable
}
$read = '<ReadPawnCapacity pawn="Thing_21" capacityDef="Consciousness" mapId="Map_1" result="sample"/>'
foreach ($attribute in 'pawn="Thing_21"','capacityDef="Consciousness"','result="sample"') {
    Test-Case ('missing-' + $attribute.Split('=')[0]) ValidationError {
        $null = Read-Steps ('invalid-' + $attribute.Split('=')[0]) $read.Replace($attribute,'')
    }
}
Test-Case no-transport CapabilityMissing {
    $step = Read-Steps minimal $read.Replace('mapId="Map_1"','')
    Invoke-Step $step ([Activator]::CreateInstance($contextType))
}
Test-Case wrong-selector-type StepError {
    $step = Read-Steps 'wrong-selector-type' $read.Replace('capacityDef="Consciousness"','capacityDef="$bad"')
    $context = [Activator]::CreateInstance($contextType)
    $context.SetResult('bad',$false,$null)
    Invoke-Step $step $context
}

# 这里仅替代传输；回包核验、用例结果登记及 XML 断言执行均调用构建出的 Controller。
foreach ($captureName in 'live','liveAfter','liveZero','dead','bystander') {
    Test-Case "reply-$captureName" pass {
        $sample = Confirm-Sample $samples[$captureName] $samples[$captureName]
        $sample.ToJsonString() | ConvertFrom-Json -AsHashtable
    }
}
Test-Case missing-def SemanticVerificationFailed { Confirm-Sample $samples.missing $samples.missing }
Test-Case dead-reentry SemanticVerificationFailed { Confirm-Sample $samples.deadReentry $samples.deadReentry }
Test-Case dead-fault SemanticVerificationFailed { Confirm-Sample $samples.deadFault $samples.deadFault }
$invalid = [ordered]@{
    otherPawn=@{pawnId=$samples.bystander.pawnId}; otherMap=@{mapId='Map_99'}; otherDef=@{capacityDef='Moving'}
    missingGame=@{gameId=$null}; invalidTick=@{gameTick=-1}; numericString=@{level='0'}
    missingSource=@{source=$null}; hediffAsFinal=@{source='Hediff.Severity'}
    nullLevel=@{level=$null}; falseDeathZero=@{dead=$true; level=1}; insufficientZero=@{state='insufficient'; level=0}
}
foreach ($key in $invalid.Keys) {
    Test-Case "reject-$key" SemanticVerificationFailed {
        $copy = $samples.live + @{}
        foreach ($field in $invalid[$key].Keys) { $copy[$field] = $invalid[$key][$field] }
        Confirm-Sample $copy $samples.live
    }
}

function Test-Range([string]$Name, [string]$Source, [string]$Min, [string]$Max, [string]$Expected) {
    $step = Read-Steps $Name ('<AssertNumberInRange actual="$sample.level" min="{0}" max="{1}"/>' -f $Min,$Max)
    $context = [Activator]::CreateInstance($contextType)
    $context.SetResult('sample',(Confirm-Sample $samples[$Source] $samples[$Source]),'ReadPawnCapacity')
    Test-Case $Name $Expected { Invoke-Step $step $context }
}
Test-Range initial live 0.75 0.75 pass
Test-Range independent-source liveAfter 0.5 0.5 pass
Test-Range bystander bystander 1 1 pass
Test-Range dead dead 0 0 pass
Test-Range living-zero liveZero 0 0 pass
Test-Range bystander-as-target bystander 0.5 0.75 AssertionFailed

$domain = Read-Steps domain '<AssertSnapshotDomain before="$before" after="$after"/>'
function Test-Domain([string]$Name, $Before, $After, [string]$Expected) {
    $context = [Activator]::CreateInstance($contextType)
    $context.SetResult('before',(Confirm-Sample $Before $Before),'ReadPawnCapacity')
    $context.SetResult('after',(Confirm-Sample $After $After),'ReadPawnCapacity')
    Test-Case $Name $Expected { Invoke-Step $domain $context }
}
Test-Domain same-game $samples.live $samples.liveAfter pass
Test-Domain other-pawn $samples.live $samples.bystander AssertionFailed
Test-Domain reversed-time $samples.liveAfter $samples.live AssertionFailed
foreach ($field in 'gameId','mapId','capacityDef') {
    $after = $samples.liveAfter + @{}
    $after[$field] = switch ($field) { gameId { [guid]::NewGuid().ToString('N') } mapId { 'Map_99' } capacityDef { 'Moving' } }
    Test-Domain "changed-$field" $samples.live $after AssertionFailed
}

$failed = @($checks | Where-Object { !$_.matched })
$report = [ordered]@{gameStarted=$false; transport='none'; controller=$exe; controllerSha256=(Get-FileHash $exe).Hash
    readerSha256=(Get-FileHash $readerPath).Hash; hostVersion=$PSVersionTable.PSVersion.ToString()
    passed=$checks.Count-$failed.Count; total=$checks.Count; checks=$checks}
[IO.File]::WriteAllText((Join-Path $dir 'summary.json'), ($report | ConvertTo-Json -Depth 10))
Write-Host "N12 Controller $($report.passed)/$($report.total) $dir"
if ($failed.Count) { throw "Unexpected outcomes: $($failed.name -join ', ')" }
