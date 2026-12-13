<#
.SYNOPSIS
    Run a C# snippet against the open AutoCAD drawing with the MV block builder as its prelude.

.DESCRIPTION
    Sends one run_csharp call through Nodal.AcadMcp.Server.exe: 'prelude' is mvblock-builder.cs
    (next to this script) and 'code' is the snippet file you pass. The whole call is one
    transaction and one undo step. Prints the snippet's return value, or the error reply.

    -PreviewDir exports, after a successful build, the four standard checks of the LAST reference
    the report names ("reference <handle> at ..."): top, front and left in 2D wireframe (the General
    rep's 2D view blocks) and se-iso in Realistic (the Model rep with materials). Paths are printed.
    Only 2D wireframe isolates the reference; the Realistic image shows whatever else is in view.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File run-mvblock.ps1 -Code sofa.cs -PreviewDir .\previews
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File run-mvblock.ps1 -Code info.cs
    (info.cs:  return MvbInfo();   or   return MvbDescribe("Furn_Chair_Folding");)
#>
param(
    [Parameter(Mandatory = $true)] [string] $Code,
    [string] $PreviewDir,
    [string] $Server = $(if ($env:NODAL_ACADMCP_SERVER) { $env:NODAL_ACADMCP_SERVER } else { Join-Path $env:LOCALAPPDATA 'Nodal.AcadMcp\server\Nodal.AcadMcp.Server.exe' }),
    [int] $TimeoutSeconds = 300,
    [switch] $NoPrelude
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Server)) { throw "Nodal.AcadMcp.Server.exe not found at '$Server'. Set NODAL_ACADMCP_SERVER or pass -Server." }

function Invoke-Tool([string] $tool, $body) {
    $file = Join-Path ([IO.Path]::GetTempPath()) ("mvblock-" + [guid]::NewGuid().ToString('N') + ".json")
    [IO.File]::WriteAllText($file, ($body | ConvertTo-Json -Depth 4 -Compress), (New-Object Text.UTF8Encoding $false))
    try { $raw = & $Server call $tool "@$file" --timeout $TimeoutSeconds 2>&1 | Out-String; $script:lastExit = $LASTEXITCODE }
    finally { Remove-Item $file -ErrorAction SilentlyContinue }
    try { return ($raw | ConvertFrom-Json) } catch { return [pscustomobject]@{ ok = $false; raw = $raw } }
}

$body = [ordered]@{ code = [IO.File]::ReadAllText((Resolve-Path $Code)) }
if (-not $NoPrelude) { $body.prelude = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'mvblock-builder.cs')) }
$reply = Invoke-Tool 'run_csharp' $body
if (-not $reply.ok) {
    if ($reply.error) { "ERROR $($reply.error.code): $($reply.error.message)"; if ($reply.error.detail) { $reply.error.detail } } else { $reply.raw }
    exit $(if ($script:lastExit) { $script:lastExit } else { 1 })
}
$text = [string]$reply.result.value
$text

if ($PreviewDir) {
    $handles = [regex]::Matches($text, 'reference ([0-9A-F]+) at') | ForEach-Object { $_.Groups[1].Value }
    if (-not $handles) { "preview: no 'reference <handle> at' line in the report, so nothing to preview."; exit 0 }
    $handle = @($handles)[-1]
    New-Item -ItemType Directory -Force -Path $PreviewDir | Out-Null
    $prefix = [IO.Path]::GetFileNameWithoutExtension($Code)
    foreach ($v in @(@{ d = 'top'; s = '2dwireframe' }, @{ d = 'front'; s = '2dwireframe' }, @{ d = 'left'; s = '2dwireframe' }, @{ d = 'se-iso'; s = 'realistic' })) {
        $png = Join-Path (Resolve-Path $PreviewDir) ("$prefix-$($v.d)-$($v.s).png")
        if (Test-Path $png) { Remove-Item $png }
        $r = Invoke-Tool 'export_drawing_preview' ([ordered]@{ handles = @($handle); direction = $v.d; visualStyle = $v.s; margin = 1.25; path = $png; inline = $false })
        if ($r.ok) { "preview $($v.d) ($($v.s)): $png" } else { "preview $($v.d) failed: $(if ($r.error) { $r.error.message } else { $r.raw })" }
    }
}
exit 0
