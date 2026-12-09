Set-StrictMode -Version 2.0

# PowerShell 7.5+ can deserialize ISO-8601 JSON strings into DateTime values by
# default. Launcher manifests are cross-version JSON contracts and historically
# treat those values as strings (including the trailing timezone designator).
# Use a script-scope copy so this compatibility default cannot leak back into
# the caller's interactive PowerShell session.
$convertFromJsonCommand = Get-Command ConvertFrom-Json -ErrorAction SilentlyContinue
if ($null -ne $convertFromJsonCommand -and $convertFromJsonCommand.Parameters.ContainsKey("DateKind")) {
    $PSDefaultParameterValues = $PSDefaultParameterValues.Clone()
    $PSDefaultParameterValues["ConvertFrom-Json:DateKind"] = "String"
}

function Get-HarnessGameExecutable([string]$RimWorldPath) {
    $versionFile = Join-Path $RimWorldPath 'Version.txt'
    if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) {
        throw "RimWorld Version.txt was not found at: $versionFile"
    }
    $version = [IO.File]::ReadAllText($versionFile).Trim()
    if ($version -notmatch '^1\.7(?:\.\d+)*(?:\s|$)') {
        throw "RimWorld 1.7 is required. Found '$version' in $versionFile"
    }
    $exe = Join-Path $RimWorldPath 'RimWorld.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "RimWorld.exe was not found at: $exe"
    }
    return $exe
}

function Invoke-HarnessAgentCommand {
    param([string]$ControllerPath, [string]$RunDirectory, [int]$ProcessId, [string]$Command, [int]$TimeoutSeconds)
    # Native argv contains only the run, expected process, and command. The
    # controller reads the token and serializes the authenticated request.
    $raw = & $ControllerPath --run-dir $RunDirectory runtime-agent --agent-command $Command --agent-expected-pid $ProcessId --discover-timeout 2 --agent-timeout $TimeoutSeconds | Out-String
    if ($LASTEXITCODE -ne 0) { throw "Controller could not issue $Command to PID $ProcessId (exit $LASTEXITCODE)." }
    $envelope = $raw | ConvertFrom-Json -ErrorAction Stop
    if ($envelope.ok -ne $true) { throw "Agent transport failed for $Command (PID $ProcessId)." }
    return ($envelope.response | ConvertFrom-Json -ErrorAction Stop)
}

function Get-FileSha256([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Fingerprint file does not exist: $Path" }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Get-DirectorySha256([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "Fingerprint directory does not exist: $Path" }
    $root = [IO.Path]::GetFullPath($Path).TrimEnd([char[]]"\/")
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Recurse -Force | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($root.Length).TrimStart([char[]]"\/")
        $lines.Add($relative + "|" + (Get-FileSha256 $file.FullName))
    }
    $payload = [Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($payload)
        return (($hash | ForEach-Object { $_.ToString("x2") }) -join "").ToUpperInvariant()
    }
    finally { $sha.Dispose() }
}

function Remove-HarnessDeployDirectory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [int]$MaxAttempts = 5,
        [int]$InitialDelayMilliseconds = 200
    )

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "Deployment cleanup path is required."
    }
    if ($MaxAttempts -lt 1) {
        throw "MaxAttempts must be at least 1."
    }
    if ($InitialDelayMilliseconds -lt 0) {
        throw "InitialDelayMilliseconds cannot be negative."
    }

    $fullPath = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $fullPath)) {
        return
    }

    $lastError = $null

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        try {
            Get-ChildItem -LiteralPath $fullPath -Recurse -Force -File -ErrorAction SilentlyContinue |
                ForEach-Object {
                    try {
                        if (($_.Attributes -band [IO.FileAttributes]::ReadOnly) -ne 0) {
                            $_.Attributes = $_.Attributes -band (-bnot [IO.FileAttributes]::ReadOnly)
                        }
                    }
                    catch {
                        # The actual delete path below remains authoritative.
                    }
                }
        }
        catch {
            # Attribute normalization is best-effort. A later delete error is more useful.
        }

        try {
            Remove-Item -LiteralPath $fullPath -Recurse -Force -ErrorAction Stop
            if (-not (Test-Path -LiteralPath $fullPath)) {
                return
            }
        }
        catch {
            $lastError = $_
        }

        if (Test-Path -LiteralPath $fullPath) {
            try {
                [IO.Directory]::Delete($fullPath, $true)
                if (-not (Test-Path -LiteralPath $fullPath)) {
                    return
                }
            }
            catch {
                $lastError = $_
            }
        }

        if ($attempt -lt $MaxAttempts) {
            $delay = [Math]::Min(2000, $InitialDelayMilliseconds * $attempt)
            if ($delay -gt 0) {
                Start-Sleep -Milliseconds $delay
            }
        }
    }

    $remaining = ""
    try {
        $remainingItems = @(
            Get-ChildItem -LiteralPath $fullPath -Recurse -Force -ErrorAction SilentlyContinue |
                Select-Object -First 8 |
                ForEach-Object { $_.FullName }
        )
        if ($remainingItems.Count -gt 0) {
            $remaining = $remainingItems -join "; "
        }
    }
    catch {
    }

    $lastMessage = if ($null -eq $lastError) {
        "Directory still exists after cleanup attempts."
    }
    else {
        $lastError.Exception.Message
    }

    $version = [string]$PSVersionTable.PSVersion
    $message = "Failed to remove Harness deployment directory after $MaxAttempts attempt(s): $fullPath. PowerShell=$version. Last error: $lastMessage"
    if (-not [string]::IsNullOrWhiteSpace($remaining)) {
        $message += ". Remaining items: $remaining"
    }

    throw $message
}
