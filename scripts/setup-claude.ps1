#Requires -Version 7
<#
.SYNOPSIS
  Installa subagenti e skill del progetto nelle cartelle lette da Claude Code.
.DESCRIPTION
  Le definizioni sorgente stanno in .agents/ (subagenti) e .skill/ (skill).
  Claude Code le carica da .claude/agents/ e .claude/skills/: questo script le copia lì.
  Rieseguilo ogni volta che modifichi un file in .agents/ o .skill/.
#>
[CmdletBinding(SupportsShouldProcess)]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$agentsSrc = Join-Path $root '.agents'
$skillsSrc = Join-Path $root '.skill'
$agentsDst = Join-Path $root '.claude/agents'
$skillsDst = Join-Path $root '.claude/skills'

foreach ($dir in @($agentsDst, $skillsDst)) {
    if (-not (Test-Path $dir)) {
        if ($PSCmdlet.ShouldProcess($dir, 'Crea cartella')) { New-Item -ItemType Directory -Path $dir | Out-Null }
    }
}

Get-ChildItem $agentsSrc -Filter '*.md' | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.Name, "Copia in $agentsDst")) { Copy-Item $_.FullName $agentsDst -Force }
}
Get-ChildItem $skillsSrc -Directory | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.Name, "Copia in $skillsDst")) { Copy-Item $_.FullName $skillsDst -Recurse -Force }
}

Write-Host "Subagenti: $((Get-ChildItem $agentsDst -Filter '*.md').Count) · Skill: $((Get-ChildItem $skillsDst -Directory).Count)"
