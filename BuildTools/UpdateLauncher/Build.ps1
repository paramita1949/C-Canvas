param(
 [Parameter(Mandatory=$true)][string]$PackagePath,
 [Parameter(Mandatory=$true)][string]$PackageSha256,
 [Parameter(Mandatory=$true)][string]$OutputDirectory,
 [string]$Version,
 [switch]$FrameworkDependent
)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if(!$Version){[xml]$project=Get-Content -LiteralPath (Join-Path $repo 'ImageColorChanger.csproj');$Version=[string]($project.Project.PropertyGroup.Version|Where-Object {$_}|Select-Object -First 1)}
if($Version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or $PackageSha256 -notmatch '^[a-fA-F0-9]{64}$'){throw 'INVALID_PACKAGE_IDENTITY'}
$package=(Resolve-Path -LiteralPath $PackagePath).Path
if((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $PackageSha256){throw 'PACKAGE_HASH_MISMATCH'}
$output=[IO.Path]::GetFullPath($OutputDirectory)
if($output -eq $repo -or $output.StartsWith($repo+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'OUTPUT_MUST_BE_OUTSIDE_SOURCE_REPOSITORY'}
New-Item -ItemType Directory -Path $output -Force | Out-Null
if(Test-Path -LiteralPath (Join-Path $output 'Canvas-Update.exe')){throw 'OUTPUT_EXE_EXISTS_USE_NEW_OUTPUT_DIRECTORY'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($package)
try {
 $manifest=$zip.GetEntry('canvas-update.json')
 if(!$manifest -or $manifest.Length -gt 2MB){throw 'UPDATE_MANIFEST_REQUIRED'}
 $reader=[IO.StreamReader]::new($manifest.Open());try{$manifestText=$reader.ReadToEnd()}finally{$reader.Dispose()}
 $value=$manifestText|ConvertFrom-Json
 if($value.version -ne $Version -or $value.schema_version -ne 1 -or $value.package_type -ne 'update'){throw 'UPDATE_MANIFEST_IDENTITY_MISMATCH'}
 # Hash raw bytes, not a reserialized manifest. The EXE also verifies every file.
 $hash=[Security.Cryptography.SHA256]::Create();$stream=$manifest.Open()
 try{$manifestHash=([BitConverter]::ToString($hash.ComputeHash($stream))).Replace('-','').ToLowerInvariant()}finally{$stream.Dispose();$hash.Dispose()}
} finally {$zip.Dispose()}
$metadata=Join-Path $output 'payload.json'
@{Version=$Version;Sha256=$PackageSha256.ToLowerInvariant();ManifestSha256=$manifestHash}|ConvertTo-Json|Set-Content -LiteralPath $metadata -Encoding UTF8
$args=@('publish',(Join-Path $PSScriptRoot 'CanvasUpdateLauncher.csproj'),'-c','Release','-o',$output,('-p:PayloadZip='+$package),('-p:PayloadMetadata='+$metadata),('-p:Version='+$Version))
if($FrameworkDependent){$args+=@('--self-contained','false','-p:EnableCompressionInSingleFile=false')}
& dotnet @args
if($LASTEXITCODE -ne 0){throw ('UPDATER_BUILD_FAILED '+$LASTEXITCODE)}
$exe=Join-Path $output 'Canvas-Update.exe'
$process=Start-Process -FilePath $exe -ArgumentList @('--verify-payload','--result',('"'+(Join-Path $output 'payload-verification.json')+'"')) -WindowStyle Hidden -PassThru -Wait
if($process.ExitCode -ne 0){throw ('EMBEDDED_PAYLOAD_VERIFICATION_FAILED '+(Get-Content -LiteralPath (Join-Path $output 'payload-verification.json') -Raw))}
'UPDATER_EXE='+$exe
'UPDATER_SHA256='+(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
'PAYLOAD_VERIFIED=TRUE'
