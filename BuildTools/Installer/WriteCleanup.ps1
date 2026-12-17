param([Parameter(Mandatory=$true)][string]$BaselineManifest,[Parameter(Mandatory=$true)][string]$NewManifest,[Parameter(Mandatory=$true)][string]$OutputFile)
$ErrorActionPreference='Stop'
$old=Get-Content -LiteralPath $BaselineManifest -Raw -Encoding UTF8|ConvertFrom-Json
$new=Get-Content -LiteralPath $NewManifest -Raw -Encoding UTF8|ConvertFrom-Json
if($old.schema_version -ne 1 -or $new.schema_version -ne 1 -or !$old.files -or !$new.files){throw 'INVALID_PROGRAM_MANIFEST'}
$newPaths=@{};foreach($f in $new.files){$newPaths[[string]$f.path]=$true}
$lines=[Collections.Generic.List[string]]::new();$seen=@{}
foreach($f in $old.files){
 $relative=[string]$f.path
 if($newPaths.ContainsKey($relative)){continue}
 if($relative -match '(^|/)(\.|\.\.)($|/)|[:\\*?"<>|]' -or $relative.StartsWith('/') -or $relative -match '^(data|\.git)/' -or $relative -match '(^|/)(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)'){throw 'UNSAFE_OLD_PROGRAM_PATH'}
 if($relative -notmatch '\.(dll|exe|pak)$'){continue}
 if([string]$f.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or $seen.ContainsKey($relative)){throw 'INVALID_OLD_PROGRAM_HASH'}
 $seen[$relative]=$true;$lines.Add(([string]$f.sha256).ToLowerInvariant()+'|'+$relative.Replace('/','\'))
}
[IO.File]::WriteAllLines([IO.Path]::GetFullPath($OutputFile),$lines,[Text.UTF8Encoding]::new($false))
'INSTALLER_CLEANUP_FILES='+$lines.Count
