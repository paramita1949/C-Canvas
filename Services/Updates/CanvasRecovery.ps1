param([Parameter(Mandatory=$true)][string]$InstallRoot)
$ErrorActionPreference='Stop'
$install=[IO.Path]::GetFullPath($InstallRoot).TrimEnd('\','/')
$root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CanvasCast/Updates'
if(Test-Path -LiteralPath $root){foreach($directory in Get-ChildItem -LiteralPath $root -Directory){
 $planPath=Join-Path $directory.FullName 'plan.json';$statePath=Join-Path $directory.FullName 'state.json'
 if(!(Test-Path -LiteralPath $planPath) -or !(Test-Path -LiteralPath $statePath)){continue}
 $plan=Get-Content -LiteralPath $planPath -Raw -Encoding UTF8|ConvertFrom-Json
 if([IO.Path]::GetFullPath($plan.InstallRoot).TrimEnd('\','/') -ne $install){continue}
 $state=Get-Content -LiteralPath $statePath -Raw -Encoding UTF8|ConvertFrom-Json
 if($state.State -in @('Committed','RolledBack','Rejected')){continue}
 & (Join-Path $directory.FullName 'updater.ps1') -PlanPath $planPath -Mode Recover
 if($LASTEXITCODE -ne 0){throw 'RECOVERY_REQUIRED'}
}}
$entry=Join-Path $install 'CanvasCast.exe'
$start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$entry;$start.WorkingDirectory=$install;$start.UseShellExecute=$false
$null=$start.EnvironmentVariables.Remove('CANVAS_UPDATE_TRANSACTION');$null=$start.EnvironmentVariables.Remove('CANVAS_UPDATE_NONCE')
[Diagnostics.Process]::Start($start)|Out-Null
