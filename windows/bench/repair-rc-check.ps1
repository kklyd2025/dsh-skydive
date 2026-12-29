#Requires -Version 7.3
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../PlusArchive.ps1"
$archive="$PSScriptRoot/../../test-output/dsh-skydive-plus-0.8.35-rc.1.tgz"
# Digest recorded in ACCEPTANCE.md before the offline utility existed.
if((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne 'C84D3E1FD68D7E9E3B77D1E3700C81AAE3E56C46C618875148F7A9210868226B'){
 throw 'Historical RC fixture changed'
}
$rc=Read-SkydivePlusArchive -Archive $archive -Sha512 '83D334172ADB230F8D4B4194911982D4E6619EA11A74A1F0A64FD345FC5FCF1728E535DADF68911930BF3178FFC6808194272BB1D961F240B5B0A599EE3CF200'
if($rc.Version -cne '0.8.35-rc.1' -or $rc.Files.Count -ne 8){throw 'Unexpected RC members'}
'PASS historical RC verified by recorded SHA256 and pinned SHA512, eight members read in memory only'
