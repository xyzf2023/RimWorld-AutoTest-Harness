[CmdletBinding()]
param([string]$ControllerExe = "")

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) { $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe" }
if (-not (Test-Path -LiteralPath $ControllerExe)) { throw "Controller executable not found: $ControllerExe" }
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$all=$true;$passCount=0;$failCount=0
function Pass([string]$n){Write-Host "[PASS] $n";$script:passCount++}
function Fail([string]$n,[string]$m){Write-Host "[FAIL] $n";Write-Host "  $m";$script:all=$false;$script:failCount++}
function U($v){if($v -is [Management.Automation.PSObject]){return $v.BaseObject};$v}
function IM($m,$target,[object[]]$Arguments){$a=[object[]]::new($Arguments.Count);for($i=0;$i-lt$Arguments.Count;$i++){$a[$i]=U $Arguments[$i]};U($m.Invoke($target,$a))}

$temp=Join-Path ([IO.Path]::GetTempPath()) ("rath-b31-"+[Guid]::NewGuid().ToString("N"));New-Item -ItemType Directory -Path $temp -Force|Out-Null
try{
 $asm=[Reflection.Assembly]::LoadFrom($ControllerExe)
 $S=[Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::NonPublic
 $I=[Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::NonPublic
 $registryType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry",$true)
 $ledgerType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.MutationLedger",$true)
 $parserType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanParser",$true)
 $validatorType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanValidator",$true)
 $analyzerType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanIsolationAnalyzer",$true)
 $phaseType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.TestPlanPhase",$true)
 $domainType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.MutationDomain",$true)
 $effectType=$asm.GetType("RimWorldAutoTestHarness.Controller.TestPlans.ResourceEffect",$true)
 $registry=U($registryType.GetProperty("Default",$S).GetValue($null,$null));$regs=$registryType.GetProperty("Registrations",$I).GetValue($registry,$null)
 # 只固定具备恢复或所有权能力的集合，普通步骤的合法扩展不影响账本契约。
 $expectedAdapters=@{
  Draft=@('DraftRecoveryAdapter','RestoreCapturedState')
  Pause=@('PauseRecoveryAdapter','RestoreCapturedState')
  EnsureDebugState=@('DebugRuntimeStateRecoveryAdapter','RestoreCapturedState')
  SpawnThing=@('SpawnThingRecoveryAdapter','DestroyCreatedResource')
 }
 $expectedObservers=@{SpawnThing='SpawnThingOwnedResourceObserver'}
 $adapters=@();$observers=@();$names=@{}
 foreach($r0 in $regs){
  $r=U $r0;$name=[string]$r.Spec.ElementName
  if([string]::IsNullOrWhiteSpace($name)-or$names.ContainsKey($name)){throw "Empty or duplicate registration: $name"};$names[$name]=$true
  if($null-eq$r.Spec.Mutation){throw "Missing mutation metadata: $name"}
  if($null-ne$r.RecoveryAdapter){
   $adapters+=$name;$expected=$expectedAdapters[$name]
   if($null-eq$expected-or$r.Spec.Kind.ToString()-ne'Executable'-or$r.RecoveryAdapter.GetType().Name-cne$expected[0]-or
      -not$r.Spec.Mutation.Recovery.HasFlag([Enum]::Parse($r.Spec.Mutation.Recovery.GetType(),$expected[1]))){throw "Invalid recovery contract: $name"}
   foreach($method in @('CaptureAsync','ObserveSuccess','ObserveFailure','RecoverAndVerifyAsync')){
    if($null-eq$r.RecoveryAdapter.GetType().GetMethod($method,$I)){throw "Missing recovery method: $name.$method"}
   }
  }
  if($null-ne$r.OwnedResourceObserver){
   $observers+=$name
   if(-not$expectedObservers.ContainsKey($name)-or$r.Spec.Kind.ToString()-ne'Executable'-or
      $r.OwnedResourceObserver.GetType().Name-cne$expectedObservers[$name]-or
      -not$r.Spec.Mutation.ResourceEffect.HasFlag([Enum]::Parse($effectType,'CreatesHarnessOwned'))-or
      $null-eq$r.OwnedResourceObserver.GetType().GetMethod('ObserveSuccess',$I)){throw "Invalid ownership contract: $name"}
  }
 }
 if($names.Count-gt0-and(($adapters|Sort-Object)-join',')-eq(($expectedAdapters.Keys|Sort-Object)-join',')-and
    (($observers|Sort-Object)-join',')-eq(($expectedObservers.Keys|Sort-Object)-join',')){
  Pass "all $($names.Count) registrations have explicit recovery/ownership seams"
 }else{Fail "registry seams" "adapters=$($adapters-join',') observers=$($observers-join',')"}

 $get=$registryType.GetMethod("Get",$I);$begin=$ledgerType.GetMethod("BeginStep",$I);$succeed=$ledgerType.GetMethod("MarkSucceeded",$I);$failMethod=$ledgerType.GetMethod("MarkFailed",$I);$build=$ledgerType.GetMethod("BuildResult",$I)
 $legacyOwned=@($ledgerType.GetMethods($I)|Where-Object{$_.Name-eq"RecordOwnedResource"-and$_.GetParameters().Count-eq6})[0]
 $ctor=@($ledgerType.GetConstructors($I)|Where-Object{$_.GetParameters().Count-eq1})[0]
 $arrange=[Enum]::Parse($phaseType,"Arrange");$act=[Enum]::Parse($phaseType,"Act");$cleanup=[Enum]::Parse($phaseType,"Cleanup")
 function Reg([string]$n){IM $get $registry ([object[]]@($n))};function Ledger([string]$id){U($ctor.Invoke([object[]]@($id)))}
 function Analyze([string]$name,[string]$xml){$p=Join-Path $temp ($name+".xml");[IO.File]::WriteAllText($p,$xml,(New-Object Text.UTF8Encoding($false)));$plan=IM ($parserType.GetMethod("Parse",$S)) $null ([object[]]@([string]$p));[void](IM ($validatorType.GetMethod("Validate",$S)) $null ([object[]]@($plan)));$a=IM ($analyzerType.GetMethod("Analyze",$S)) $null ([object[]]@($plan,$null));U $a.Cases[0]}

 $pure=Ledger "Pure";$pr=IM $begin $pure ([object[]]@($arrange,1,(Reg "FindPawn")));if($null-eq$pr-and$pure.Mutations.Count-eq0){Pass "PureRead executable stays outside mutation ledger"}else{Fail "PureRead ledger" "count=$($pure.Mutations.Count)"}

 $draftXml=@'
<TestPlan version="1"><TestCase id="D"><Act><Draft pawn="Thing_1" value="true" /></Act></TestCase></TestPlan>
'@
 $draftA=Analyze "draft" $draftXml;$draft=Ledger "Draft";$dr=IM $begin $draft ([object[]]@($act,1,(Reg "Draft")));[void](IM $succeed $draft ([object[]]@($dr)));$draftR=IM $build $draft ([object[]]@($draftA))
 if($dr.RecoveryAdapterAvailable-and$draftR.RecoveryStatus.ToString()-eq"NotAttempted"-and-not$draftR.TrustedAfterCase){Pass "adapter availability alone still cannot fabricate proof"}else{Fail "adapter is not proof" "status=$($draftR.RecoveryStatus) trusted=$($draftR.TrustedAfterCase)"}

 $fl=Ledger "Failed";$fr=IM $begin $fl ([object[]]@($act,1,(Reg "Draft")));[void](IM $failMethod $fl ([object[]]@($fr)));if($fr.Outcome.ToString()-eq"FailedPossiblyMutated"){Pass "failed mutating step remains FailedPossiblyMutated"}else{Fail "failed mutation" "$($fr.Outcome)"}

 $loadXml=@'
<TestPlan version="1"><TestCase id="L"><Act><StepTicks ticks="1" /></Act><Cleanup><LoadScenario name="B" /></Cleanup></TestCase></TestPlan>
'@
 $loadA=Analyze "load" $loadXml;$load=Ledger "Load";$tick=IM $begin $load ([object[]]@($act,1,(Reg "StepTicks")));[void](IM $succeed $load ([object[]]@($tick)));$lr=IM $begin $load ([object[]]@($cleanup,1,(Reg "LoadScenario")));[void](IM $succeed $load ([object[]]@($lr)));$loadR=IM $build $load ([object[]]@($loadA))
 if($load.CurrentEpoch-eq1-and$tick.Outcome.ToString()-eq"SupersededByBaseline"-and$loadR.TrustedAfterCase){Pass "LoadScenario still supersedes prior game mutation"}else{Fail "load boundary" "epoch=$($load.CurrentEpoch) tick=$($tick.Outcome) trusted=$($loadR.TrustedAfterCase)"}

 $lf=Ledger "LoadFail";$tf=IM $begin $lf ([object[]]@($act,1,(Reg "StepTicks")));[void](IM $succeed $lf ([object[]]@($tf)));$bad=IM $begin $lf ([object[]]@($cleanup,1,(Reg "LoadScenario")));[void](IM $failMethod $lf ([object[]]@($bad)));$lfR=IM $build $lf ([object[]]@($loadA))
 if($lf.CurrentEpoch-eq0-and$bad.Outcome.ToString()-eq"FailedPossiblyMutated"-and-not$lfR.TrustedAfterCase){Pass "failed baseline replacement never upgrades trust"}else{Fail "failed load" "epoch=$($lf.CurrentEpoch) trusted=$($lfR.TrustedAfterCase)"}

 $slXml=@'
<TestPlan version="1"><TestCase id="SL"><Act><SaveScenario name="E" /></Act><Cleanup><LoadScenario name="B" /></Cleanup></TestCase></TestPlan>
'@
 $slA=Analyze "sl" $slXml;$sl=Ledger "SL";$save=IM $begin $sl ([object[]]@($act,1,(Reg "SaveScenario")));[void](IM $succeed $sl ([object[]]@($save)));$rep=IM $begin $sl ([object[]]@($cleanup,1,(Reg "LoadScenario")));[void](IM $succeed $sl ([object[]]@($rep)));$slR=IM $build $sl ([object[]]@($slA));if($save.Outcome.ToString()-eq"Succeeded"-and-not$slR.TrustedAfterCase){Pass "external artifact survives game baseline replacement"}else{Fail "external artifact" "trusted=$($slR.TrustedAfterCase)"}

 $owned=Ledger "Owned";$thingDomain=[Enum]::Parse($domainType,"Thing");$extDomain=[Enum]::Parse($domainType,"ExternalEnvironment");$ownedEffect=[Enum]::Parse($effectType,"CreatesHarnessOwned");$extEffect=[Enum]::Parse($effectType,"CreatesExternalArtifact")
 $thingRes=IM $legacyOwned $owned ([object[]]@("Thing_123","Thing",$thingDomain,$ownedEffect,$arrange,"SpawnThing"));$extRes=IM $legacyOwned $owned ([object[]]@("Save_E","Save",$extDomain,$extEffect,$arrange,"SaveScenario"));$br=IM $begin $owned ([object[]]@($cleanup,1,(Reg "LoadScenario")));[void](IM $succeed $owned ([object[]]@($br)))
 if($thingRes.RecoveryStatus.ToString()-eq"SupersededByBaseline"-and$extRes.RecoveryStatus.ToString()-eq"NotAttempted"){Pass "baseline replacement still distinguishes game-owned and external resources"}else{Fail "owned epoch rules" "thing=$($thingRes.RecoveryStatus) external=$($extRes.RecoveryStatus)"}

 $jo=IM ($draftR.GetType().GetMethod("ToJsonObject",$I)) $draftR ([object[]]@());$json=IM ($jo.GetType().GetMethod("ToJsonString",$I)) $jo ([object[]]@());$p=$json|ConvertFrom-Json
 if($p.ledgerCoverage-eq"ExecutableStepsOnly"-and$p.exactRecoveryCoverage-eq"Draft,Pause"-and$p.resourceRecoveryCoverage-eq"SpawnThing"-and$p.strongIsolationRecoveryProven-eq$false){Pass "runtime JSON separates exact and resource recovery coverage"}else{Fail "runtime isolation JSON" $json}
}catch{Fail "M2.7-B3.1 ledger infrastructure" $_.Exception.ToString()}finally{Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue}

Write-Host "B3.1 ledger smoke: PASS=$passCount FAIL=$failCount"
if(-not$all){exit 1};Write-Host "M2.7-B3.1 mutation ledger smoke: PASS";exit 0
