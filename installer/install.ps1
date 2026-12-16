<#
    Nodal AcadMcp installer
    -----------------------
    Installs or removes Nodal AcadMcp for the current Windows user. Run it through
    Install.cmd or Uninstall.cmd, in the folder the release zip was extracted to.

    Install copies two folders, both inside the user's own profile, so it needs no
    administrator rights:

      Nodal.AcadMcp.bundle -> %APPDATA%\Autodesk\ApplicationPlugins\Nodal.AcadMcp.bundle
      server               -> %LOCALAPPDATA%\Nodal.AcadMcp\server

    The first is where the autoloader of AutoCAD, AutoCAD Architecture and Civil 3D looks
    for add-ins. The second is where the add-in's status window and the README expect the
    MCP server. An earlier install is replaced as a whole, never copied over, and only once
    both new copies are complete. Files from a downloaded zip carry a mark that stops
    AutoCAD loading the add-in, so the copies are unblocked on the way in.

    Nothing else changes: no registry keys, no AutoCAD settings (SECURELOAD, trusted
    paths), and no MCP client configuration unless the user says yes when asked.
    Uninstall removes the same two folders and the session files the add-in writes.

    Usage:  powershell -ExecutionPolicy Bypass -File install.ps1
            ... -File install.ps1 -Uninstall
            ... -File install.ps1 -RegisterClaudeCode   # register with Claude Code without asking
            ... -File install.ps1 -NoPrompt             # ask nothing; leave Claude Code alone

    A Claude Code entry that already runs another copy of the server is never replaced
    without asking.

    Exit codes: 0 done, 1 failed, 2 something must be closed or confirmed first (AutoCAD,
    an MCP client, another run of this script, or a window with administrator rights),
    3 the files to install are not next to this script.

    Runs on Windows PowerShell 5.1, which ships with Windows, and on pwsh 7, also in
    ConstrainedLanguage mode, which AppLocker and WDAC apply to downloaded scripts: it
    uses only cmdlets and the core types that mode allows.
#>
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [switch]$RegisterClaudeCode,
    [switch]$NoPrompt
)

$ErrorActionPreference = 'Stop'

$here        = $PSScriptRoot
$bundleName  = 'Nodal.AcadMcp.bundle'
$serverName  = 'Nodal.AcadMcp.Server.exe'
$bundleDst   = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\$bundleName"
$appDir      = Join-Path $env:LOCALAPPDATA 'Nodal.AcadMcp'
$serverDst   = Join-Path $appDir 'server'
$instanceDir = Join-Path $appDir 'instances'
$serverExe   = Join-Path $serverDst $serverName
$lockDir     = Join-Path $env:TEMP 'Nodal.AcadMcp.installer.lock'
$mcpName     = 'nodal-acad'
$token       = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$busy        = 'Install.cmd or Uninstall.cmd is already running in another window. Let it finish, then try again.'

function Say([string]$Text = '', [string]$Color = 'Gray') { Write-Host $Text -ForegroundColor $Color }

function Stop-Script([string]$Text, [int]$Code = 1) {
    Say
    Say $Text 'Red'
    exit $Code
}

# A yes/no question; anything but yes is no. Never asks with -NoPrompt, and a window with
# nobody to answer reads as no.
function Confirm-Step([string]$Question) {
    if ($NoPrompt) { return $false }
    try { $answer = Read-Host "$Question [y/N]" } catch { return $false }
    return ($answer -match '^\s*(y|yes)\s*$')
}

# Renames a folder in one step, or fails and leaves it as it was: Windows refuses to rename
# a folder while a file inside it is open. Every move here stays inside one parent folder.
# Move-Item is not used: in Windows PowerShell, when the rename fails it moves the files one
# by one, and a locked file then leaves half the folder behind (measured). Rename-Item does
# not, and unlike [IO.Directory]::Move it also works in ConstrainedLanguage mode.
function Move-Folder([string]$From, [string]$To) {
    Rename-Item -LiteralPath $From -NewName (Split-Path -Leaf $To)
}

# The innermost message, without PowerShell's "Exception calling ..." wrapper.
function Get-Reason($ErrorRecord) {
    $exception = $ErrorRecord.Exception
    while ($exception.InnerException) { $exception = $exception.InnerException }
    return $exception.Message
}

function Get-InstalledVersion([string]$Exe) {
    if (-not (Test-Path -LiteralPath $Exe)) { return $null }
    $version = (Get-Item -LiteralPath $Exe).VersionInfo.ProductVersion
    if (-not $version) { return $null }
    return ($version -split '\+')[0]
}

# One run at a time: two windows would otherwise clear away each other's staging folders.
# The lock is a folder holding the id of the run that owns it. Each run fills a folder of its
# own and then renames it to the lock's name: a rename fails when that name is taken, so of
# two runs started together exactly one gets it (New-Item alone checks, then creates, and
# both can pass the check). A lock left by a window closed half way names a process that
# has gone, and is taken over.
function Read-LockOwner {
    try { return [int](Get-Content -LiteralPath (Join-Path $lockDir 'pid') -TotalCount 1 -ErrorAction Stop) }
    catch { return 0 }
}

function Test-LiveRun([int]$Id) {
    if ($Id -eq 0) { return $false }
    $process = Get-Process -Id $Id -ErrorAction SilentlyContinue
    return ($process -and ($process.ProcessName -eq 'powershell' -or $process.ProcessName -eq 'pwsh'))
}

function Enter-RunLock {
    $mine = "$lockDir.$PID"
    try {
        New-Item -ItemType Directory -Force -Path $mine | Out-Null
        Set-Content -LiteralPath (Join-Path $mine 'pid') -Value $PID -Encoding Ascii
    }
    catch { Stop-Script "Could not create $mine. $(Get-Reason $_)" }

    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            Rename-Item -LiteralPath $mine -NewName (Split-Path -Leaf $lockDir)
            return
        }
        catch {
            if (-not (Test-Path -LiteralPath $lockDir)) { continue }
        }
        $owner = Read-LockOwner
        if (Test-LiveRun $owner) {
            Remove-Item -LiteralPath $mine -Recurse -Force -ErrorAction SilentlyContinue
            Stop-Script $busy 2
        }
        # Gone, or being cleared away by its owner as it finishes: take it over, unless
        # another run took it over first.
        if ((Read-LockOwner) -eq $owner) { Remove-Item -LiteralPath $lockDir -Recurse -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Milliseconds 200
    }
    Remove-Item -LiteralPath $mine -Recurse -Force -ErrorAction SilentlyContinue
    Stop-Script $busy 2
}

function Exit-RunLock {
    if ((Read-LockOwner) -eq $PID) { Remove-Item -LiteralPath $lockDir -Recurse -Force -ErrorAction SilentlyContinue }
}

# Whether this window has administrator rights: whoami then lists the High (or System)
# integrity label. Asked of whoami because the .NET way is not allowed in ConstrainedLanguage.
function Test-Elevated {
    $ErrorActionPreference = 'Continue'
    $whoami = Join-Path $env:SystemRoot 'System32\whoami.exe'
    if (-not (Test-Path -LiteralPath $whoami)) { return $false }
    $groups = (& $whoami /groups 2>$null) -join "`n"
    return ($groups -match 'S-1-16-(12288|16384)\b')
}

# Administrator rights are not needed, and Run as administrator with another account's
# password would put the files in that account's profile instead of the user's own.
function Confirm-Account([string]$Done) {
    if (-not (Test-Elevated)) { return }
    Say "This window has administrator rights. They are not needed, and the files go to the" 'Yellow'
    Say "profile of the account running it, $env:USERNAME, not to whoever is signed in." 'Yellow'
    if (-not (Confirm-Step "Continue for $env:USERNAME?")) {
        Stop-Script "Nothing was $Done. Double-click the .cmd file without Run as administrator; it works for the Windows user who runs it." 2
    }
}

# What is holding the installed files open. AutoCAD locks the add-in it loaded, and an MCP
# client keeps the server running for as long as its session lasts. Nothing is closed for
# the user: they are told what to close. Only this Windows session counts: on a shared
# machine another user's AutoCAD loads that user's own copy, never this one. AutoCAD
# Architecture and Civil 3D run as acad.exe too.
function Get-Blockers {
    $blockers = @()
    $session = (Get-Process -Id $PID).SessionId

    $acad = @(Get-Process -Name 'acad' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session })
    if ($acad.Count -gt 0) {
        $ids = ($acad | ForEach-Object { $_.Id }) -join ', '
        $blockers += "AutoCAD is open (process $ids). Close every AutoCAD, AutoCAD Architecture and Civil 3D window."
    }

    $prefix = $serverDst.TrimEnd('\') + '\'
    $servers = @(Get-Process -Name 'Nodal.AcadMcp.Server' -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq $session } |
        Where-Object {
            $path = $null
            try { $path = $_.Path } catch { }
            # A server whose path cannot be read is counted: better to ask than to fail half way.
            (-not $path) -or $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
        })
    if ($servers.Count -gt 0) {
        $ids = ($servers | ForEach-Object { $_.Id }) -join ', '
        $blockers += "The MCP server is running (process $ids): an MCP client such as Claude Desktop or Claude Code has it open. Quit that client fully, from its icon by the clock too if it has one, or end those sessions."
    }

    return $blockers
}

function Test-EmptyFolder([string]$Dir) {
    return (@(Get-ChildItem -LiteralPath $Dir -Force).Count -eq 0)
}

# Whether a folder at the destination is an earlier install of this, and so safe to replace
# or remove. Anything else there is left alone and the user is told.
function Test-OurBundle([string]$Dir) {
    if (Test-EmptyFolder $Dir) { return $true }
    $manifest = Join-Path $Dir 'PackageContents.xml'
    if (-not (Test-Path -LiteralPath $manifest)) { return $false }
    return [bool](Select-String -LiteralPath $manifest -Pattern 'Name="Nodal AcadMcp"' -SimpleMatch -Quiet)
}

function Test-OurServer([string]$Dir) {
    if (Test-EmptyFolder $Dir) { return $true }
    return (Test-Path -LiteralPath (Join-Path $Dir $serverName))
}

# Folders an interrupted run left beside the destination. Their names do not end in .bundle,
# so AutoCAD's autoloader never reads them.
function Remove-Leftovers([string]$Dst) {
    $parent = Split-Path -Parent $Dst
    $name = Split-Path -Leaf $Dst
    if (-not (Test-Path -LiteralPath $parent)) { return }
    Get-ChildItem -LiteralPath $parent -Directory -Force |
        Where-Object { $_.Name -like "$name.new-*" -or $_.Name -like "$name.old-*" } |
        ForEach-Object {
            $leftover = $_.FullName
            try { Remove-Item -LiteralPath $leftover -Recurse -Force }
            catch { Say "Could not remove $leftover; delete it when nothing is using it." 'Yellow' }
        }
}

function Find-ClaudeCli {
    $command = Get-Command 'claude' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    return $null
}

# Runs the Claude Code command line and returns its exit code. Its messages are shown only
# when asked for: Windows PowerShell turns a native program's error output into exceptions
# when errors stop the script, so this scope lets them through as text.
function Invoke-Claude([string]$Claude, [string[]]$Arguments, [switch]$Quiet) {
    $ErrorActionPreference = 'Continue'
    if ($Quiet) { & $Claude @Arguments *> $null }
    else { & $Claude @Arguments 2>&1 | ForEach-Object { Say "    $_" } }
    return $LASTEXITCODE
}

# What Claude Code has under our name. State: 'none'; 'this', an entry that runs this
# install's server; or 'other'. Command: the line Claude Code shows for it. User: whether it
# is in the user's own settings, the scope this installer registers in.
function Get-ClaudeEntry([string]$Claude) {
    $ErrorActionPreference = 'Continue'
    $lines = @(& $Claude mcp get $mcpName 2>$null | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { return @{ State = 'none'; Command = ''; User = $false } }
    $text = ($lines -join "`n").Replace('/', '\')
    $entry = @{ State = 'other'; Command = ''; User = ($text -match '(?im)^\s*Scope:\s*User') }
    $command = @($lines | Where-Object { $_ -match '^\s*Command:' })
    if ($command.Count -gt 0) { $entry.Command = $command[0].Trim() }
    if ($text.IndexOf($serverExe, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $entry.State = 'this' }
    return $entry
}

# Claude Code installed with npm is a batch file, claude.cmd, and Windows PowerShell passes
# it a path without spaces unquoted, so cmd.exe would act on & ^ % and the like in the
# user's folder name. The command is then shown for the user to run instead.
function Test-SafeArgument([string]$Claude, [string]$Value) {
    if ($Claude -notmatch '\.(cmd|bat)$') { return $true }
    return ($Value -notmatch '[&^%!()<>|]')
}

function Show-ClientSetup([bool]$ClaudeCodeDone, [bool]$HaveCli) {
    $json = $serverExe.Replace('\', '\\')
    Say '  3. Point your MCP client at the server:'
    if ($ClaudeCodeDone) {
        Say '     Claude Code: done. New sessions have the AutoCAD tools.'
    } else {
        Say '     Claude Code, in a terminal:'
        Say "       claude mcp add --scope user $mcpName -- `"$serverExe`"" 'White'
        if (-not $HaveCli) {
            Say '     Claude Code without the claude command, as in the Claude desktop app: with'
            Say '     Claude closed, add the entry below under "mcpServers" in %USERPROFILE%\.claude.json.'
        }
    }
    Say '     Claude Desktop: Settings > Developer > Edit Config, add this inside "mcpServers"'
    Say '     (a comma between it and any entry already there; README.md shows a whole file),'
    Say '     save, then quit Claude Desktop fully and start it again:'
    Say "       `"$mcpName`": { `"command`": `"$json`" }" 'White'
}

# ------------------------------------------------------------------------ uninstall
function Invoke-Uninstall {
    Say "Removing Nodal AcadMcp for Windows user $env:USERNAME." 'Cyan'
    Confirm-Account 'removed'

    $blockers = @(Get-Blockers)
    if ($blockers.Count -gt 0) {
        Stop-Script ("Nothing was removed, because:`n  " + ($blockers -join "`n  ") + "`nThen run Uninstall.cmd again.") 2
    }

    $items = @()
    if (Test-Path -LiteralPath $bundleDst) {
        if (Test-OurBundle $bundleDst) { $items += , @{ Name = 'add-in'; Dst = $bundleDst } }
        else { Say "Left $bundleDst alone: it does not look like a Nodal AcadMcp add-in." 'Yellow' }
    }
    if (Test-Path -LiteralPath $serverDst) {
        if (Test-OurServer $serverDst) { $items += , @{ Name = 'server'; Dst = $serverDst } }
        else { Say "Left $serverDst alone: it does not hold $serverName." 'Yellow' }
    }

    # Both folders are renamed aside before anything is deleted, so a file in use stops the
    # uninstall with the install still whole, rather than half removed.
    $moved = @()
    try {
        foreach ($item in $items) {
            $item.Old = "$($item.Dst).old-$token"
            Move-Folder $item.Dst $item.Old
            $moved += , $item
        }
    }
    catch {
        $reason = Get-Reason $_
        for ($i = $moved.Count - 1; $i -ge 0; $i--) {
            try { Move-Folder $moved[$i].Old $moved[$i].Dst }
            catch { Say "Could not put back $($moved[$i].Dst): $(Get-Reason $_)" 'Yellow' }
        }
        Stop-Script "Nothing was removed: a file is in use. $reason" 1
    }

    $removed = 0
    foreach ($item in $items) {
        try { Remove-Item -LiteralPath $item.Old -Recurse -Force }
        catch { Say "Could not delete everything in $($item.Old); delete it when nothing is using it." 'Yellow' }
        Say "Removed the $($item.Name): $($item.Dst)"
        $removed++
    }
    # One small file per AutoCAD session; with AutoCAD closed they are all stale.
    if (Test-Path -LiteralPath $instanceDir) { Remove-Item -LiteralPath $instanceDir -Recurse -Force }
    Remove-Leftovers $bundleDst
    Remove-Leftovers $serverDst
    if ((Test-Path -LiteralPath $appDir) -and (Test-EmptyFolder $appDir)) { Remove-Item -LiteralPath $appDir -Force }

    if ($removed -eq 0) { Say 'Nodal AcadMcp was not installed for this user; nothing to remove.' }

    $claude = Find-ClaudeCli
    if ($claude) {
        $entry = Get-ClaudeEntry $claude
        if ($entry.State -eq 'this') {
            if (Confirm-Step "Remove the '$mcpName' server from Claude Code?") {
                $code = Invoke-Claude $claude @('mcp', 'remove', $mcpName, '--scope', 'user')
                if ($code -ne 0) { Say "Claude Code did not remove it (exit code $code). Run: claude mcp remove $mcpName" 'Yellow' }
            } else {
                Say "Claude Code still lists '$mcpName'. To remove it: claude mcp remove $mcpName"
            }
        }
        elseif ($entry.State -eq 'other') {
            Say "Claude Code's '$mcpName' runs another copy of the server; it was left as it is."
        }
    }

    Say
    Say 'Done. If Claude Desktop lists the server, remove its entry under "mcpServers"' 'Green'
    Say '(Settings > Developer > Edit Config) and restart Claude Desktop.' 'Green'
    exit 0
}

# ------------------------------------------------------------------------ install
function Invoke-Install {
    $bundleSrc = Join-Path $here $bundleName
    $serverSrc = Join-Path $here 'server'
    if (-not (Test-Path -LiteralPath (Join-Path $bundleSrc 'PackageContents.xml')) -or
        -not (Test-Path -LiteralPath (Join-Path $serverSrc $serverName))) {
        Stop-Script ("The files to install are not next to this script ($here).`n" +
            "Extract the whole zip first (right-click it, Extract All), then run Install.cmd from the extracted folder.") 3
    }

    $newVersion = Get-InstalledVersion (Join-Path $serverSrc $serverName)
    $oldVersion = Get-InstalledVersion $serverExe
    $label = if ($newVersion) { "Nodal AcadMcp $newVersion" } else { 'Nodal AcadMcp' }
    Say "Installing $label for Windows user $env:USERNAME." 'Cyan'
    if ($oldVersion) { Say "It replaces version $oldVersion." }
    Confirm-Account 'installed'

    $blockers = @(Get-Blockers)
    if ($blockers.Count -gt 0) {
        Stop-Script ("Nothing was installed, because:`n  " + ($blockers -join "`n  ") + "`nThen run Install.cmd again.") 2
    }
    if ((Test-Path -LiteralPath $bundleDst) -and -not (Test-OurBundle $bundleDst)) {
        Stop-Script "Nothing was installed: $bundleDst exists and does not look like a Nodal AcadMcp add-in. Move it away first."
    }
    if ((Test-Path -LiteralPath $serverDst) -and -not (Test-OurServer $serverDst)) {
        Stop-Script "Nothing was installed: $serverDst exists and does not hold $serverName. Move it away first."
    }

    $items = @(
        @{ Name = 'add-in'; Src = $bundleSrc; Dst = $bundleDst },
        @{ Name = 'server'; Src = $serverSrc; Dst = $serverDst }
    )

    # Copy both into new folders beside their destinations first, so a failed copy leaves the
    # earlier install untouched. Downloaded files are unblocked here.
    try {
        foreach ($item in $items) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $item.Dst) | Out-Null
            $item.Stage = "$($item.Dst).new-$token"
            Copy-Item -LiteralPath $item.Src -Destination $item.Stage -Recurse -Force
            Get-ChildItem -LiteralPath $item.Stage -Recurse -File -Force | Unblock-File
        }
    }
    catch {
        foreach ($item in $items) {
            if ($item.Stage -and (Test-Path -LiteralPath $item.Stage)) { Remove-Item -LiteralPath $item.Stage -Recurse -Force -ErrorAction SilentlyContinue }
        }
        Stop-Script "Nothing was installed: copying the files failed. $(Get-Reason $_)"
    }

    # Then swap them in. Renaming a folder fails while anything inside it is open, so the
    # earlier install is either moved aside whole or not touched; on any failure every move
    # is undone.
    $done = @()
    try {
        foreach ($item in $items) {
            $item.Old = $null
            if (Test-Path -LiteralPath $item.Dst) {
                $item.Old = "$($item.Dst).old-$token"
                Move-Folder $item.Dst $item.Old
            }
            $done += , $item
            Move-Folder $item.Stage $item.Dst
        }
    }
    catch {
        $reason = Get-Reason $_
        $undone = $true
        for ($i = $done.Count - 1; $i -ge 0; $i--) {
            $item = $done[$i]
            try {
                if (-not (Test-Path -LiteralPath $item.Stage) -and (Test-Path -LiteralPath $item.Dst)) {
                    Move-Folder $item.Dst $item.Stage
                }
                if ($item.Old -and (Test-Path -LiteralPath $item.Old)) {
                    Move-Folder $item.Old $item.Dst
                }
            }
            catch {
                $undone = $false
                Say "Could not put back $($item.Dst): $(Get-Reason $_)" 'Yellow'
            }
        }
        foreach ($item in $items) {
            if (Test-Path -LiteralPath $item.Stage) { Remove-Item -LiteralPath $item.Stage -Recurse -Force -ErrorAction SilentlyContinue }
        }
        if ($undone) { Stop-Script "Nothing was installed: a file is in use or cannot be moved. $reason" }
        Stop-Script ("The install stopped part way and could not be undone fully. $reason`n" +
            "Close whatever is using the files, then run Install.cmd again to finish it.")
    }

    foreach ($item in $items) {
        if ($item.Old) {
            try { Remove-Item -LiteralPath $item.Old -Recurse -Force }
            catch { Say "Installed, but could not remove the old copy at $($item.Old); delete it later." 'Yellow' }
        }
        Remove-Leftovers $item.Dst
    }

    Say
    Say "$label is installed." 'Green'
    Say "  Add-in: $bundleDst"
    Say "  Server: $serverExe"

    # Claude Code, if its command line is installed: register the server for every folder.
    $claudeCodeDone = $false
    $claude = Find-ClaudeCli
    if ($claude) {
        $entry = Get-ClaudeEntry $claude
        $addArgs = @('mcp', 'add', '--scope', 'user', $mcpName, '--', $serverExe)
        if ($entry.State -eq 'this') {
            Say
            Say "Claude Code already runs this server as '$mcpName'."
            $claudeCodeDone = $true
        }
        elseif (-not (Test-SafeArgument $claude $serverExe)) {
            Say
            Say "Claude Code was not set up: its command line is a batch file here, and the server's" 'Yellow'
            Say 'path has characters a batch file misreads. Run the command below yourself.' 'Yellow'
        }
        elseif ($entry.State -eq 'other') {
            Say
            Say "Claude Code already has a server named '$mcpName' that runs another copy:"
            if ($entry.Command) { Say "    $($entry.Command)" }
            if ($entry.User -and (Confirm-Step 'Point it at this install instead?')) {
                $code = Invoke-Claude $claude @('mcp', 'remove', $mcpName, '--scope', 'user')
                if ($code -eq 0) { $code = Invoke-Claude $claude $addArgs }
                if ($code -eq 0) { $claudeCodeDone = $true }
                else { Say "Claude Code did not take the change (exit code $code)." 'Yellow' }
            }
            elseif ($entry.User) {
                Say "It was left as it is. To point it here, run: claude mcp remove $mcpName --scope user"
                Say 'and then the claude mcp add command below.'
            }
            else {
                Say "It is set for one project or folder, not for your user, so it was left as it is."
                Say "See: claude mcp get $mcpName"
            }
        }
        elseif ($RegisterClaudeCode -or (Confirm-Step 'Register the server with Claude Code, for every folder?')) {
            $code = Invoke-Claude $claude $addArgs
            if ($code -eq 0) { $claudeCodeDone = $true }
            else { Say "Claude Code did not register it (exit code $code)." 'Yellow' }
        }
    }

    Say
    Say 'Next:' 'Cyan'
    Say '  1. Start AutoCAD 2027, AutoCAD Architecture 2027 or Civil 3D 2027. When it asks about'
    Say '     the unsigned file Nodal.AcadMcp.Addin.dll, choose Load Once.'
    Say '  2. On the Add-ins tab, click Start on the Nodal MCP panel.'
    Show-ClientSetup $claudeCodeDone ([bool]$claude)
    Say
    Say 'Read README.md and SECURITY.md in this folder before starting the bridge: it lets an' 'Yellow'
    Say 'AI agent run code inside AutoCAD. Uninstall.cmd here removes everything this installed.' 'Yellow'
    exit 0
}

Enter-RunLock
try {
    if ($Uninstall) { Invoke-Uninstall } else { Invoke-Install }
}
finally {
    Exit-RunLock
}
