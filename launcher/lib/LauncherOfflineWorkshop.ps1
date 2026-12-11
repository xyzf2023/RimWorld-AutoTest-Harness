function Resolve-HarnessWorkshopFilePath([string]$Path) {
    $fullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $trimmed = $fullPath.TrimEnd([char[]]'\/')
    $root = [IO.Path]::GetPathRoot($fullPath)
    if ($trimmed.Length -lt $root.Length) { return $root }
    return $trimmed
}

function Resolve-HarnessWorkshopPath {
    param([string]$RimWorldPath, [string]$WorkshopPath)

    if (-not [string]::IsNullOrWhiteSpace($WorkshopPath)) {
        $root = Resolve-HarnessWorkshopFilePath $WorkshopPath
        if (-not [IO.Directory]::Exists($root)) { throw "Workshop content directory was not found: $root" }
        return $root
    }

    $game = [IO.DirectoryInfo]::new((Resolve-HarnessWorkshopFilePath $RimWorldPath))
    $common = $game.Parent
    if ($null -ne $common -and $common.Name -eq 'common' -and $null -ne $common.Parent -and $common.Parent.Name -eq 'steamapps') {
        $adjacent = Join-Path $common.Parent.FullName 'workshop\content\294100'
        if ([IO.Directory]::Exists($adjacent)) { return $adjacent }
    }

    $steamPath = [string](Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name 'SteamPath' -ErrorAction SilentlyContinue)
    if (-not [string]::IsNullOrWhiteSpace($steamPath)) {
        $cached = [IO.Path]::GetFullPath((Join-Path $steamPath 'steamapps\workshop\content\294100'))
        if ([IO.Directory]::Exists($cached)) { return $cached }
    }
    return ''
}

function Read-HarnessWorkshopXml([string]$Path) {
    $settings = [System.Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $document = [System.Xml.XmlDocument]::new()
    $document.XmlResolver = $null
    $reader = [System.Xml.XmlReader]::Create($Path, $settings)
    try { $document.Load($reader) }
    finally { $reader.Dispose() }
    return ,$document
}

function Read-HarnessOfflineMod([IO.DirectoryInfo]$Folder, [string]$Kind) {
    $aboutPath = Join-Path $Folder.FullName 'About\About.xml'
    if (-not [IO.File]::Exists($aboutPath)) { return }
    try { $metadata = Read-HarnessWorkshopXml $aboutPath }
    catch {
        Write-Warning "Could not read package metadata at '$aboutPath'. $($_.Exception.Message)"
        return
    }
    $id = $metadata.SelectSingleNode('/ModMetaData/packageId')
    if ($null -eq $id -or [string]::IsNullOrWhiteSpace($id.InnerText)) { return }

    $name = $metadata.SelectSingleNode('/ModMetaData/name')
    $linkName = switch ($Kind) {
        'Local' { $Folder.Name }
        'Workshop' { 'RATH_Workshop_' + $Folder.Name }
    }
    return [pscustomobject]@{
        PackageId = $id.InnerText.Trim().ToLowerInvariant()
        Kind = $Kind
        Path = $Folder.FullName
        Name = $Folder.Name
        AboutPath = $aboutPath
        DisplayName = if ($null -ne $name) { $name.InnerText.Trim() } else { $null }
        LinkName = $linkName
    }
}

function Add-HarnessProfilingMods([xml]$Config) {
    $active = $Config.SelectSingleNode('/ModsConfigData/activeMods')
    if ($null -eq $active -or $active.SelectNodes('li').Count -eq 0) { throw 'The profiling ModsConfig must declare activeMods.' }
    $ids = @($active.SelectNodes('li') | ForEach-Object { $_.InnerText.Trim() })
    if ('brrainz.harmony' -notin $ids) {
        $dependency = $Config.CreateElement('li')
        $dependency.InnerText = 'brrainz.harmony'
        [void]$active.PrependChild($dependency)
    }
    if ('xyzf.rimworldautotestharness' -notin $ids) {
        $tool = $Config.CreateElement('li')
        $tool.InnerText = 'xyzf.rimworldautotestharness'
        [void]$active.AppendChild($tool)
    }
}

function Get-HarnessOfflineWorkshopPlan {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RimWorldPath,
        [Parameter(Mandatory = $true)][string]$ModsConfigPath,
        [string]$WorkshopPath,
        [string]$HarnessModPath,
        [string[]]$ModSource = @(),
        [switch]$SaveProfiling
    )

    $game = Resolve-HarnessWorkshopFilePath $RimWorldPath
    $modsConfig = Resolve-HarnessWorkshopFilePath $ModsConfigPath
    $workshop = Resolve-HarnessWorkshopPath -RimWorldPath $game -WorkshopPath $WorkshopPath
    try { $config = Read-HarnessWorkshopXml $modsConfig }
    catch { throw "Could not read profile ModsConfig at '$modsConfig'. $($_.Exception.Message)" }
    if ($SaveProfiling) { Add-HarnessProfilingMods $config }
    $active = @($config.SelectNodes('/ModsConfigData/activeMods/li') | ForEach-Object { $_.InnerText.Trim().ToLowerInvariant() })
    if ($active.Count -eq 0 -or '' -in $active) { throw "Profile ModsConfig must contain a nonempty activeMods list with nonempty packageIds: $modsConfig" }
    if (@($active | Select-Object -Unique).Count -ne $active.Count) { throw "Profile ModsConfig contains duplicate active packageIds: $modsConfig" }

    $dataPath = Join-Path $game 'Data'
    $modsPath = Join-Path $game 'Mods'
    $catalog = @(Get-ChildItem -LiteralPath $dataPath -Directory -Force -ErrorAction Stop | ForEach-Object { Read-HarnessOfflineMod $_ 'Official' })
    if ([IO.Directory]::Exists($modsPath)) {
        $catalog += @(Get-ChildItem -LiteralPath $modsPath -Directory -Force -ErrorAction Stop | ForEach-Object { Read-HarnessOfflineMod $_ 'Local' })
    }
    if (-not [string]::IsNullOrWhiteSpace($HarnessModPath)) {
        $harnessPath = Get-Item -LiteralPath $HarnessModPath -Force -ErrorAction Stop
        if ($harnessPath -isnot [IO.DirectoryInfo]) { throw "Explicit Harness mod path must be a directory: $HarnessModPath" }
        $harness = Read-HarnessOfflineMod $harnessPath 'Local'
        if ($null -eq $harness -or $harness.PackageId -ne 'xyzf.rimworldautotestharness') {
            throw "Explicit Harness mod path must declare xyzf.rimworldautotestharness in About/About.xml: $HarnessModPath"
        }
        # 显式来源由启动器的部署选项决定，用它代替安装中的 Harness 副本。
        $catalog = @($catalog | Where-Object { $_.Kind -ne 'Local' -or $_.PackageId -ne $harness.PackageId }) + @($harness)
    }

    # 显式任务产物以 packageId 匹配 profile，只替换同 ID 的普通本地或工坊包。
    $explicitIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($ModSource -and -not (Get-Command Get-PoolInputFiles -CommandType Function -ErrorAction SilentlyContinue)) {
        . (Join-Path $PSScriptRoot 'PoolLaunchInputs.ps1')
    }
    foreach ($source in $ModSource) {
        if ([string]::IsNullOrWhiteSpace($source)) { throw 'ModSource requires a nonempty package directory.' }
        $sourcePath = Resolve-HarnessWorkshopFilePath $source
        # 预检、指纹和复制使用同一目录边界，拒绝包内任意深度的链接。
        Get-PoolInputFiles $sourcePath | Out-Null
        $aboutDir = Join-Path $sourcePath 'About'
        Assert-HarnessOfflineDirectoryPath $aboutDir
        $metadata = Join-Path $aboutDir 'About.xml'
        if ([IO.File]::GetAttributes($metadata) -band [IO.FileAttributes]::ReparsePoint) { throw "Linked ModSource metadata: $metadata" }
        $taskMod = Read-HarnessOfflineMod ([IO.DirectoryInfo]::new($sourcePath)) 'Local'
        if (-not $taskMod) { throw "ModSource requires valid About/About.xml package metadata: $sourcePath" }
        $id = $taskMod.PackageId
        if ($id -notin $active) { throw "ModSource '$id' is inactive in $modsConfig" }
        if (-not $explicitIds.Add($id)) { throw "Duplicate ModSource packageId: $id" }
        if ($id -eq 'xyzf.rimworldautotestharness' -or @($catalog | Where-Object { $_.PackageId -eq $id -and $_.Kind -eq 'Official' }).Count) {
            throw "ModSource cannot replace official content or the selected Harness build: $id"
        }
        $taskMod.Kind = 'Task'
        $taskMod.LinkName = 'RATH_Task_' + $taskMod.Name
        $catalog = @($catalog | Where-Object PackageId -NE $id) + @($taskMod)
    }
    $localIds = @($catalog | ForEach-Object { $_.PackageId })
    $missingLocal = @($active | Where-Object { $_ -notin $localIds })
    if ($missingLocal.Count -gt 0 -and $workshop) {
        $catalog += @(Get-ChildItem -LiteralPath $workshop -Directory -Force -ErrorAction Stop |
            Where-Object Name -Match '^[0-9]+$' | ForEach-Object { Read-HarnessOfflineMod $_ 'Workshop' })
    }

    $packages = [System.Collections.Generic.List[object]]::new()
    $linkNames = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $errors = [System.Collections.Generic.List[string]]::new()
    foreach ($id in $active) {
        $candidates = @($catalog | Where-Object { $_.PackageId -eq $id -and $_.Kind -ne 'Workshop' })
        if ($candidates.Count -eq 0) { $candidates = @($catalog | Where-Object { $_.PackageId -eq $id -and $_.Kind -eq 'Workshop' }) }
        if ($candidates.Count -eq 0) {
            # 原版的 _steam 与外部工具使用的 .steam 都可能指向另一份同 ID 内容。
            if ($id -match '^(.+)[._]steam$') {
                $errors.Add("'$id' has no exact offline match. Confirm the intended version before selecting '$($Matches[1])' in $modsConfig.")
            } else {
                $errors.Add("'$id' has no readable package metadata in the installed game or downloaded Workshop content.")
            }
            continue
        }
        if ($candidates.Count -gt 1) {
            $errors.Add("'$id' has multiple equally preferred candidates: $($candidates.Path -join ', ')")
            continue
        }
        $package = $candidates[0]
        if ($package.Kind -eq 'Workshop' -and ([IO.File]::GetAttributes($package.Path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            $errors.Add("'$id' is mapped to a Workshop directory link rather than a downloaded directory: $($package.Path)")
            continue
        }
        if ($package.LinkName -and -not $linkNames.Add($package.LinkName)) {
            $errors.Add("'$id' collides with another offline Mods directory name: $($package.LinkName)")
            continue
        }
        $packages.Add($package)
    }
    if ($errors.Count -gt 0) {
        $workshopBasis = if ($workshop) { $workshop } else { 'unavailable (set -WorkshopPath to the downloaded content directory)' }
        throw "Offline packages could not be resolved for '$modsConfig'. Game: $game. Workshop: $workshopBasis.`n$($errors -join "`n")"
    }

    $harmony = $packages | Where-Object PackageId -EQ 'brrainz.harmony'
    if ($null -eq $harmony -or -not $harmony.LinkName) { throw 'Offline launch requires brrainz.harmony as an active local or cached Workshop mod.' }
    $harmonyRelativePath = '1.7\Assemblies\0Harmony.dll'
    $harmonyPath = Join-Path $harmony.Path $harmonyRelativePath
    if (-not [IO.File]::Exists($harmonyPath)) { throw "Selected Harmony package has no RimWorld 1.7 assembly at: $harmonyPath" }

    return [pscustomobject]@{
        WorkshopPath = $workshop
        ModsConfigPath = $modsConfig
        Packages = $packages.ToArray()
        HarmonyPath = $harmonyPath
        HarmonyLinkRelativePath = $harmony.LinkName + '\' + $harmonyRelativePath
    }
}

function Assert-HarnessOfflineDirectoryPath([string]$Path) {
    # 拒绝经过目录链接的写入路径，包括运行目录的所有父级。
    $ancestor = [IO.DirectoryInfo]::new($Path)
    while ($null -ne $ancestor) {
        if (-not $ancestor.Exists -or ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Expected an existing regular offline directory path: $($ancestor.FullName)"
        }
        $ancestor = $ancestor.Parent
    }
}

function Assert-HarnessOfflineStartup {
    param([string]$EvidencePath, [int]$ProcessId, [string]$ModsPath, [string]$HarmonyPath)

    $proof = [IO.File]::ReadAllText($EvidencePath, [Text.Encoding]::UTF8) | ConvertFrom-Json -ErrorAction Stop
    if ($proof.status -cne 'steam-init-skipped' -or $proof.processId -ne $ProcessId -or
        $proof.target -cne 'Verse.Steam.SteamManager.InitIfNeeded' -or
        $proof.steamInitialized -isnot [bool] -or $proof.steamInitialized -or
        $proof.modsPath -ne $ModsPath -or $proof.harmonyPath -ne $HarmonyPath) {
        throw "Offline startup evidence does not match this game process: $EvidencePath"
    }
}

function Assert-HarnessOfflineWorkshopLinks {
    param($Plan, [string]$ModsPath)

    Assert-HarnessOfflineDirectoryPath $ModsPath
    $actual = @{}
    foreach ($item in Get-ChildItem -LiteralPath $ModsPath -Force -ErrorAction Stop) { $actual.Add($item.Name, $item) }
    $expected = @($Plan.Packages | Where-Object LinkName)
    if ($actual.Count -ne $expected.Count) { throw "Offline Mods directory contains an unexpected number of entries: $ModsPath" }
    foreach ($package in $expected) {
        $item = $actual[$package.LinkName]
        if ($null -eq $item -or $item.LinkType -ne 'Junction' -or @($item.Target).Count -ne 1 -or
            [IO.Path]::GetFullPath([string]@($item.Target)[0]) -ne $package.Path -or -not [IO.Directory]::Exists($item.FullName)) {
            throw "Offline Mods junction does not point to the selected package '$($package.Path)': $(Join-Path $ModsPath $package.LinkName)"
        }
    }
}

function Initialize-HarnessOfflineWorkshop {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RimWorldPath,
        [Parameter(Mandatory = $true)][string]$ModsConfigPath,
        [Parameter(Mandatory = $true)][string]$RunDirectory,
        [string]$WorkshopPath,
        [string]$HarnessModPath
    )

    $plan = Get-HarnessOfflineWorkshopPlan -RimWorldPath $RimWorldPath -ModsConfigPath $ModsConfigPath -WorkshopPath $WorkshopPath -HarnessModPath $HarnessModPath
    $runPath = Resolve-HarnessWorkshopFilePath $RunDirectory
    Assert-HarnessOfflineDirectoryPath $runPath
    $modsPath = Join-Path $runPath 'OfflineMods'
    $gamePath = Resolve-HarnessWorkshopFilePath $RimWorldPath
    $sourcePaths = @($gamePath, $plan.WorkshopPath) + @($plan.Packages.Path)
    foreach ($source in $sourcePaths) {
        if (-not $source) { continue }
        $sourcePrefix = $source.TrimEnd([char[]]'\/') + [IO.Path]::DirectorySeparatorChar
        if ($modsPath -eq $source -or $modsPath.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Offline Mods directory must be outside game and mod source directories: $modsPath"
        }
    }

    # 每次运行使用自己的目录。失败时保留当前运行目录供诊断，下次运行使用新目录。
    [void](New-Item -Path $runPath -Name 'OfflineMods' -ItemType Directory -ErrorAction Stop)
    Assert-HarnessOfflineDirectoryPath $modsPath
    foreach ($package in $plan.Packages) {
        if ($package.LinkName) {
            $junctionTarget = if ($PSVersionTable.PSVersion.Major -lt 6) { [Management.Automation.WildcardPattern]::Escape($package.Path) } else { $package.Path }
            [void](New-Item -Path $modsPath -Name $package.LinkName -Target $junctionTarget -ItemType Junction -ErrorAction Stop)
        }
    }
    Assert-HarnessOfflineWorkshopLinks -Plan $plan -ModsPath $modsPath
    $linkedHarmonyPath = Join-Path $modsPath $plan.HarmonyLinkRelativePath
    if (-not [IO.File]::Exists($linkedHarmonyPath)) { throw "Offline Mods no longer exposes the selected Harmony assembly: $linkedHarmonyPath" }

    return [pscustomobject]@{
        WorkshopPath = $plan.WorkshopPath
        ModsConfigPath = $plan.ModsConfigPath
        Packages = $plan.Packages
        HarmonyPath = $linkedHarmonyPath
        HarmonyLinkRelativePath = $plan.HarmonyLinkRelativePath
        ModsPath = $modsPath
    }
}
