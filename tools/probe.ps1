# Sends one game command through the mod's test bridge and waits for the mod log to show what it did
# (spike/own-screen-model only; the bridge is src/Mod/TestBridge.cs, the model commands src/Mod/ModelProbe.cs).
#   .\tools\probe.ps1 "model dump base1"
#   .\tools\probe.ps1 "model set cs_charlessmith"
#   .\tools\probe.ps1 "model back"
#   .\tools\probe.ps1 "model hold on"
param([Parameter(Mandatory = $true, Position = 0)][string]$Command, [int]$WaitSeconds = 20)

$scripts = Join-Path 'C:\Program Files (x86)\Steam\steamapps\common\Red Dead Redemption 2' 'scripts'
$log = Join-Path $scripts 'RDR2Coop.log'
$cmd = Join-Path $scripts 'RDR2Coop.cmd'
if (-not (Test-Path $log)) { throw "no mod log at ${log}: is the game running with the mod?" }
$before = (Get-Item $log).Length
Set-Content -Path $cmd -Value $Command -Encoding ASCII

$deadline = (Get-Date).AddSeconds($WaitSeconds)
do
{
    Start-Sleep -Milliseconds 500
    $cmd | Out-Null
    if (-not (Test-Path $cmd)) { break }   # the bridge deleted it: it ran
} while ((Get-Date) -lt $deadline)
if (Test-Path $cmd) { Remove-Item $cmd; throw "the bridge did not take '$Command' in $WaitSeconds s (not in game?)" }

# Show the mod's own lines for this command (model commands log "model probe: ..."; everything else its area's line)
$stream = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite')
try
{
    $stream.Position = $before
    $reader = New-Object IO.StreamReader($stream)
    $text = $reader.ReadToEnd()
}
finally { $stream.Dispose() }
$lines = $text -split "`r?`n" | Where-Object { $_ }
$lines | Select-Object -Last 6
