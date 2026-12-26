param([string]$DshRoot=(Join-Path $HOME '.dsh'))
$ErrorActionPreference='Stop'
$DshRoot=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DshRoot)
$profileDir = Join-Path $DshRoot 'profiles\desktop'
$manifest = Join-Path $profileDir 'package.json'
$dest = Join-Path $DshRoot 'plugins\dsh-skydive'
$link = Join-Path $profileDir 'node_modules\dsh-skydive'
$pkg = Get-Content $manifest -Raw | ConvertFrom-Json
$existing = Get-Item -LiteralPath $link -Force -ErrorAction SilentlyContinue
if ($existing -and ($existing.LinkType -ne 'Junction' -or $existing.Target -ne $dest)) { throw 'Unexpected plugin link. No changes made.' }
if ((Test-Path $dest) -or $pkg.dependencies.'dsh-skydive' -or $pkg.dsh.profile.bundles -contains 'dsh-skydive') { throw 'Existing installation detected' }
$originalHash = (Get-FileHash $manifest).Hash
Copy-Item $manifest "$manifest.bak-skydive-$(Get-Date -Format yyyyMMddHHmmss)"
& (Join-Path $PSScriptRoot 'deploy.ps1') -PluginRoot $dest -FirstInstall
if (!$existing) { New-Item -ItemType Junction -Path $link -Target $dest | Out-Null }
if ((Get-FileHash $manifest).Hash -ne $originalHash) { throw 'DSH profile changed during installation. Registration skipped.' }
$pkg.dependencies | Add-Member -NotePropertyName 'dsh-skydive' -NotePropertyValue 'link:../../plugins/dsh-skydive'
$pkg.dsh.profile.bundles += 'dsh-skydive'
[IO.File]::WriteAllText($manifest,($pkg|ConvertTo-Json -Depth 80),[Text.UTF8Encoding]::new($false))
Write-Output "Installed $dest"
