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
  Assert-Check (!(Invoke-Write $store (Invoke-Plan $store 18901) $true)) 'second repair is a no-op'
  $null=Invoke-Write $store (Invoke-Plan $store 18902) $true
  $a=[IO.File]::ReadAllText($conf);$b=[IO.File]::ReadAllText($dotenv)
  Assert-Check ($a -ceq $src.Replace('false','true') -and $b.Contains('LOCAL_SETTING=keep') -and $b.Contains('example.org,localhost,127.0.0.1,::1') -and $b.Contains('18902 # keep') -and !$b.Contains('18700')) 'change port without losing comments, features or exclusions'
  [IO.File]::WriteAllText($dotenv,$b.Replace('LOCAL_SETTING=keep','LOCAL_SETTING=changed'),$utf)
  Expect-Stop {Invoke-Restore} 'protect external edits'
  [IO.File]::WriteAllText($dotenv,$b,$utf)
  Invoke-Restore
  Assert-Check ($hash -eq ((Get-FileHash -LiteralPath $conf).Hash+(Get-FileHash -LiteralPath $dotenv).Hash)) 'restore first snapshot including UTF-8 BOM'
  [IO.File]::WriteAllText($dotenv,'HTTPS_PROXY=http://proxy.example.org:8080',$utf)
  Expect-Stop {Invoke-Plan (New-TestFiles) 18903} 'preserve remote proxy'
  [IO.File]::WriteAllText($dotenv,'NO_PROXY=*',$utf)
  Expect-Stop {Invoke-Plan (New-TestFiles) 18903} 'honor explicit bypass'
  [IO.File]::WriteAllText($dotenv,'LOCAL_SETTING=keep',$utf)
  [IO.File]::WriteAllText($conf,'features = { other = true }',$utf)
  Expect-Stop {Invoke-Plan (New-TestFiles) 18903} 'do not duplicate inline features'
}finally{
  $env:CODEX_HOME=$existing
  foreach($f in @($conf,$dotenv)){if(Test-Path -LiteralPath $f){Remove-Item -LiteralPath $f}}
  if(!(Get-ChildItem -LiteralPath $folder -Force)){Remove-Item -LiteralPath $folder}
}
