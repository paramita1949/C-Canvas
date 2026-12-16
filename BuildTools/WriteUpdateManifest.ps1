param([Parameter(Mandatory=$true)][string]$PackageRoot,[Parameter(Mandatory=$true)][string]$Version,[ValidateSet('update','full')][string]$PackageType='update')
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($PackageRoot).TrimEnd('\','/')
if(!(Test-Path -LiteralPath $root -PathType Container) -or $Version -notmatch '^\d+\.\d+\.\d+\.\d+$'){throw 'INVALID_PACKAGE'}
function Hash([string]$path){$sha=[Security.Cryptography.SHA256]::Create();$stream=[IO.File]::OpenRead($path);try{([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','').ToLowerInvariant()}finally{$stream.Dispose();$sha.Dispose()}}
$files=[Collections.Generic.List[object]]::new()
foreach($file in Get-ChildItem -LiteralPath $root -File -Recurse){
 $relative=$file.FullName.Substring($root.Length+1).Replace('\','/')
 if($relative -eq 'canvas-update.json'){continue}
 if(($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $relative -match '^(data|\.git)/' -or $file.Name -match '^(config\.json|appsettings\.json|license\.json|\.auth.*)$|\.(db(-wal|-shm)?|sqlite3?|hdp|ym|ymproj|nrproj)$'){throw ('PROTECTED_PACKAGE_FILE '+$relative)}
 $files.Add([pscustomobject]@{path=$relative;sha256=(Hash $file.FullName);size=$file.Length})
}
if($files.Count -eq 0 -or $files.Count -gt 8192){throw 'INVALID_FILE_COUNT'}
$manifest=@{schema_version=1;version=$Version;package_type=$PackageType;files=@($files.ToArray()|Sort-Object path);delete=@()}
[IO.File]::WriteAllText((Join-Path $root 'canvas-update.json'),(ConvertTo-Json -InputObject $manifest -Depth 6),[Text.UTF8Encoding]::new($false))
Write-Output ('MANIFEST_SHA256='+(Hash (Join-Path $root 'canvas-update.json')))
Write-Output ('FILES='+$files.Count)
