<#
.SYNOPSIS
    Deploy BluePrinceAPI.dll and RoomLab.dll to the game's BepInEx plugins
    folder, refusing to ship the wrong or a stale build.

.DESCRIPTION
    Guards are inherited from the Bridge project's deploy script, where each one
    exists because it caught a real mistake:

      1. Configuration must be Debug (non-Debug needs an explicit switch).
      2. Source must actually live under bin\<Configuration>\.
      3. Source must NOT be byte-identical to the other configuration's output.
         A path can say "Debug" while holding a file copied from a Release build.
      4. Source must be newer than every .cs it is built from (staleness).
      5. Target must not be locked -- i.e. the game must be closed.
      6. Post-copy SHA-256 verification.

    Deployment is TWO-PHASE: every project is validated first, and nothing is
    copied unless all of them pass. A half-deployed pair is worse than a refused
    one, because BluePrinceAPI and RoomLab are version-coupled -- a new RoomLab
    against an old API fails in ways that look like API bugs.

    Guard 4 is per-project and follows references: RoomLab is checked against
    its OWN sources and against BluePrinceAPI's, because it compiles against
    them. Editing an API source and deploying only RoomLab is exactly the kind
    of skew this is here to stop.

.EXAMPLE
    powershell -File deploy.ps1
    powershell -File deploy.ps1 -WhatIf
    powershell -File deploy.ps1 -Project RoomLab
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string] $GameRoot = "C:\Program Files (x86)\Steam\steamapps\common\Blue Prince",
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $AllowNonDebug,
    [ValidateSet('BluePrinceAPI', 'RoomLab')]
    [string[]] $Project,

    # Where the Unity exporter WRITES its bundles - the head of the chain. This is
    # machine-specific, like $GameRoot above; override it, or pass '' to skip the
    # check. See games/blue-prince/environment.md, "Where things live".
    [string] $BundleSource = ''
)

$ErrorActionPreference = 'Stop'

# ── ONE PLACE FOR MACHINE-SPECIFIC PATHS ─────────────────────────────────────
#
# $BundleSource used to default to a path under a personal home directory, which is
# fine on one machine and wrong in a public repository. Rather than invent a second
# mechanism for PowerShell, this reads the SAME Local.props the build uses - it is
# gitignored and holds UnityProjectDir - and derives the bundle folder from it.
#
# Absent, $BundleSource stays empty and the bundle freshness check is SKIPPED rather
# than failing: it compares against a folder outside this repository, and not having
# that folder is a normal state, not an error.
if (-not $BundleSource) {
    $localProps = Join-Path $PSScriptRoot 'Local.props'
    if (Test-Path $localProps) {
        try {
            $unityDir = ([xml] (Get-Content $localProps -Raw)).Project.PropertyGroup.UnityProjectDir
            if ($unityDir) { $BundleSource = Join-Path ([string] $unityDir).Trim() 'Bundles' }
        } catch {
            Write-Host ("  note: Local.props could not be read ($($_.Exception.Message)); " +
                        "skipping the bundle freshness check.") -ForegroundColor DarkYellow
        }
    }
}

function Fail([string] $msg) {
    Write-Host ""
    Write-Host "  DEPLOY REFUSED " -ForegroundColor Black -BackgroundColor Red -NoNewline
    Write-Host " $msg" -ForegroundColor Red
    Write-Host ""
    exit 1
}

function Ok([string] $msg) {
    Write-Host "  ok  " -ForegroundColor Black -BackgroundColor Green -NoNewline
    Write-Host " $msg"
}

$repoRoot = $PSScriptRoot
$otherCfg = if ($Configuration -eq 'Debug') { 'Release' } else { 'Debug' }

# Name       = project dir and assembly name (they match by convention)
# SourceDirs = every project whose .cs files this assembly is built from,
#              itself included. Drives the staleness guard.
# Content    = subfolders of the build output shipped beside the DLL. For
#              RoomLab that is the AssetBundle, which carries the room manifest
#              and all its geometry - a room ships as one file. For BluePrinceAPI
#              it is docs/, because the XML summaries name API-NOTES.md and a
#              pointer to a file that stayed in the repo is a dead reference.
$allProjects = @(
    [pscustomobject]@{ Name = 'BluePrinceAPI'; SourceDirs = @('BluePrinceAPI');            Content = @('docs') }
    [pscustomobject]@{ Name = 'RoomLab';       SourceDirs = @('RoomLab', 'BluePrinceAPI'); Content = @('bundles') }
)

if ($Project) {
    $allProjects = @($allProjects | Where-Object { $Project -contains $_.Name })
    if (-not $allProjects) { Fail "no known project matched -Project." }
}

Write-Host ""
Write-Host "BluePrinceAPI deploy" -ForegroundColor Cyan
Write-Host "  configuration : $Configuration"
Write-Host "  game root     : $GameRoot"
Write-Host "  projects      : $(($allProjects | ForEach-Object { $_.Name }) -join ', ')"
Write-Host ""

# --- Guard 1: configuration (global) ----------------------------------------
if ($Configuration -ne 'Debug' -and -not $AllowNonDebug) {
    Fail "configuration is '$Configuration'. Pass -AllowNonDebug to mean it."
}
Ok "configuration"

# =============================================================================
# PHASE A -- validate everything. No file is written in this phase.
# =============================================================================
$plan = @()

foreach ($p in $allProjects) {
    Write-Host ""
    Write-Host "  [$($p.Name)]" -ForegroundColor Cyan

    $projDir   = Join-Path $repoRoot $p.Name
    $source    = Join-Path $projDir  "bin\$Configuration\net6.0\$($p.Name).dll"
    $otherDll  = Join-Path $projDir  "bin\$otherCfg\net6.0\$($p.Name).dll"
    $pluginDir = Join-Path $GameRoot "BepInEx\plugins\$($p.Name)"
    $target    = Join-Path $pluginDir "$($p.Name).dll"

    # --- Guard 2: source exists, under the right bin dir --------------------
    if (-not (Test-Path $source)) {
        Fail "$($p.Name): no build at '$source'. Run: dotnet build BluePrinceAPI.sln"
    }
    if ($source -notmatch [regex]::Escape("bin\$Configuration\")) {
        Fail "$($p.Name): source path does not live under bin\$Configuration\."
    }
    Ok "source present"

    # --- Guard 3: not byte-identical to the other configuration -------------
    if (Test-Path $otherDll) {
        $hSrc   = (Get-FileHash $source   -Algorithm SHA256).Hash
        $hOther = (Get-FileHash $otherDll -Algorithm SHA256).Hash
        if ($hSrc -eq $hOther) {
            Fail "$($p.Name): source is byte-identical to the $otherCfg build. Wrong file in the $Configuration path."
        }
        Ok "distinct from $otherCfg build"
    } else {
        Ok "no $otherCfg build to compare against"
    }

    # --- Guard 4: staleness, across every project it is built from ----------
    $srcTime = (Get-Item $source).LastWriteTimeUtc
    $newer   = @()
    foreach ($dir in $p.SourceDirs) {
        $newer += Get-ChildItem -Path (Join-Path $repoRoot $dir) -Filter *.cs -Recurse -File |
                  Where-Object { $_.FullName -notlike '*\bin\*' -and $_.FullName -notlike '*\obj\*' } |
                  Where-Object { $_.LastWriteTimeUtc -gt $srcTime }
    }
    if ($newer) {
        Write-Host ""
        $newer | ForEach-Object { Write-Host "      newer: $($_.FullName)" -ForegroundColor Yellow }
        Fail "$($p.Name): build is older than $($newer.Count) source file(s). Rebuild first."
    }
    if ($p.SourceDirs.Count -gt 1) {
        Ok "build is current (vs $($p.SourceDirs -join ', '))"
    } else {
        Ok "build is current"
    }

    # --- Guard 4b: content folders are current in the build output ----------
    # Guard 4 only looks at *.cs, so a changed asset bundle was invisible to it.
    # The content copy below ships from the BUILD OUTPUT, and MSBuild only
    # refreshes that during a build - so replacing a bundle in the project and
    # deploying without rebuilding shipped the previous one while reporting
    # "1 file(s) verified". The copy really was verified; it verified the wrong
    # source. Compare project content against build output and refuse on drift.
    $buildDir = Split-Path $source -Parent
    foreach ($sub in $p.Content) {
        $projContent  = Join-Path $projDir  $sub
        $buildContent = Join-Path $buildDir $sub
        if (-not (Test-Path $projContent)) { continue }

        $stale = @()
        foreach ($f in @(Get-ChildItem -Path $projContent -File -Recurse)) {
            $rel = $f.FullName.Substring($projContent.Length).TrimStart('\')
            $out = Join-Path $buildContent $rel
            if (-not (Test-Path $out)) { $stale += "$rel (missing from build output)"; continue }
            if ((Get-FileHash $f.FullName -Algorithm SHA256).Hash -ne
                (Get-FileHash $out        -Algorithm SHA256).Hash) {
                $stale += "$rel (differs from build output)"
            }
        }
        if ($stale) {
            Write-Host ""
            $stale | ForEach-Object { Write-Host "      stale: $sub\$_" -ForegroundColor Yellow }
            Fail "$($p.Name): '$sub' content differs from the build output. Rebuild first."
        }
        Ok "'$sub' content current"

        # --- Guard 4c: content matches what the EXPORTER produced -----------
        # Guard 4b compares project -> build output -> deployed, and that chain can
        # be perfectly consistent while every link is stale, because it never looks
        # at where the content CAME FROM. Not hypothetical: this script reported
        # "'bundles' content current" over an example_room that was 45 minutes and
        # 8 bytes behind Unity's export, and all three copies agreed with each
        # other the whole time.
        #
        # SKIPPED, not failed, when $BundleSource is absent - it lives outside this
        # repo and will not exist on another machine or in CI.
        if ($sub -eq 'bundles' -and $BundleSource -and (Test-Path $BundleSource)) {
            $drift = @()
            foreach ($f in @(Get-ChildItem -Path $projContent -File)) {
                $origin = Join-Path $BundleSource $f.Name
                # Only files the exporter actually owns. A bundle here and not
                # there is fine: this repo may ship content built elsewhere.
                if (-not (Test-Path $origin)) { continue }
                if ((Get-FileHash $f.FullName -Algorithm SHA256).Hash -ne
                    (Get-FileHash $origin     -Algorithm SHA256).Hash) {
                    $drift += $f.Name
                }
            }
            if ($drift) {
                Write-Host ""
                $drift | ForEach-Object { Write-Host "      behind the exporter: $sub\$_" -ForegroundColor Yellow }
                Fail ("$($p.Name): '$sub' is older than Unity's export. Copy from " +
                      "$BundleSource, then rebuild. (Re-export in Unity first if that " +
                      "output is itself stale.)")
            }
            Ok "'$sub' matches the exporter"
        }
    }

    # --- Guard 5: target not locked (game closed) ---------------------------
    if (Test-Path $target) {
        try {
            $fs = [System.IO.File]::Open($target, 'Open', 'ReadWrite', 'None')
            $fs.Close()
        } catch {
            Fail "$($p.Name): target is locked. Close the game before deploying."
        }
    }
    Ok "target writable"

    $plan += [pscustomobject]@{
        Name      = $p.Name
        Source    = $source
        Target    = $target
        PluginDir = $pluginDir
        BuildDir  = (Split-Path $source -Parent)
        Content   = $p.Content
    }
}

# =============================================================================
# PHASE B -- copy. Reached only when every project above passed.
# =============================================================================
Write-Host ""

foreach ($item in $plan) {
    if (-not (Test-Path $item.PluginDir)) {
        if ($PSCmdlet.ShouldProcess($item.PluginDir, "create plugin directory")) {
            New-Item -ItemType Directory -Path $item.PluginDir -Force | Out-Null
        }
    }

    if ($PSCmdlet.ShouldProcess($item.Target, "copy $($item.Name).dll")) {
        Copy-Item $item.Source $item.Target -Force

        # --- Guard 6: post-copy verification --------------------------------
        $hSrc = (Get-FileHash $item.Source -Algorithm SHA256).Hash
        $hTgt = (Get-FileHash $item.Target -Algorithm SHA256).Hash
        if ($hSrc -ne $hTgt) {
            Fail "$($item.Name): post-copy hash mismatch. Deployment is NOT trustworthy."
        }

        $short = $hTgt.Substring(0, 16)
        $size  = (Get-Item $item.Target).Length
        Write-Host "  DEPLOYED " -ForegroundColor Black -BackgroundColor Green -NoNewline
        Write-Host " $($item.Name).dll  SHA-256 $short  $size bytes"

        # --- The XML doc file, beside its DLL --------------------------------
        #
        # A consumer's IDE reads <Assembly>.xml from next to the assembly it is
        # referencing. Ship the DLL alone and every <summary> in it is invisible.
        # Not fatal if absent - a Release build or an older props file may not
        # generate one - so this reports and moves on rather than failing.
        $xmlSrc = [System.IO.Path]::ChangeExtension($item.Source, '.xml')
        $xmlTgt = [System.IO.Path]::ChangeExtension($item.Target, '.xml')
        if (Test-Path $xmlSrc) {
            Copy-Item $xmlSrc $xmlTgt -Force
            Write-Host "  DEPLOYED " -ForegroundColor Black -BackgroundColor Green -NoNewline
            Write-Host " $($item.Name).xml  $((Get-Item $xmlTgt).Length) bytes  (IntelliSense for consumers)"
        }
        else {
            Write-Host "       no $($item.Name).xml in the build output; consumers get no summaries." -ForegroundColor DarkYellow
        }
    }

    # --- Content folders, verified per file -----------------------------------
    foreach ($sub in $item.Content) {
        $csrc = Join-Path $item.BuildDir $sub
        if (-not (Test-Path $csrc)) {
            Write-Host "       no '$sub' content in build output, skipped" -ForegroundColor DarkGray
            continue
        }
        $cdst = Join-Path $item.PluginDir $sub

        if ($PSCmdlet.ShouldProcess($cdst, "copy '$sub' content")) {
            if (-not (Test-Path $cdst)) { New-Item -ItemType Directory -Path $cdst -Force | Out-Null }

            $files = @(Get-ChildItem -Path $csrc -File -Recurse)
            foreach ($f in $files) {
                $rel   = $f.FullName.Substring($csrc.Length).TrimStart('\')
                $to    = Join-Path $cdst $rel
                $toDir = Split-Path $to -Parent
                if (-not (Test-Path $toDir)) { New-Item -ItemType Directory -Path $toDir -Force | Out-Null }

                Copy-Item $f.FullName $to -Force

                if ((Get-FileHash $f.FullName -Algorithm SHA256).Hash -ne
                    (Get-FileHash $to        -Algorithm SHA256).Hash) {
                    Fail "$($item.Name): content copy mismatch on '$rel'."
                }
            }

            # PRUNE what the build no longer produces.
            #
            # Copying alone leaves a removed file deployed forever. That is not
            # cosmetic: a stale bundle stays loadable, so a room deleted from the
            # project keeps registering, and the next person to read the plugins
            # folder sees content no source produces. Hit exactly this when
            # `blueprince-doors` was retired - it sat in the deployed folder until
            # removed by hand, and the deploy reported "2 file(s) verified" while
            # three were present.
            #
            # Only ever inside a Content folder we own, and only files the build
            # does not produce. Directories are left alone.
            $keep = @{}
            foreach ($f in $files) {
                $keep[$f.FullName.Substring($csrc.Length).TrimStart('\')] = $true
            }
            $pruned = 0
            foreach ($f in @(Get-ChildItem -Path $cdst -File -Recurse)) {
                $rel = $f.FullName.Substring($cdst.Length).TrimStart('\')
                if ($keep.ContainsKey($rel)) { continue }
                Remove-Item $f.FullName -Force
                Write-Host "      pruned: $sub\$rel (not in build output)" -ForegroundColor Yellow
                $pruned++
            }

            Write-Host "  DEPLOYED " -ForegroundColor Black -BackgroundColor Green -NoNewline
            Write-Host " $($item.Name)/$sub  $($files.Count) file(s) verified" -NoNewline
            if ($pruned -gt 0) { Write-Host ", $pruned pruned" } else { Write-Host "" }
        }
    }
}

if ($WhatIfPreference) {
    Write-Host ""
    Write-Host "  (WhatIf) nothing copied." -ForegroundColor Yellow
}
Write-Host ""
