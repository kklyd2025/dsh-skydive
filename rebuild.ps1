#Requires -Version 7.3
$ErrorActionPreference='Stop'
$repo=$PSScriptRoot
$work=New-Item -ItemType Directory -Path "$repo/.scratch/rebuild-$([guid]::NewGuid().ToString('N'))" -Force
$env:TEMP=$env:TMP=$env:TMPDIR=$work.FullName
Copy-Item -Path "$repo/src/*","$repo/windows","$repo/build.ps1","$repo/icon.png","$repo/locale" -Destination $work.FullName -Recurse
& "$work/package-plus.ps1"
