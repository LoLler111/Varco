# Prova temporanea su una macchina Windows usa e getta di GitHub: installa la versione pubblicata, la aggiorna a quella
# di questo branch e controlla che tutto funzioni. NON lanciarla sul proprio PC: installa e disinstalla Varco.
param([string]$OldExe, [string]$NewExe, [string]$OldPeer, [string]$NewPeer)
$ErrorActionPreference = 'Continue'
$cfgDir = "$env:ProgramData\Varco"; $cfg = "$cfgDir\config.json"
$script:bad = 0
function Check($ok, $what) { if ($ok) { "OK   $what" } else { "NO   $what"; $script:bad++ } }
function Setup($exe, $setupArgs) {
    $p = Start-Process $exe -ArgumentList $setupArgs -PassThru; $null = $p.Handle
    if (-not $p.WaitForExit(120000)) { $p.Kill(); return 'timeout' }
    $p.ExitCode
}
function Agent { Get-CimInstance Win32_Process -Filter "Name='Varco.exe'" | Where-Object CommandLine -like '*--agent*' }
function WaitFor($seconds, [scriptblock]$cond) { $end = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $end) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 250 }; $false }
function Listening { [bool](Get-NetTCPConnection -LocalPort 47800 -State Listen -ErrorAction SilentlyContinue) }
function StopAll { Stop-Service Varco -Force; WaitFor 15 { -not (Agent) } | Out-Null }
function Id { (Get-Content $cfg -Raw | ConvertFrom-Json).MachineId }
function GroupKey { (Get-Content $cfg -Raw | ConvertFrom-Json).GroupKey }

"$((Get-CimInstance Win32_OperatingSystem).Caption) $([Environment]::OSVersion.Version)"
"== 1. Versione pubblicata"
Check ((Setup $OldExe '--install') -eq 0) 'installazione della versione pubblicata'
Check (WaitFor 40 { Listening }) 'agent in ascolto'
"     servizio $((Get-Service Varco).Status), agent $((Get-Item 'C:\Program Files\Varco\Varco.exe').VersionInfo.ProductVersion)"
& $OldPeer ctl setAutoUpdate false | Out-Null
& $OldPeer peer vecchia
$id = Id; $key = GroupKey

"== 2. Aggiornamento alla versione nuova"
Check ((Setup $NewExe '--install --update') -eq 0) 'aggiornamento'
Check (WaitFor 40 { Listening }) 'agent in ascolto dopo l''aggiornamento'
Check ((Get-FileHash 'C:\Program Files\Varco\Varco.exe').Hash -eq (Get-FileHash $NewExe).Hash) 'exe installato = versione nuova'
Check ((Id) -eq $id -and (GroupKey) -eq $key) 'identità e chiave di gruppo conservate'
& $NewPeer ctl setAutoUpdate false | Out-Null
& $NewPeer peer nuova; $script:bad += $LASTEXITCODE
"-- PC di prova con la versione vecchia, agent nuovo"
& $OldPeer peer 'vecchia -> nuova'; $script:bad += $LASTEXITCODE

"== 3. Configurazione"
Check (Test-Path "$cfg.bak") 'copia della configurazione creata'
Check ((Get-Acl $cfg).Sddl -eq (Get-Acl "$cfg.bak").Sddl) "stessi permessi: $((Get-Acl "$cfg.bak").Access | ForEach-Object { $_.IdentityReference })"
StopAll
[IO.File]::WriteAllBytes($cfg, (New-Object byte[] 500))
Start-Service Varco
Check (WaitFor 40 { Listening }) 'agent ripartito con la configurazione azzerata'
Check ((Id) -eq $id -and (GroupKey) -eq $key) 'identità e chiave di gruppo ripristinate dalla copia'
Check (Test-Path "$cfg.guasto") 'file rovinato messo da parte'

"== 4. Porta UDP occupata"
StopAll
$u = New-Object Net.Sockets.Socket 'InterNetwork', 'Dgram', 'Udp'; $u.ExclusiveAddressUse = $true
$u.Bind((New-Object Net.IPEndPoint ([Net.IPAddress]::Any), 47801))
Start-Service Varco
Check (WaitFor 40 { Select-String -Path "$cfgDir\logs\agent.log" -Pattern 'Impossibile aprire la porta' -Quiet }) 'errore segnalato nel log'
Start-Sleep 7
Check (-not (Listening)) 'porta TCP liberata nel frattempo'
$u.Dispose()
Check (WaitFor 12 { Listening }) 'rete ripartita da sola'

"== 5. Agent chiuso di colpo"
$old = (Agent).ProcessId; Stop-Process -Id $old -Force
Check (WaitFor 40 { (Agent) -and (Agent).ProcessId -ne $old -and (Listening) }) 'il servizio lo ha riavviato'
& $NewPeer peer 'dopo il riavvio'; $script:bad += $LASTEXITCODE
& $NewPeer ctl exportLogs
Check ($LASTEXITCODE -eq 0) 'esportazione dei log'

"== Log dell'agent (avvisi ed errori, poi le ultime righe)"
Get-Content "$cfgDir\logs\agent.log" -Encoding utf8 | Select-String '\[(WRN|ERR)\]' | Select-Object -Last 25
'...'
Get-Content "$cfgDir\logs\agent.log" -Encoding utf8 -Tail 25

"== 6. Disinstallazione"
Check ((Setup 'C:\Program Files\Varco\Varco.exe' '--uninstall --quiet') -eq 0) 'disinstallazione'
Check (WaitFor 20 { -not (Test-Path 'C:\Program Files\Varco') -and -not (Test-Path $cfgDir) }) 'cartelle rimosse'
Check (-not (Get-Service Varco -ErrorAction SilentlyContinue)) 'servizio rimosso'
"== Controlli non riusciti: $script:bad"
exit $script:bad
