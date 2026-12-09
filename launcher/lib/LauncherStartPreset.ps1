$startPresetSnapshotName = 'StartPreset.json'

function Assert-OfflineStartPreset($StartPreset) {
    if ($null -eq $StartPreset) { return }
    $root = [Text.Encoding]::UTF8.GetString($StartPreset.Bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
    $start = $root.PSObject.Properties['start']
    if ($start -and $start.Value) {
        $source = $start.Value.PSObject.Properties['scenarioSource']
        if ($source -and $source.Value -eq 'SteamWorkshop') {
            throw 'A SteamWorkshop scenario requires a Steam session. Use a local scenario or omit -Offline.'
        }
    }
}

function Resolve-LauncherStartEnvironment(
    [string]$EnvironmentName,
    [string]$DefaultEnvironmentName,
    [string]$PresetPath,
    [bool]$PresetSpecified,
    [string]$InheritedPresetPath
) {
    if ($PresetSpecified) {
        if ([string]::IsNullOrWhiteSpace($PresetPath)) { throw '-PresetFile requires a path.' }
        if (-not [string]::IsNullOrWhiteSpace($EnvironmentName) -and $EnvironmentName -ne 'Preset') {
            throw "-PresetFile requires -EnvironmentProfile Preset (got '$EnvironmentName')."
        }
        return [pscustomobject]@{ EnvironmentName = 'Preset'; PresetPath = $PresetPath }
    }
    if ($EnvironmentName -eq 'Preset') {
        if ([string]::IsNullOrWhiteSpace($InheritedPresetPath)) {
            throw '-EnvironmentProfile Preset requires -PresetFile to select a startup preset.'
        }
        return [pscustomobject]@{ EnvironmentName = 'Preset'; PresetPath = $InheritedPresetPath }
    }
    if ([string]::IsNullOrWhiteSpace($EnvironmentName)) { $EnvironmentName = $DefaultEnvironmentName }
    return [pscustomobject]@{ EnvironmentName = $EnvironmentName; PresetPath = '' }
}

function Read-LauncherStartPreset([string]$PresetPath) {
    try {
        $sourcePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PresetPath)
        $stream = [IO.File]::Open($sourcePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            $size = $stream.Length
            if ($size -lt 1 -or $size -gt 1MB) { throw 'The preset must contain between 1 byte and 1 MiB.' }
            $bytes = [byte[]]::new([int]$size)
            $offset = 0
            while ($offset -lt $bytes.Length) {
                $read = $stream.Read($bytes, $offset, $bytes.Length - $offset)
                if ($read -eq 0) { throw 'Unexpected end of file.' }
                $offset += $read
            }
        }
        finally { $stream.Dispose() }
    }
    catch { throw "Cannot read startup preset '$PresetPath': $($_.Exception.Message)" }

    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
    finally { $sha.Dispose() }
    return [pscustomobject]@{ SourcePath = $sourcePath; Bytes = $bytes; Sha256 = $hash }
}
