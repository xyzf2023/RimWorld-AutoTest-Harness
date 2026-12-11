#requires -Version 5.1
[CmdletBinding()]
param(
    [Alias('Profile')][string]$ProfileName = 'default',
    [string]$ProfilePath = '',
    [Parameter(Mandatory=$true)][string]$RimWorldPath,
    [string]$ModsConfigPath = '',
    [string]$PrerequisiteDeclaration = '',
    [string]$EvidenceOutput = '',
    [object[]]$OfflinePackages
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

# Generic profile prerequisite diagnosis. Harness Core knows nothing about any
# specific DLC or MOD: the declaration file (profile/pilot data) supplies the
# exact requirement ids. The mechanism distinguishes:
#   declared / installed / active / requiredBy / satisfied / errorKind / message
# and fails early (non-zero exit) before any DeveloperAction / UI work begins.

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'lib/PoolLaunchInputs.ps1')
$profileSelection = Resolve-LauncherProfile $repoRoot $ProfileName $ProfilePath ($PSBoundParameters.ContainsKey('ProfileName')) ($PSBoundParameters.ContainsKey('ProfilePath')) -SkipInputValidation
$ProfileName = $profileSelection.Name
if ($ProfilePath) { Assert-LauncherProfileInputs $profileSelection.Root }
$utf8 = New-Object Text.UTF8Encoding($false)
$RimWorldPath = Resolve-LauncherProfileFileSystemPath $RimWorldPath

function Require([bool]$Condition,[string]$Message){if(-not $Condition){throw $Message}}
function Get-Optional($Object,[string]$Name){if($null-eq$Object){return $null};$p=$Object.PSObject.Properties[$Name];if($null-eq$p){return $null};return $p.Value}
function Write-Utf8Json([string]$Path,$Value,[int]$Depth=60){$parent=Split-Path -Parent $Path;if(-not(Test-Path -LiteralPath $parent -PathType Container)){New-Item -ItemType Directory -Path $parent -Force|Out-Null};[IO.File]::WriteAllText($Path,($Value|ConvertTo-Json -Depth $Depth),$utf8)}

if([string]::IsNullOrWhiteSpace($ModsConfigPath)){
    $ModsConfigPath = Join-Path $profileSelection.Root 'Config\ModsConfig.xml'
}
$ModsConfigPath = Resolve-LauncherProfileFileSystemPath $ModsConfigPath
Assert-LauncherProfileFile $ModsConfigPath -Required
if([string]::IsNullOrWhiteSpace($PrerequisiteDeclaration)){
    $PrerequisiteDeclaration = Join-Path $profileSelection.Root 'Prerequisites.json'
}
$PrerequisiteDeclaration = Resolve-LauncherProfileFileSystemPath $PrerequisiteDeclaration
Assert-LauncherProfileFile $PrerequisiteDeclaration

Require(Test-Path -LiteralPath $RimWorldPath -PathType Container)"RimWorldPath missing: $RimWorldPath"
Require(Test-Path -LiteralPath $ModsConfigPath -PathType Leaf)"ModsConfig missing: $ModsConfigPath"
$hasOfflinePlan = $PSBoundParameters.ContainsKey('OfflinePackages')

$evidence = [ordered]@{
    schemaKind = 'ProfilePrerequisitePreflight'
    version = 1
    checkedAtUtc = [DateTime]::UtcNow.ToString('o')
    profile = $ProfileName
    profilePath = $profileSelection.Path
    rimWorldPath = $RimWorldPath
    modsConfigPath = $ModsConfigPath
    prerequisiteDeclaration = $PrerequisiteDeclaration
    harnessHead = $(try { if (Get-Command git -ErrorAction SilentlyContinue) { (& git -C $repoRoot rev-parse HEAD 2>$null | Out-String).Trim() } else { '' } } catch { '' })
}

# --- parse ModsConfig.xml (hardened XML: no DTD, no external resolver, activeMods only) ---
function Get-ActiveMods([string]$Path){
    $settings = New-Object System.Xml.XmlReaderSettings
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $document = New-Object System.Xml.XmlDocument
    $document.XmlResolver = $null
    try {
        $reader = [System.Xml.XmlReader]::Create($Path, $settings)
        try { $document.Load($reader) } finally { $reader.Dispose() }
    } catch {
        throw "ModsConfig is not well-formed or not XML (fail closed): $Path"
    }
    $activeNode = $document.SelectSingleNode('/ModsConfigData/activeMods')
    if($null -eq $activeNode){ throw "ModsConfig has no /ModsConfigData/activeMods node (fail closed): $Path" }
    $ids = @()
    foreach($li in $activeNode.SelectNodes('li')){
        $text = ($li.InnerText -replace '\s+','').Trim()
        if(-not [string]::IsNullOrWhiteSpace($text)){ $ids += $text }
    }
    return $ids
}
$activeMods = Get-ActiveMods $ModsConfigPath

# --- parse declaration ---
if(-not(Test-Path -LiteralPath $PrerequisiteDeclaration -PathType Leaf)){
    $evidence['declared'] = $false
    $evidence['declarationMissing'] = $PrerequisiteDeclaration
    $evidence['prerequisites'] = @()
    $evidence['satisfied'] = $true
    $evidence['note'] = 'No prerequisite declaration for this profile; nothing is required.'
    $evidence['errorKind'] = $null
    $evidence['message'] = 'no declared prerequisites'
    if(-not [string]::IsNullOrWhiteSpace($EvidenceOutput)){ Write-Utf8Json $EvidenceOutput $evidence }
    $evidence | ConvertTo-Json -Depth 10
    exit 0
}
$evidence['declared'] = $true
$declaration = [IO.File]::ReadAllText($PrerequisiteDeclaration, $utf8) | ConvertFrom-Json
Require([int](Get-Optional $declaration 'version') -eq 1)'Prerequisite declaration version must be 1.'
$entries = @(Get-Optional $declaration 'prerequisites')
$results = @()
$allSatisfied = $true
foreach($entry in $entries){
    $type = [string](Get-Optional $entry 'prerequisiteType')
    $id = [string](Get-Optional $entry 'id')
    $requiredBy = [string](Get-Optional $entry 'requiredBy')
    $displayName = [string](Get-Optional $entry 'displayName')
    Require($type -in @('official_dlc','mod'))"Prerequisite declaration contains unsupported prerequisiteType '$type'."
    Require(-not [string]::IsNullOrWhiteSpace($id))'Prerequisite declaration entry must have a non-empty id.'

    $installed = $false
    $installBasis = $null
    if($type -eq 'official_dlc'){
        $dataDir = Join-Path $RimWorldPath 'Data'
        $folderHint = [string](Get-Optional $entry 'dataFolder')
        $candidate = $null
        if(-not [string]::IsNullOrWhiteSpace($folderHint)){
            $candidate = Join-Path $dataDir $folderHint
            $installBasis = "Data\$folderHint"
            $installed = Test-Path -LiteralPath $candidate -PathType Container
        } else {
            $lastSegment = $id.Split('.')[-1]
            foreach($folder in @(Get-ChildItem -LiteralPath $dataDir -Directory -ErrorAction SilentlyContinue)){
                if([string]::Equals($folder.Name,$lastSegment,[StringComparison]::OrdinalIgnoreCase)){
                    $candidate = $folder.FullName
                    $installBasis = 'Data\' + $folder.Name
                    $installed = $true
                    break
                }
            }
            if($null -eq $candidate){ $installBasis = 'Data\<' + $lastSegment + '> (not found)' }
        }
        if([string]::IsNullOrWhiteSpace($displayName) -and $null -ne $candidate){
            $about = Join-Path $candidate 'About\About.xml'
            if(Test-Path -LiteralPath $about -PathType Leaf){
                $aboutText = [IO.File]::ReadAllText($about,$utf8)
                $nameMatch = [regex]::Match($aboutText,'<name>([^<]+)</name>')
                if($nameMatch.Success){ $displayName = $nameMatch.Groups[1].Value.Trim() }
            }
        }
    } elseif ($hasOfflinePlan) {
        # 离线游戏只读取启动计划选中的包，包括仓库提供的 Harness。
        $workshopScanned = $false
        $package = $OfflinePackages | Where-Object PackageId -eq $id | Select-Object -First 1
        if ($null -ne $package) {
            $installBasis = [string]$package.AboutPath
            $installed = Test-Path -LiteralPath $installBasis -PathType Leaf
            if ([string]::IsNullOrWhiteSpace($displayName)) { $displayName = [string]$package.DisplayName }
        } else {
            $installBasis = "packageId '$id' is not in the offline launch plan"
        }
    } else {
        # 联机预检从游戏安装目录和同一 Steam 库的工坊缓存发现模组。
        $workshopRoot = $null
        $steamApps = Split-Path (Split-Path $RimWorldPath -Parent) -Parent
        $workshopCandidate = Join-Path $steamApps 'workshop\content\294100'
        if(Test-Path -LiteralPath $workshopCandidate -PathType Container){
            $workshopRoot = $workshopCandidate
        }
        $scanRoots = @(Join-Path $RimWorldPath 'Mods')
        if($null -ne $workshopRoot){ $scanRoots += $workshopRoot }
        $workshopScanned = $null -ne $workshopRoot
        foreach($root in $scanRoots){
            if(-not(Test-Path -LiteralPath $root -PathType Container)){ continue }
            foreach($folder in @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue)){
                $about = Join-Path $folder.FullName 'About\About.xml'
                if(-not(Test-Path -LiteralPath $about -PathType Leaf)){ continue }
                $aboutText = [IO.File]::ReadAllText($about,$utf8)
                $pkg = [regex]::Match($aboutText,'<packageId>([^<]+)</packageId>')
                if($pkg.Success -and [string]::Equals($pkg.Groups[1].Value.Trim(),$id,[StringComparison]::OrdinalIgnoreCase)){
                    $installed = $true
                    $installBasis = $folder.FullName.Replace($RimWorldPath,'') + '\About\About.xml'
                    if($installBasis.StartsWith('\')){ $installBasis = $installBasis.Substring(1) }
                    if([string]::IsNullOrWhiteSpace($displayName)){
                        $nameMatch = [regex]::Match($aboutText,'<name>([^<]+)</name>')
                        if($nameMatch.Success){ $displayName = $nameMatch.Groups[1].Value.Trim() }
                    }
                    break
                }
            }
            if($installed){ break }
        }
        if(-not $installed){
            $installBasis = '<folder with packageId ' + $id + '> (not found' +
                ($(if($workshopScanned){' in Mods\ or workshop\content\294100'}else{' in Mods\ (workshop dir unavailable)'})) + ')'
        }
    }

    $active = $activeMods -contains $id
    $satisfied = $installed -and $active
    if(-not $satisfied){ $allSatisfied = $false }
    $errorKind = if($satisfied){ $null } elseif(-not $installed){ 'not_installed' } else { 'not_active' }
    $message = if($satisfied){
        'satisfied'
    } elseif(-not $installed){
        "prerequisite '$id' is not installed ($installBasis)."
    } else {
        "prerequisite '$id' is installed ($installBasis) but not active in $ModsConfigPath."
    }

    $results += [ordered]@{
        prerequisiteType = $type
        id = $id
        displayName = if([string]::IsNullOrWhiteSpace($displayName)){ $null } else { $displayName }
        declared = $true
        installed = $installed
        active = $active
        requiredBy = if([string]::IsNullOrWhiteSpace($requiredBy)){ $null } else { $requiredBy }
        satisfied = $satisfied
        errorKind = $errorKind
        message = $message
        installBasis = $installBasis
        workshopScanned = if($type -eq 'mod'){ $workshopScanned } else { $null }
    }
}

$evidence['prerequisites'] = $results
$evidence['satisfied'] = $allSatisfied
$evidence['errorKind'] = if($allSatisfied){ $null } else { 'prerequisite_unsatisfied' }
$evidence['message'] = if($allSatisfied){ 'all declared profile prerequisites are satisfied' } else { 'one or more declared profile prerequisites are unsatisfied' }

if(-not [string]::IsNullOrWhiteSpace($EvidenceOutput)){ Write-Utf8Json $EvidenceOutput $evidence }
$evidence | ConvertTo-Json -Depth 10
if(-not $allSatisfied){ exit 1 }
exit 0
