# Offline regression tests. Run with Windows PowerShell 5.1 after build.ps1.
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'CodexLinkMeter.exe'))
$files=$assembly.GetType('LinkMeter.Files',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
function New-TestFiles { [Activator]::CreateInstance($files,$true) }
function Invoke-Plan($store,$port) {
  $r=[LinkMeter.Route]::Parse("http://127.0.0.1:$port","fixture")
  return ,$files.GetMethod('Plan',$flags).Invoke($store,@($r))
}
function Invoke-Write($store,$plan,[bool]$verify) {
  $f=if($verify){[Func[bool]]{$true}}else{[Func[bool]]{$false}}
  $files.GetMethod('Commit',$flags).Invoke($store,@($plan,$f,$false))
}
function Test-Lock { $files.GetMethod('CanRestore',$static).Invoke($null,$null) }
function Assert-Actions($form,[bool]$locked,$label) {
  $type=$form.GetType()
  $type.GetMethod('RefreshConfig',$flags).Invoke($form,$null)
  $button=$type.GetField('repair',$flags).GetValue($form)
  $undo=$type.GetField('undo',$flags).GetValue($form)
  $expected=if($locked){'修复已锁定'}else{'一键修复'}
  Assert-Check ($button.Enabled -ne $locked -and $undo.Enabled -eq $locked -and $button.Text -eq $expected) $label
}
function Close-TestForm($form) {
  if($null -ne $form){
    foreach($field in 'tick','tips'){$form.GetType().GetField($field,$flags).GetValue($form).Dispose()}
    $form.Dispose()
  }
}
function Invoke-Restore { $files.GetMethod('Restore',$flags).Invoke((New-TestFiles),$null) }
function Assert-Check($ok,$label){if(!$ok){throw $label};Write-Output "PASS $label"}
function Expect-Stop([scriptblock]$operation,$label){
  $blocked=$false
  try { $null=& $operation }catch{$blocked=$_.Exception.GetBaseException().GetType().Name -eq 'RepairIssue'}
  Assert-Check $blocked $label
}
$existing=$env:CODEX_HOME
$folder=Join-Path ([IO.Path]::GetTempPath()) ('linkmeter-test-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $folder
$conf=Join-Path $folder 'config.toml'
$dotenv=Join-Path $folder '.env'
$utf=[Text.UTF8Encoding]::new($false)
try {
  $env:CODEX_HOME=$folder
  $static=[Reflection.BindingFlags]'NonPublic,Static'
  function Get-ConfigState { $files.GetMethod('Status',$static).Invoke($null,$null) }
  function Confirm-SavedBytes($store,$plan) { $files.GetMethod('ConfirmSaved',$flags).Invoke($store,(,$plan)) }
  Assert-Check ($files.GetMethod('Home',$static).Invoke($null,$null) -ceq $folder) 'resolves the isolated CODEX_HOME'
  Assert-Check ((Get-ConfigState) -match 'CODEX_HOME.+\.env 缺失.+config\.toml 缺失') 'missing pair visible'
  $form=New-Object LinkMeter.Meter
  Assert-Actions $form $false 'fresh window only offers repair'
  $store=New-TestFiles
  $plan=Invoke-Plan $store 18901
  Expect-Stop {Invoke-Write $store $plan $false} 'failed check on an empty directory rolls back both creations'
  Assert-Check (!(Test-Lock)) 'rollback leaves repair available'
  Assert-Check (!(Test-Path -LiteralPath $conf) -and !(Test-Path -LiteralPath $dotenv)) 'no residue after rollback'
  $store=New-TestFiles
  $system=$files.GetMethod('Plan',$flags).Invoke($store,(,$null))
  $null=Invoke-Write $store $system $true
  Confirm-SavedBytes $store $system
  Assert-Check ((Test-Path -LiteralPath $conf) -and !(Test-Path -LiteralPath $dotenv)) 'system route creates config.toml only'
  Assert-Actions $form $true 'system-only repair locks the open window'
  $second=New-Object LinkMeter.Meter
  Assert-Actions $second $true 'a newly opened window starts locked'
  $repair=$assembly.GetType('LinkMeter.Repair',$true)
  Expect-Stop {$repair.GetMethod('Execute',$static).Invoke($null,@($false,$null,$null))} 'repeat operation stopped before discovery'
  Invoke-Restore
  Assert-Actions $form $false 'restore re-enables repair'
  Assert-Actions $second $false 'other window also unlocks'
  $store=New-TestFiles
  $plan=Invoke-Plan $store 18901
  $null=Invoke-Write $store $plan $true
  Assert-Actions $form $true 'proxy repair also locks'
  Confirm-SavedBytes $store $plan
  Assert-Check ((Get-ConfigState) -match '\.env 存在.+config\.toml 存在' -and [IO.File]::ReadAllText($dotenv).Contains('HTTPS_PROXY=http://127.0.0.1:18901') -and [IO.File]::ReadAllText($conf).Contains('respect_system_proxy = true')) 'new pair and settings confirmed on disk'
  $saved=[IO.File]::ReadAllBytes($dotenv)
  Remove-Item -LiteralPath $dotenv
  Expect-Stop {Confirm-SavedBytes $store $plan} 'file disappearing during recheck prevents success'
  Assert-Check ((Get-ConfigState) -match '\.env 缺失.+config\.toml 存在') 'missing env is visible'
  [IO.File]::WriteAllBytes($dotenv,$saved)
  [IO.File]::SetAttributes($dotenv,[IO.FileAttributes]::Hidden)
  Assert-Check ((Get-ConfigState) -match '\.env 已隐藏') 'hidden env identified'
  [IO.File]::SetAttributes($dotenv,[IO.FileAttributes]::Normal)
  [IO.File]::AppendAllText($conf,"# concurrent edit")
  Expect-Stop {Confirm-SavedBytes $store $plan} 'concurrent changes cannot be reported as verified'
  [IO.File]::WriteAllBytes($conf,$plan[0])
  Assert-Check (!(Get-ConfigState).Contains($folder) -and !(Get-ConfigState).Contains('18901')) 'no path or port in file status'
  Invoke-Restore
  $store=New-TestFiles
  $plan=Invoke-Plan $store 18901
  Assert-Check (Invoke-Write $store $plan $true) 'create absent files'
  Assert-Check ([IO.File]::ReadAllText($conf).Contains('[features]')) 'create features section'
  Invoke-Restore
  Assert-Check (!(Test-Path -LiteralPath $conf) -and !(Test-Path -LiteralPath $dotenv)) 'restore absent files'
  $src=("[features]","other = true","respect_system_proxy = false # keep","[projects.alpha]",'trust_level = "trusted"') -join [Environment]::NewLine
  $envsrc=("LOCAL_SETTING=keep","export HTTPS_PROXY=http://127.0.0.1:18700 # keep","NO_PROXY=example.org") -join [Environment]::NewLine
  [IO.File]::WriteAllText($conf,$src,[Text.UTF8Encoding]::new($true))
  [IO.File]::WriteAllText($dotenv,$envsrc,$utf)
  $hash=(Get-FileHash -LiteralPath $conf).Hash+(Get-FileHash -LiteralPath $dotenv).Hash
  $store=New-TestFiles
  $plan=Invoke-Plan $store 18901
  Expect-Stop {Invoke-Write $store $plan $false} 'failed postcheck rolls back'
  Assert-Check ($hash -eq ((Get-FileHash -LiteralPath $conf).Hash+(Get-FileHash -LiteralPath $dotenv).Hash)) 'rollback bytes unchanged'
  $null=Invoke-Write $store $plan $true
  $store=New-TestFiles
  Expect-Stop {Invoke-Write $store (Invoke-Plan $store 18901) $true} 'same port cannot trigger a second repair'
  Expect-Stop {Invoke-Write $store (Invoke-Plan $store 18902) $true} 'different port cannot bypass lock'
  Assert-Check ([IO.File]::ReadAllText($dotenv).Contains('18901 # keep')) 'repeated repair preserves original choice'
  Invoke-Restore
  $store=New-TestFiles
  $null=Invoke-Write $store (Invoke-Plan $store 18902) $true
  $a=[IO.File]::ReadAllText($conf);$b=[IO.File]::ReadAllText($dotenv)
  Assert-Check ($a -ceq $src.Replace('false','true') -and $b.Contains('LOCAL_SETTING=keep') -and $b.Contains('example.org,localhost,127.0.0.1,::1') -and $b.Contains('18902 # keep') -and !$b.Contains('18700')) 'change port without losing comments, features or exclusions'
  [IO.File]::WriteAllText($dotenv,$b.Replace('LOCAL_SETTING=keep','LOCAL_SETTING=changed'),$utf)
  Expect-Stop {Invoke-Restore} 'protect external edits'
  Assert-Check (Test-Lock) 'failed restore keeps repair locked'
  Assert-Actions $form $true 'conflict leaves only restore available'
  [IO.File]::WriteAllText($dotenv,$b,$utf)
  Invoke-Restore
  Assert-Check ($hash -eq ((Get-FileHash -LiteralPath $conf).Hash+(Get-FileHash -LiteralPath $dotenv).Hash)) 'restore first snapshot including UTF-8 BOM'
  [IO.File]::WriteAllText($conf,$a,$utf)
  [IO.File]::WriteAllText($dotenv,$b,$utf)
  $store=New-TestFiles
  $same=Invoke-Plan $store 18902
  Expect-Stop {Invoke-Write $store $same $false} 'failed check of matching settings is retryable'
  Assert-Check (!(Test-Lock)) 'no lock after matching settings fail verification'
  Assert-Check (!(Invoke-Write $store $same $true) -and (Test-Lock)) 'matching settings lock without rewriting'
  [IO.File]::AppendAllText($conf,"# external")
  Invoke-Restore
  Assert-Check (!(Test-Lock) -and [IO.File]::ReadAllText($conf) -ceq ($a+"# external") -and [IO.File]::ReadAllText($dotenv) -ceq $b) 'restore unlocks matching settings without touching later edits'
  [IO.File]::WriteAllText($dotenv,'HTTPS_PROXY=http://proxy.example.org:8080',$utf)
  Expect-Stop {Invoke-Plan (New-TestFiles) 18903} 'preserve remote proxy'
  [IO.File]::WriteAllText($dotenv,'NO_PROXY=*',$utf)
  Expect-Stop {Invoke-Plan (New-TestFiles) 18903} 'honor explicit bypass'
  [IO.File]::WriteAllText($dotenv,'LOCAL_SETTING=keep',$utf)
  [IO.File]::WriteAllText($conf,'features = { other = true }',$utf)
  Expect-Stop {Invoke-Plan (New-TestFiles) 18903} 'do not duplicate inline features'
}finally{
  Close-TestForm $form
  Close-TestForm $second
  $env:CODEX_HOME=$existing
  foreach($f in @($conf,$dotenv)){if(Test-Path -LiteralPath $f){Remove-Item -LiteralPath $f}}
  if(!(Get-ChildItem -LiteralPath $folder -Force)){Remove-Item -LiteralPath $folder}
}
