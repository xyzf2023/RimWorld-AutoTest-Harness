[CmdletBinding()]
param(
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
if (-not (Test-Path -LiteralPath $ControllerExe)) {
    throw "Controller executable not found: $ControllerExe"
}
$ControllerExe = (Resolve-Path -LiteralPath $ControllerExe).Path

$all = $true
function Pass([string]$Name) { Write-Host "[PASS] $Name" }
function Fail([string]$Name, [string]$Message) {
    Write-Host "[FAIL] $Name"
    Write-Host "  $Message"
    $script:all = $false
}

function Get-RootException([System.Exception]$Exception) {
    $root = $Exception
    while ($null -ne $root.InnerException) { $root = $root.InnerException }
    $root
}

function Has-EnumFlag($Value, [string]$Name) {
    $flag = [System.Enum]::Parse($Value.GetType(), $Name)
    $Value.HasFlag($flag)
}

try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($ControllerExe)
    $registryType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistry", $true)
    $specType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.PlanStepSpec", $true)
    $registrationType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepRegistration", $true)
    $kindType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanStepKind", $true)
    $resultPolicyType = $assembly.GetType(
        "RimWorldAutoTestHarness.Controller.TestPlans.TestPlanResultPolicy", $true)

    $staticFlags = [System.Reflection.BindingFlags]::Static -bor `
                   [System.Reflection.BindingFlags]::Public -bor `
                   [System.Reflection.BindingFlags]::NonPublic
    $instanceFlags = [System.Reflection.BindingFlags]::Instance -bor `
                     [System.Reflection.BindingFlags]::Public -bor `
                     [System.Reflection.BindingFlags]::NonPublic

    $registry = $registryType.GetProperty("Default", $staticFlags).GetValue($null, $null)
    $collection = $registryType.GetProperty("Registrations", $instanceFlags).GetValue($registry, $null)
    $metadata = @{}
    $registrationCount = 0

    foreach ($registration in $collection) {
        $registrationCount++
        $spec = $registration.GetType().GetProperty("Spec").GetValue($registration, $null)
        $name = [string]$spec.GetType().GetProperty("ElementName").GetValue($spec, $null)
        if ([string]::IsNullOrWhiteSpace($name) -or $metadata.ContainsKey($name)) {
            throw "Registration name is empty or duplicated: $name"
        }
        $mutation = $spec.GetType().GetProperty("Mutation").GetValue($spec, $null)
        if ($null -eq $mutation) {
            Fail "metadata completeness" "<$name> has null mutation metadata"
            continue
        }

        $mt = $mutation.GetType()
        $metadata[$name] = [pscustomobject]@{
            Mutation = $mutation
            Domains = $mt.GetProperty("Domains").GetValue($mutation, $null)
            Residue = $mt.GetProperty("ResidueRisk").GetValue($mutation, $null)
            Recovery = $mt.GetProperty("Recovery").GetValue($mutation, $null)
            Resource = $mt.GetProperty("ResourceEffect").GetValue($mutation, $null)
            Boundary = $mt.GetProperty("BoundaryEffect").GetValue($mutation, $null)
            PureRead = [bool]$mt.GetProperty("IsPureRead").GetValue($mutation, $null)
        }
    }

    if ($registrationCount -gt 0 -and $metadata.Count -eq $registrationCount) {
        Pass "all $registrationCount registrations declare unique mutation metadata"
    }
    else { Fail "metadata completeness" "registered=$registrationCount metadata=$($metadata.Count)" }

    # 逐项限定已知枚举值，标志位允许合法组合，拒绝未定义位和隔离边界。
    $allowedValues = @{
        Domains = @('None','Ui','Pawn','Thing','Map','GameTime','GameState','World','ExternalEnvironment','Unknown')
        Residue = @('None','Low','Medium','High','Unknown')
        Recovery = @('None','NormalizeUi','RestoreCapturedState','DestroyCreatedResource','DisposeScope')
        Resource = @('None','MutatesExisting','CreatesHarnessOwned','CreatesExternalArtifact','Unknown')
        Boundary = @('None','MayEstablishBaseline','ReplacesBaseline')
    }
    foreach ($name in $metadata.Keys) {
        $m = $metadata[$name]
        foreach ($field in $allowedValues.Keys) {
            $value = $m.$field
            $parts = @($value.ToString() -split ', ')
            if (@($parts | Where-Object { $_ -cnotin $allowedValues[$field] }).Count -gt 0 -or
                ($field -in @('Residue','Boundary') -and $parts.Count -ne 1)) {
                throw "<$name> has invalid $field metadata: $value"
            }
        }
        $allNone = $m.Domains.ToString() -eq 'None' -and $m.Residue.ToString() -eq 'None' -and
            $m.Recovery.ToString() -eq 'None' -and $m.Resource.ToString() -eq 'None' -and
            $m.Boundary.ToString() -eq 'None'
        $hasEffect = $m.Domains.ToString() -ne 'None' -or $m.Resource.ToString() -ne 'None' -or
            $m.Boundary.ToString() -ne 'None'
        if ($m.PureRead -ne $allNone -or (-not $m.PureRead -and -not $hasEffect)) {
            throw "<$name> has missing or inconsistent read/write classification"
        }
    }
    Pass "every registered step has valid metadata and explicit read/write classification"

    $expectedPureRead = @(
        "AssertEquals", "AssertFalse", "AssertNoErrorLog", "AssertPawnPosition", "AssertTrue",
        "FindFloatMenuOption", "FindPawn", "FindWalkableCell", "GameTicksAtLeast",
        "PawnAt", "PawnDrafted", "ProbeEquals", "ReadProbe", "SnapshotPawn", "WaitUntil",
        "FloatMenuOptionState"
    ) | Sort-Object
    # 原有基础步骤保持精确分类，新增合法只读步骤无需修改历史名单。
    $invalidCoreRead = @($expectedPureRead | Where-Object { -not $metadata.ContainsKey($_) -or -not $metadata[$_].PureRead })
    $expectedWrites = @('ChooseFloatMenuOption','Draft','EnsureGameReady','FindGizmo','GizmoState',
        'InvokeGizmo','LoadScenario','MovePawn','OpenFloatMenu','Pause','SaveScenario','SpawnThing','StepTicks','WaitTicks')
    $invalidCoreWrite = @($expectedWrites | Where-Object { -not $metadata.ContainsKey($_) -or $metadata[$_].PureRead })
    if ($invalidCoreRead.Count -eq 0 -and $invalidCoreWrite.Count -eq 0) {
        Pass "core read/write classification is exact"
    }
    else {
        Fail "core read/write classification" "invalid reads=$($invalidCoreRead -join ',') writes=$($invalidCoreWrite -join ',')"
    }

    foreach ($name in @("InvokeGizmo", "ChooseFloatMenuOption")) {
        $m = $metadata[$name]
        if ($null -ne $m -and
            (Has-EnumFlag $m.Domains "Unknown") -and
            $m.Residue.ToString() -eq "Unknown" -and
            (Has-EnumFlag $m.Resource "Unknown")) {
            Pass "$name defaults to fail-safe Unknown"
        }
        else { Fail "$name dynamic metadata" "dynamic player action is not conservatively Unknown" }
    }

    foreach ($name in @("StepTicks", "WaitTicks")) {
        $m = $metadata[$name]
        if ($null -ne $m -and
            (Has-EnumFlag $m.Domains "GameTime") -and
            (Has-EnumFlag $m.Domains "GameState") -and
            $m.Residue.ToString() -eq "High" -and
            $m.Recovery.ToString() -eq "None") {
            Pass "$name models irreversible tick side effects conservatively"
        }
        else { Fail "$name tick metadata" "expected GameTime+GameState / High / no cheap recovery" }
    }

    $ensure = $metadata["EnsureGameReady"]
    if ($null -ne $ensure -and $ensure.Boundary.ToString() -eq "MayEstablishBaseline") {
        Pass "EnsureGameReady is a baseline boundary, not ordinary WholeGame residue"
    }
    else { Fail "EnsureGameReady boundary" "expected MayEstablishBaseline" }

    $load = $metadata["LoadScenario"]
    if ($null -ne $load -and $load.Boundary.ToString() -eq "ReplacesBaseline") {
        Pass "LoadScenario replaces the trusted baseline"
    }
    else { Fail "LoadScenario boundary" "expected ReplacesBaseline" }

    $spawn = $metadata["SpawnThing"]
    if ($null -ne $spawn -and
        (Has-EnumFlag $spawn.Domains "Thing") -and
        (Has-EnumFlag $spawn.Domains "Map") -and
        (Has-EnumFlag $spawn.Resource "CreatesHarnessOwned") -and
        (Has-EnumFlag $spawn.Recovery "DestroyCreatedResource") -and
        $spawn.Residue.ToString() -eq "High" -and
        $spawn.Boundary.ToString() -eq "None") {
        Pass "SpawnThing records owned resource plus map residue risk without claiming a baseline boundary"
    }
    else { Fail "SpawnThing metadata" "expected Thing+Map / owned resource / destroy capability / High residue / Boundary=None" }

    foreach ($name in @("FindGizmo", "GizmoState")) {
        $m = $metadata[$name]
        if ($null -ne $m -and
            -not $m.PureRead -and
            (Has-EnumFlag $m.Domains "Ui") -and
            $m.Residue.ToString() -eq "Low") {
            Pass "$name accounts for pawn-selection UI residue"
        }
        else { Fail "$name UI metadata" "gizmo lookup must not masquerade as pure-read when it selects a pawn" }
    }

    $move = $metadata["MovePawn"]
    if ($null -ne $move -and
        (Has-EnumFlag $move.Domains "Pawn") -and
        (Has-EnumFlag $move.Domains "Map") -and
        (Has-EnumFlag $move.Domains "GameTime") -and
        (Has-EnumFlag $move.Domains "Ui") -and
        $move.Residue.ToString() -eq "High" -and
        $move.Recovery.ToString() -eq "None") {
        Pass "MovePawn does not claim deterministic in-place undo"
    }
    else { Fail "MovePawn metadata" "expected Pawn+Map+GameTime+Ui / High / no cheap recovery" }

    # 缺少元数据时应在执行器配对校验前拒绝注册；反射构造避免内部枚举的重载歧义。
    $kind = [System.Enum]::Parse($kindType, "Executable")
    $resultPolicy = [System.Enum]::Parse($resultPolicyType, "Forbidden")
    $specCtor = @($specType.GetConstructors($instanceFlags) |
        Where-Object { $_.GetParameters().Count -eq 3 })[0]
    if ($null -eq $specCtor) { throw "PlanStepSpec 3-argument constructor was not found" }
    $missingSpec = $specCtor.Invoke(@("SmokeMissingMetadata", $kind, $resultPolicy))
    $registrationCtor = @($registrationType.GetConstructors($instanceFlags))[0]
    if ($null -eq $registrationCtor) { throw "TestPlanStepRegistration constructor was not found" }

    $missingRejected = $false
    try {
        [void]$registrationCtor.Invoke(@($missingSpec, $null, $null))
    }
    catch {
        $root = Get-RootException $_.Exception
        if ($root -is [System.InvalidOperationException] -and
            $root.Message -like "*must declare mutation metadata*") {
            $missingRejected = $true
        }
        else { throw }
    }
    if ($missingRejected) { Pass "missing mutation metadata fails fast" }
    else { Fail "missing metadata guard" "registration without metadata was accepted" }
}
catch {
    Fail "M2.7-B1 metadata reflection checks" $_.Exception.ToString()
}

if (-not $all) { exit 1 }
Write-Host "M2.7-B1 mutation metadata smoke: PASS"
exit 0
