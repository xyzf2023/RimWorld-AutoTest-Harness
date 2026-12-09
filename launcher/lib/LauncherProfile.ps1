# Profile 选择与输入边界共用同一实现，路径始终相对于调用者的 PowerShell 位置解析。
function Assert-LauncherProfileArguments([string]$Profile,[bool]$ProfileSpecified,[string]$ProfilePath,[bool]$ProfilePathSpecified) {
    if ($ProfileSpecified -and $ProfilePathSpecified) { throw '-Profile and -ProfilePath are mutually exclusive.' }
    if ($ProfileSpecified -and $Profile -notmatch '\A[\w-][\w.-]*\z') { throw "Invalid profile name: $Profile" }
    if ($ProfilePathSpecified -and [string]::IsNullOrWhiteSpace($ProfilePath)) { throw '-ProfilePath requires a nonempty directory path.' }
}

function Resolve-LauncherProfileFileSystemPath([string]$Path) {
    $provider = $null
    $drive = $null
    try {
        $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path,[ref]$provider,[ref]$drive)
        if ($provider.Name -ne 'FileSystem') { throw 'Only FileSystem paths are supported.' }
        $full = [IO.Path]::GetFullPath($resolved)
        $root = [IO.Path]::GetPathRoot($full)
        if ($full.Length -gt $root.Length) { $full = $full.TrimEnd([char[]]'\/') }
        return $full
    } catch { throw "Invalid profile filesystem path '$Path': $($_.Exception.Message)" }
}

function Get-LauncherProfileRoot([string]$RepoRoot,[string]$Profile,[string]$ProfilePath = '') {
    if ($ProfilePath) { return $ProfilePath }
    if ($Profile -notmatch '\A[\w-][\w.-]*\z') { throw "Invalid profile name: $Profile" }
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot ("profiles\" + $Profile)))
}

function Assert-LauncherProfileFile([string]$Path,[switch]$Required) {
    $item = $null
    try { $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop }
    catch [Management.Automation.ItemNotFoundException] { }
    # Windows PowerShell 对含方括号的缺失字面路径可能返回空对象，而不是抛出异常。
    if ($null -eq $item) {
        if ($Required) { throw "Profile input file missing: $Path" }
        return
    }
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular profile input file: $Path"
    }
    Assert-PoolInputDirectory $item.DirectoryName
}

function Assert-LauncherProfileInputs([string]$ProfileRoot) {
    Assert-PoolInputDirectory $ProfileRoot
    Assert-PoolInputDirectory (Join-Path $ProfileRoot 'Config')
    Assert-LauncherProfileFile (Join-Path $ProfileRoot 'Config\ModsConfig.xml') -Required
    Assert-LauncherProfileFile (Join-Path $ProfileRoot 'Prerequisites.json')
    Assert-LauncherProfileFile (Join-Path $ProfileRoot 'HeadlessProbePolicies.json')
    $null = @(Get-ProfileProbePolicyFiles $ProfileRoot)
}

function Resolve-LauncherProfile(
    [string]$RepoRoot,
    [string]$Profile,
    [string]$ProfilePath,
    [bool]$ProfileSpecified,
    [bool]$ProfilePathSpecified,
    $InheritedSession = $null,
    [switch]$SkipInputValidation
) {
    Assert-LauncherProfileArguments $Profile $ProfileSpecified $ProfilePath $ProfilePathSpecified
    if (-not $ProfileSpecified -and -not $ProfilePathSpecified -and $null -ne $InheritedSession) {
        $pathProperty = $InheritedSession.PSObject.Properties['profilePath']
        if ($null -ne $pathProperty -and -not [string]::IsNullOrWhiteSpace([string]$pathProperty.Value)) {
            $ProfilePath = [string]$pathProperty.Value
        } else {
            $nameProperty = $InheritedSession.PSObject.Properties['profile']
            if ($null -ne $nameProperty) { $Profile = [string]$nameProperty.Value }
        }
    }
    if ($ProfilePath) {
        $ProfilePath = Resolve-LauncherProfileFileSystemPath $ProfilePath
        $root = $ProfilePath
        $Profile = [IO.DirectoryInfo]::new($root).Name
        if ([string]::IsNullOrWhiteSpace($Profile)) { $Profile = 'external' }
    } else {
        if (-not $ProfileSpecified -and [string]::IsNullOrWhiteSpace($Profile)) { $Profile = 'default' }
        $root = Get-LauncherProfileRoot $RepoRoot $Profile
        $ProfilePath = ''
    }
    if (-not $SkipInputValidation) { Assert-LauncherProfileInputs $root }
    return [pscustomobject]@{ Name=$Profile; Root=$root; Path=$ProfilePath }
}
