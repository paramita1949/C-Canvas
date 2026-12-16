param([Parameter(Mandatory=$true)][string]$PlanPath,[ValidateSet('Install','Recover')][string]$Mode='Install')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent ([IO.Path]::GetFullPath($PlanPath))
$log=Join-Path $root 'transaction.log'
function Log([string]$message){[IO.File]::AppendAllText($log,([DateTime]::UtcNow.ToString('o')+' '+$message+[Environment]::NewLine))}
function Hash([string]$path){$sha=[Security.Cryptography.SHA256]::Create();$stream=[IO.File]::OpenRead($path);try{([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','').ToLowerInvariant()}finally{$stream.Dispose();$sha.Dispose()}}
function Durable([string]$path,[string]$value){
 $temporary=$path+'.tmp';$bytes=[Text.UTF8Encoding]::new($false).GetBytes($value)
 $stream=[IO.File]::Open($temporary,[IO.FileMode]::Create,[IO.FileAccess]::Write,[IO.FileShare]::None)
 try{$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
 if([IO.File]::Exists($path)){[IO.File]::Replace($temporary,$path,$path+'.previous')}else{[IO.File]::Move($temporary,$path)}
}
function State([string]$value){Durable (Join-Path $root 'state.json') (ConvertTo-Json -Compress @{State=$value;SessionId=$plan.SessionId;PlanId=$plan.PlanId});Log $value}
function Resolve([string]$base,[string]$relative){
 if([string]::IsNullOrWhiteSpace($relative) -or $relative.Length -gt 240 -or $relative -match '[\\:*?"<>|\x00-\x1f]' -or [IO.Path]::IsPathRooted($relative)){throw 'INVALID_PATH'}
 foreach($part in $relative.Split('/')){if(!$part -or $part -eq '.' -or $part -eq '..' -or $part -match '[. ]$' -or $part -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)'){throw 'INVALID_PATH'}}
 $base=[IO.Path]::GetFullPath($base).TrimEnd('\','/');$path=[IO.Path]::GetFullPath((Join-Path $base $relative))
 if(!$path.StartsWith($base+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'PATH_ESCAPE'}
 for($current=$path;$current;$current=[IO.Path]::GetDirectoryName($current)){
  if((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'REPARSE_POINT'}
  if($current -eq $base){break}
 };return $path
}
function Protected([string]$path){$path -match '^(data|\.git)/' -or [IO.Path]::GetFileName($path) -match '^(config\.json|appsettings\.json|license\.json|\.auth.*)$|\.(db(-wal|-shm)?|sqlite3?|hdp|ym|ymproj|nrproj)$' -or $path -eq '.canvas-installed-files.json' -or $path -eq '.canvas-update.lock'}
$changes=[Collections.Generic.List[object]]::new();$created=[Collections.Generic.List[string]]::new();$lease=$null;$touched=$false;$plan=$null;$child=$null
try{
 $plan=Get-Content -LiteralPath $PlanPath -Raw -Encoding UTF8|ConvertFrom-Json
 $install=[IO.Path]::GetFullPath($plan.InstallRoot);$package=[IO.Path]::GetFullPath($plan.PackageRoot)
 if($package -eq $install -or $package.StartsWith($install.TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or $install.StartsWith($package.TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'OVERLAPPING_ROOTS'}
 if($Mode -eq 'Recover'){
  $lease=[IO.File]::Open((Resolve $install '.canvas-update.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
  $statePath=Join-Path $root 'state.json';if(!(Test-Path -LiteralPath $statePath)){Write-Output 'RESULT=NO_RECOVERY_NEEDED';exit 0}
  $previous=Get-Content -LiteralPath $statePath -Raw -Encoding UTF8|ConvertFrom-Json
  if($previous.State -in @('Committed','RolledBack','Rejected')){Write-Output 'RESULT=NO_RECOVERY_NEEDED';exit 0}
  $journal=Get-Content -LiteralPath (Join-Path $root 'journal.json') -Raw -Encoding UTF8|ConvertFrom-Json
  foreach($c in @($journal)){
   $relative=$c.Relative;$target=Resolve $install $relative
   if($relative -ne '.canvas-installed-files.json' -and (Protected $relative)){throw 'PROTECTED_RECOVERY'}
   if($c.Index -notmatch '^\d+$' -or ($c.Existed -and $c.Sha256 -notmatch '^[a-f0-9]{64}$')){throw 'INVALID_RECOVERY_JOURNAL'}
   $changes.Add([pscustomobject]@{Target=$target;Backup=(Join-Path $root ('backup/'+$c.Index));Existed=$c.Existed;Sha256=$c.Sha256})
  }
  $touched=$true;throw 'RECOVER_UNFINISHED_TRANSACTION'
 }
 if($plan.Restart -and ($plan.AuthorizationExpiresAt -le [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -or $plan.AuthorizationExpiresAt -gt [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+120)){throw 'INSTALL_AUTHORIZATION_EXPIRED'}
 if(@($plan.Files).Count -eq 0 -or @($plan.Files).Count+@($plan.Delete).Count -gt 8192){throw 'INVALID_FILE_COUNT'}
 $install=[IO.Path]::GetFullPath($plan.InstallRoot);$package=[IO.Path]::GetFullPath($plan.PackageRoot)
 $lockPath=Resolve $install '.canvas-update.lock'
 $lease=[IO.File]::Open($lockPath,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
 $names=@{}
 foreach($file in @($plan.Files)+@($plan.Delete)){
  if(Protected $file.path){throw 'PROTECTED_FILE'}
  $target=Resolve $install $file.path
  if($names.ContainsKey($file.path) -or (Test-Path -LiteralPath $target -PathType Container)){throw 'FILE_CONFLICT'}
  $names[$file.path]=$true
  if($file.sha256 -notmatch '^[a-fA-F0-9]{64}$'){throw 'INVALID_HASH'}
 }
 foreach($file in @($plan.Files)){
  $source=Resolve $package $file.path
  if(!(Test-Path -LiteralPath $source -PathType Leaf) -or (Get-Item -LiteralPath $source).Length -ne $file.size -or (Hash $source) -ne $file.sha256){throw 'SOURCE_HASH_MISMATCH'}
 }
 foreach($file in @($plan.Delete)){
  $target=Resolve $install $file.path
  if((Test-Path -LiteralPath $target) -and (Hash $target) -ne $file.sha256){throw 'DELETE_HASH_MISMATCH'}
 }
 $entry=Resolve $install $plan.EntryPoint
 if($plan.EntryPoint -ne 'CanvasCast.exe' -or ($plan.Restart -and !(Test-Path -LiteralPath $entry) -and !($plan.Files|Where-Object path -eq 'CanvasCast.exe'))){throw 'INVALID_ENTRYPOINT'}
 $ownership=Resolve $install '.canvas-installed-files.json'
 foreach($file in @($plan.OwnedFiles)){if(Protected $file.path){throw 'PROTECTED_OWNERSHIP'};$null=Resolve $install $file.path;if($file.sha256 -notmatch '^[a-fA-F0-9]{64}$'){throw 'INVALID_OWNERSHIP_HASH'}}
 Durable (Join-Path $root 'ready.json') (ConvertTo-Json -Compress @{SessionId=$plan.SessionId;PlanId=$plan.PlanId;Pid=$PID})
 $until=[DateTime]::UtcNow.AddSeconds(30)
 while($plan.ParentPid -gt 0){
  $parent=Get-Process -Id $plan.ParentPid -ErrorAction SilentlyContinue
  if(!$parent -or $parent.StartTime.ToUniversalTime().Ticks -ne $plan.ParentStartTicks){break}
  if([DateTime]::UtcNow -ge $until){throw 'PARENT_EXIT_TIMEOUT_NO_FILES_CHANGED'}
  Start-Sleep -Milliseconds 250
 }
 if($plan.Restart -and $plan.AuthorizationExpiresAt -le [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()){throw 'INSTALL_AUTHORIZATION_EXPIRED'}
 # Back up every original before changing any destination, including the ownership record.
 $i=0
 foreach($file in @($plan.Files)+@($plan.Delete)+@([pscustomobject]@{path='.canvas-installed-files.json'})){
  $target=Resolve $install $file.path;$exists=Test-Path -LiteralPath $target -PathType Leaf
  $backup=Join-Path $root ('backup/'+$i);$i++
  if($exists){$null=New-Item -ItemType Directory -Path (Split-Path $backup) -Force;Copy-Item -LiteralPath $target -Destination $backup -Force;
   $backupStream=[IO.File]::Open($backup,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::Read)
   try{$backupStream.Flush($true)}finally{$backupStream.Dispose()}
   if((Hash $target) -ne (Hash $backup)){throw 'BACKUP_HASH_MISMATCH'}}
  $changes.Add([pscustomobject]@{Target=$target;Backup=$backup;Existed=$exists;Relative=$file.path;Index=($i-1);Sha256=$(if($exists){Hash $backup}else{''})})
 }
 Durable (Join-Path $root 'journal.json') (ConvertTo-Json -InputObject @($changes.ToArray()) -Depth 5)
 State 'Prepared'
 $touched=$true
 State 'Installing'
 foreach($file in @($plan.Files)){
  $target=Resolve $install $file.path;$dir=Split-Path -Parent $target
  $missing=[Collections.Generic.List[string]]::new()
  for($d=$dir;!(Test-Path -LiteralPath $d);$d=Split-Path -Parent $d){$missing.Add($d)}
  for($j=$missing.Count-1;$j -ge 0;$j--){$null=New-Item -ItemType Directory -Path $missing[$j];$created.Add($missing[$j])}
  $temporary=Join-Path $dir ('.canvas-'+[Guid]::NewGuid().ToString('N')+'.tmp')
  try{Copy-Item -LiteralPath (Resolve $package $file.path) -Destination $temporary
   if((Hash $temporary) -ne $file.sha256){throw 'STAGED_HASH_MISMATCH'}
   if([IO.File]::Exists($target)){[IO.File]::Replace($temporary,$target,$temporary+'.previous')}else{[IO.File]::Move($temporary,$target)}
  }finally{if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary -Force};if(Test-Path -LiteralPath ($temporary+'.previous')){Remove-Item -LiteralPath ($temporary+'.previous') -Force}}
  if((Hash $target) -ne $file.sha256){throw 'INSTALLED_HASH_MISMATCH'}
  Log ('REPLACED '+$file.path)
 }
 foreach($file in @($plan.Delete)){
  $target=Resolve $install $file.path
  if(Test-Path -LiteralPath $target){if((Hash $target) -ne $file.sha256){throw 'DELETE_HASH_CHANGED'};Remove-Item -LiteralPath $target -Force;Log ('DELETED '+$file.path)}
 }
 if($plan.Restart){
  State 'VerifyingStartup'
  $start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$entry;$start.WorkingDirectory=$install;$start.UseShellExecute=$false
  $start.EnvironmentVariables['CANVAS_UPDATE_TRANSACTION']=$root;$start.EnvironmentVariables['CANVAS_UPDATE_NONCE']=$plan.HealthNonce
  $child=[Diagnostics.Process]::Start($start);if(!$child){throw 'NEW_START_FAILED'}
  $healthPath=Join-Path $root 'healthy.json';$deadline=[DateTime]::UtcNow.AddSeconds(90);$healthy=$false
  while([DateTime]::UtcNow -lt $deadline){
   if($child.HasExited){throw 'NEW_START_EXITED'}
   if(Test-Path -LiteralPath $healthPath){$health=Get-Content -LiteralPath $healthPath -Raw -Encoding UTF8|ConvertFrom-Json
    if($health.Nonce -eq $plan.HealthNonce -and $health.SessionId -eq $plan.SessionId -and $health.Pid -eq $child.Id){$healthy=$true;break}}
   Start-Sleep -Milliseconds 250
  }
  if(!$healthy){throw 'STARTUP_HEALTH_TIMEOUT'}
  Start-Sleep -Milliseconds 500
  if($child.HasExited){throw 'NEW_START_EXITED_AFTER_HEALTH'}
 }
 Durable $ownership (ConvertTo-Json -InputObject @($plan.OwnedFiles) -Depth 5)
 State 'Committed'
 Write-Output 'RESULT=COMMITTED';exit 0
}catch{
 Log ('FAILED '+$_.Exception.Message)
 if($child -and !$child.HasExited){try{$child.Kill();$child.WaitForExit(10000)|Out-Null}catch{State 'RecoveryRequired';Write-Output 'RESULT=ROLLBACK_FAILED';exit 2}}
 if($touched){
  State 'RollingBack'
  $failed=$false
  for($i=$changes.Count-1;$i -ge 0;$i--){$c=$changes[$i];try{
   if($c.Existed){if((Hash $c.Backup) -ne $c.Sha256){throw 'BACKUP_HASH_MISMATCH'};if(!(Test-Path -LiteralPath $c.Target) -or (Hash $c.Target) -ne $c.Sha256){Copy-Item -LiteralPath $c.Backup -Destination $c.Target -Force};if((Hash $c.Target) -ne $c.Sha256){throw 'RESTORE_HASH_MISMATCH'}}
   elseif(Test-Path -LiteralPath $c.Target -PathType Leaf){Remove-Item -LiteralPath $c.Target -Force}
  }catch{$failed=$true;Log ('ROLLBACK_FAILED '+$c.Target)}}
  for($i=$created.Count-1;$i -ge 0;$i--){try{if(@(Get-ChildItem -LiteralPath $created[$i] -Force).Count -eq 0){Remove-Item -LiteralPath $created[$i]}}catch{Log 'EMPTY_DIRECTORY_CLEANUP_FAILED'}}
  if($failed){State 'RecoveryRequired';Write-Output 'RESULT=ROLLBACK_FAILED';exit 2}
  State 'RolledBack';Write-Output 'RESULT=ROLLED_BACK'
  if($Mode -eq 'Recover'){exit 0}
  if($plan.Restart -and (Test-Path -LiteralPath $entry)){try{$start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$entry;$start.WorkingDirectory=$install;$start.UseShellExecute=$false;$null=$start.EnvironmentVariables.Remove('CANVAS_UPDATE_TRANSACTION');$null=$start.EnvironmentVariables.Remove('CANVAS_UPDATE_NONCE');[Diagnostics.Process]::Start($start)|Out-Null}catch{Log 'OLD_RESTART_FAILED'}}
 }else{if($plan){State 'Rejected'};Write-Output 'RESULT=REJECTED_NO_FILES_CHANGED'}
 exit 1
}finally{if($lease){$lease.Dispose()}}
