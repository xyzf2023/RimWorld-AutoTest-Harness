#requires -Version 7
[CmdletBinding()]
param([string]$ControllerExe = (Join-Path $PSScriptRoot '..\bin\controller\RimWorldAutoTestHarness.Controller.exe'))
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'runtime-agent-reuse-smoke.ps1') -BatchOnly
& (Join-Path $PSScriptRoot 'read-only-batch-plan-smoke.ps1') -ControllerExe $ControllerExe
