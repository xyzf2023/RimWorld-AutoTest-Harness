[CmdletBinding()]
param([Parameter(Mandatory)][string]$Name)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/HarnessStorage.ps1')
[Console]::Out.WriteLine((Get-HarnessTaskRoot -Name $Name))
