<#
.SYNOPSIS
  Proverava postavljen Tank Management Service: Windows servis radi, ekrani i API odgovaraju, prijava je moguća.
.DESCRIPTION
  Ne menja ništa u instalaciji. Pokreće se posle Install-TmsService.ps1:
    .\scripts\Test-TmsService.ps1 -Url http://localhost:5080
  Sa -AdminPassword proverava i prijavu korisnika admin (početnom ili važećom lozinkom); lozinka se pri tome ne menja.
  Sa -KioskKey proverava i ključ kioska za vozače: da ga servis prihvata i da osim kioska ne otvara ništa drugo.
  Radi u Windows PowerShell-u 5.1 i u PowerShell-u 7.
#>
param(
  [string]$ServiceName = 'TMS',
  [string]$Url = 'http://localhost:5080',
  [string]$AdminPassword,
  [string]$KioskKey,
  [int]$WaitSeconds = 60
)
$ErrorActionPreference = 'Stop'
$failed = New-Object System.Collections.Generic.List[string]

function Check([string]$Name, [scriptblock]$Test) {
  try {
    if (-not (& $Test)) { throw 'uslov nije ispunjen' }
    Write-Host "  ok   $Name"
  }
  catch {
    Write-Host "  PAD  $Name  [$($_.Exception.Message)]"
    $failed.Add($Name)
  }
}

# Servis posle pokretanja primenjuje migracije baze, pa prvi odgovor može da kasni; čeka se najviše $WaitSeconds sekundi.
$deadline = (Get-Date).AddSeconds($WaitSeconds)
$system = $null
while (-not $system -and (Get-Date) -lt $deadline) {
  try { $system = Invoke-RestMethod "$Url/api/system" -TimeoutSec 5 } catch { Start-Sleep -Seconds 2 }
}
Check "Windows servis $ServiceName radi" { (Get-Service -Name $ServiceName).Status -eq 'Running' }
Check "API odgovara ($Url/api/system)" { $null -ne $system }
if ($system) {
  $ports = ($system.ports.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', '
  Write-Host "       $($system.name) $($system.version); priključci: $ports"
}
Check 'Ekrani se isporučuju sa korena adrese' { (Invoke-WebRequest "$Url/" -UseBasicParsing -TimeoutSec 10).Content -match '<div id="root">' }
Check 'Adresa ekrana (/nalozi) vraća ekrane' { (Invoke-WebRequest "$Url/nalozi" -UseBasicParsing -TimeoutSec 10).Content -match '<div id="root">' }
Check 'API bez prijave odbija pristup (401)' {
  try { Invoke-WebRequest "$Url/api/shipments?type=TruckLoading" -UseBasicParsing -TimeoutSec 10 | Out-Null; $false }
  catch { [int]$_.Exception.Response.StatusCode -eq 401 }
}
Check 'Kiosk za vozače se isporučuje (/kiosk/)' { (Invoke-WebRequest "$Url/kiosk/" -UseBasicParsing -TimeoutSec 10).Content -match '<title>Prijava vozila</title>' }
Check 'Kiosk bez ključa nema pristup (401)' {
  try { Invoke-WebRequest "$Url/api/kiosk/info" -UseBasicParsing -TimeoutSec 10 | Out-Null; $false }
  catch { [int]$_.Exception.Response.StatusCode -eq 401 }
}
if ($KioskKey) {
  $kioskHeaders = @{ 'X-Api-Key' = $KioskKey }
  Check 'Servis prihvata ključ kioska' {
    $info = Invoke-RestMethod "$Url/api/kiosk/info" -Headers $kioskHeaders -TimeoutSec 10
    Write-Host "       čitač kartica: $($info.cardReader); naziv terminala: '$($info.terminal)'"
    $null -ne $info.cardReader
  }
  Check 'Ključ kioska ne otvara ostatak API-ja (403)' {
    try { Invoke-WebRequest "$Url/api/shipments?type=TruckLoading" -Headers $kioskHeaders -UseBasicParsing -TimeoutSec 10 | Out-Null; $false }
    catch { [int]$_.Exception.Response.StatusCode -eq 403 }
  }
}
if ($AdminPassword) {
  Check 'Prijava korisnika admin' {
    $body = @{ username = 'admin'; password = $AdminPassword } | ConvertTo-Json
    $reply = Invoke-WebRequest "$Url/api/auth/login" -Method Post -Body $body -ContentType 'application/json' -Headers @{ 'X-Tms-Client' = 'provera' } -UseBasicParsing -TimeoutSec 10
    $reply.StatusCode -eq 200
  }
}

if ($failed.Count -gt 0) { throw "Provera instalacije nije prošla: $($failed -join '; ')" }
Write-Host 'Instalacija odgovara.'
