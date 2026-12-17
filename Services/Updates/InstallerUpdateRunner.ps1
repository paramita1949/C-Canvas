param([Parameter(Mandatory=$true)][string]$PlanPath,[switch]$ValidateOnly)
$ErrorActionPreference='Stop'
$plan=Get-Content -LiteralPath $PlanPath -Raw -Encoding UTF8|ConvertFrom-Json
$root=Split-Path -Parent ([IO.Path]::GetFullPath($PlanPath))
function Validate-Package {
 if($plan.TargetVersion -notmatch '^\d+\.\d+\.\d+\.\d+$' -or $plan.SessionId -notmatch '^[a-fA-F0-9]{32}$' -or $plan.Sha256 -notmatch '^[a-fA-F0-9]{64}$'){throw 'INVALID_INSTALLER_IDENTITY'}
 $file=[IO.Path]::GetFullPath($plan.FilePath);$install=[IO.Path]::GetFullPath($plan.InstallRoot).TrimEnd('\','/')
 if(!(Test-Path -LiteralPath $install -PathType Container) -or !(Test-Path -LiteralPath $file -PathType Leaf) -or [IO.Path]::GetExtension($file) -ne '.exe'){throw 'INVALID_INSTALLER_PATH'}
 if($file.StartsWith($install+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'INSTALLER_INSIDE_TARGET'}
 foreach($p in @($file,$install)){for($current=$p;$current;$current=Split-Path -Parent $current){if((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'LINK_PATH_REJECTED'}}}
 if((Get-Item -LiteralPath $file).Length -ne $plan.Size -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $plan.Sha256){throw 'INSTALLER_HASH_MISMATCH'}
 $s=[IO.File]::OpenRead($file);try{if($s.ReadByte() -ne 77 -or $s.ReadByte() -ne 90){throw 'INVALID_EXE'}}finally{$s.Dispose()}
 if($plan.AuthorizationExpiresAt -le [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -or $plan.AuthorizationExpiresAt -gt [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+120){throw 'AUTHORIZATION_EXPIRED'}
}
function State([string]$value,[string]$error=''){@{State=$value;Error=$error;UpdatedUtc=[DateTime]::UtcNow.ToString('O')}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $root 'state.json') -Encoding UTF8}
Validate-Package
if($ValidateOnly){'INSTALLER_VALIDATION_PASS';exit 0}
try{
 State 'Preparing'
 @{SessionId=$plan.SessionId;Pid=$PID}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $root 'ready.json') -Encoding UTF8
 $deadline=[DateTime]::UtcNow.AddSeconds(90)
 while($plan.ParentPid -gt 0){
  if(Test-Path -LiteralPath (Join-Path $root 'cancel')){State 'Cancelled';exit 0}
  $p=Get-Process -Id $plan.ParentPid -ErrorAction SilentlyContinue
  if(!$p -or $p.StartTime.ToUniversalTime().Ticks -ne $plan.ParentStartTicks){break}
  if([DateTime]::UtcNow -gt $deadline){throw 'PARENT_EXIT_TIMEOUT'};Start-Sleep -Milliseconds 100
 }
 if(Test-Path -LiteralPath (Join-Path $root 'cancel')){State 'Cancelled';exit 0}
 Validate-Package
 State 'Installing'
 # Fixed Inno Setup interface. No arbitrary commands, removal paths, or flags from the server.
 $start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$plan.FilePath;$start.WorkingDirectory=Split-Path -Parent $plan.FilePath;$start.UseShellExecute=$true
 $start.Arguments='/SP- /NORESTART /DIR="'+$plan.InstallRoot+'"'
 $process=[Diagnostics.Process]::Start($start);if(!$process){throw 'INSTALLER_START_FAILED'};$process.WaitForExit();$code=$process.ExitCode
 if($code -ne 0){throw ('INSTALLER_EXIT_'+$code)}
 $dll=Join-Path $plan.InstallRoot 'CanvasCast.dll'
 if(!(Test-Path -LiteralPath $dll) -or [Diagnostics.FileVersionInfo]::GetVersionInfo($dll).FileVersion -ne $plan.TargetVersion){throw 'INSTALLED_VERSION_MISMATCH'}
 State 'Committed';'INSTALLER_COMMITTED'
 $entry=Join-Path $plan.InstallRoot 'CanvasCast.exe';if(Test-Path -LiteralPath $entry){$null=[Diagnostics.Process]::Start($entry)}
 exit 0
}catch{State 'Failed' $_.Exception.Message;Write-Error $_;exit 1}
