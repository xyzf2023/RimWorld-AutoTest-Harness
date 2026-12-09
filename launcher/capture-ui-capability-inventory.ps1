[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$RunDirectory,
    [string]$OutputPath = "",
    [string[]]$TestedTool = @(),
    [string]$ControllerExe = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
if ([string]::IsNullOrWhiteSpace($ControllerExe)) {
    $ControllerExe = Join-Path $repoRoot "bin\controller\RimWorldAutoTestHarness.Controller.exe"
}
$controller = [IO.Path]::GetFullPath($ControllerExe)

function Get-OptionalPropertyValue($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Get-SchemaSummary($Schema) {
    if ($null -eq $Schema) { return $null }

    $required = @()
    foreach ($name in @(Get-OptionalPropertyValue $Schema "required")) {
        if (-not [string]::IsNullOrWhiteSpace([string]$name)) {
            $required += [string]$name
        }
    }

    $properties = @()
    $sourceProperties = Get-OptionalPropertyValue $Schema "properties"
    if ($null -ne $sourceProperties) {
        foreach ($property in @($sourceProperties.PSObject.Properties | Sort-Object Name)) {
            $definition = $property.Value
            $summary = [ordered]@{
                name = [string]$property.Name
                type = [string](Get-OptionalPropertyValue $definition "type")
                required = $required -contains [string]$property.Name
            }
            $defaultValue = Get-OptionalPropertyValue $definition "default"
            if ($null -ne $defaultValue) { $summary.default = $defaultValue }
            $description = [string](Get-OptionalPropertyValue $definition "description")
            if (-not [string]::IsNullOrWhiteSpace($description)) {
                $summary.description = $description
            }
            $properties += [pscustomobject]$summary
        }
    }

    $output = [ordered]@{
        type = [string](Get-OptionalPropertyValue $Schema "type")
        required = @($required)
        properties = @($properties)
    }
    $schemaDescription = [string](Get-OptionalPropertyValue $Schema "description")
    if (-not [string]::IsNullOrWhiteSpace($schemaDescription)) {
        $output.description = $schemaDescription
    }
    return [pscustomobject]$output
}

function Get-InventoryNote([string]$ToolName) {
    switch ($ToolName) {
        "rimworld/get_ui_state" { return "Built-in window-stack and input-state observation." }
        "rimworld/get_ui_layout" { return "Built-in structured UI capture. Returned ui-element target ids are capture-scoped and must not be cached." }
        "rimworld/get_screen_targets" { return "Built-in screen-target metadata used for window geometry and visual evidence." }
        "rimworld/click_ui_target" { return "Built-in real-draw-frame activation. Semantic success still requires an independent postcondition." }
        "rimworld/scroll_ui_target" { return "Built-in scroll-view interaction with delta or absolute offsets." }
        "rimworld/press_accept" { return "Built-in semantic accept input for the active window stack." }
        "rimworld/press_cancel" { return "Built-in semantic cancel input for the active window stack." }
        "rimworld/close_window" { return "Built-in window close by exact type or topmost fallback; Harness must resolve ambiguity before calling." }
        "rimworld/take_screenshot" { return "Built-in screenshot; clipTargetId accepts current UI surface/element ids." }
        "rimworld/get_context_menu_options" { return "Built-in FloatMenu observation." }
        "rimworld/execute_context_menu_option" { return "Built-in FloatMenu interaction; Harness exact-label/index selection remains fail-closed." }
        "rimworld/close_context_menu" { return "Built-in FloatMenu close." }
        "rimautotest/focus_ui" { return "Optional generic Harness companion capability." }
        "rimautotest/clear_text" { return "No separate companion tool is required: Harness <ClearText> composes focus_ui with type_text replace using an empty value. This row records whether a standalone alias also exists." }
        "rimautotest/type_text" { return "Optional generic Harness companion capability." }
        "rimautotest/read_ui_semantic_state" { return "Optional generic Harness companion observation." }
        default { return "UI capability discovered from the live tools/list contract." }
    }
}

$RunDirectory = [IO.Path]::GetFullPath($RunDirectory)
if (-not (Test-Path -LiteralPath $RunDirectory -PathType Container)) {
    throw "RunDirectory does not exist: $RunDirectory"
}
if (-not (Test-Path -LiteralPath $controller -PathType Leaf)) {
    throw "Controller executable does not exist: $controller"
}
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $RunDirectory "UiCapabilityInventory.json"
}
else {
    $OutputPath = [IO.Path]::GetFullPath($OutputPath)
}

$raw = & $controller "--run-dir" $RunDirectory "tools" "--detail" "--full" 2>&1 | Out-String
$exitCode = $LASTEXITCODE
if ($exitCode -ne 0) {
    throw "Controller tools/list failed (exit=$exitCode): $raw"
}

$live = $raw | ConvertFrom-Json
if ((Get-OptionalPropertyValue $live "ok") -ne $true) {
    throw "Controller tools/list returned ok=false: $raw"
}

$descriptors = @{}
foreach ($descriptorJson in @(Get-OptionalPropertyValue $live "descriptors")) {
    if ([string]::IsNullOrWhiteSpace([string]$descriptorJson)) { continue }
    $descriptor = ([string]$descriptorJson) | ConvertFrom-Json
    $name = [string](Get-OptionalPropertyValue $descriptor "name")
    if (-not [string]::IsNullOrWhiteSpace($name)) {
        $descriptors[$name] = $descriptor
    }
}

$expectedTools = @(
    "rimworld/get_ui_state",
    "rimworld/get_ui_layout",
    "rimworld/get_screen_targets",
    "rimworld/click_ui_target",
    "rimworld/scroll_ui_target",
    "rimworld/press_accept",
    "rimworld/press_cancel",
    "rimworld/close_window",
    "rimworld/take_screenshot",
    "rimworld/get_context_menu_options",
    "rimworld/execute_context_menu_option",
    "rimworld/close_context_menu",
    "rimautotest/focus_ui",
    "rimautotest/clear_text",
    "rimautotest/type_text",
    "rimautotest/read_ui_semantic_state"
)

$tested = @{}
foreach ($name in @($TestedTool)) {
    if (-not [string]::IsNullOrWhiteSpace($name)) { $tested[$name] = $true }
}

$inventory = @()
foreach ($toolName in $expectedTools) {
    $descriptor = if ($descriptors.ContainsKey($toolName)) { $descriptors[$toolName] } else { $null }
    $available = $null -ne $descriptor
    $inventory += [pscustomobject][ordered]@{
        toolName = $toolName
        available = $available
        inputSchemaSummary = if ($available) { Get-SchemaSummary (Get-OptionalPropertyValue $descriptor "inputSchema") } else { $null }
        outputSchemaSummary = if ($available) { Get-SchemaSummary (Get-OptionalPropertyValue $descriptor "outputSchema") } else { $null }
        tested = $available -and $tested.ContainsKey($toolName)
        notes = Get-InventoryNote $toolName
    }
}

$output = [ordered]@{
    version = 1
    capturedAtUtc = [DateTime]::UtcNow.ToString("o")
    sourceRunDirectory = $RunDirectory
    liveToolCount = [int](Get-OptionalPropertyValue $live "toolCount")
    inventory = @($inventory)
}

$parent = Split-Path -Parent $OutputPath
if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
}
[IO.File]::WriteAllText(
    $OutputPath,
    ($output | ConvertTo-Json -Depth 30),
    (New-Object Text.UTF8Encoding($false)))

Write-Host "UI capability inventory: $OutputPath"
Write-Host "Live tools=$($output.liveToolCount) UI inventory=$($inventory.Count)"
exit 0
