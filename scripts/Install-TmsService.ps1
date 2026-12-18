<#
.SYNOPSIS
  Registruje Tank Management Service kao Windows servis.
.DESCRIPTION
  Pokrenuti kao administrator, posle objave servisa u ciljni folder:
    dotnet publish src/Tms.Api -c Release -r win-x64 --self-contained false -o C:\TMS
  Podešavanja se upisuju u C:\TMS\appsettings.Production.json (videti docs/postavljanje-windows.md).
  NAPOMENA: skripta nije isprobana na Windows Serveru u okviru izrade; proveriti je na probnoj mašini.
#>
param(
  [string]$InstallPath = 'C:\TMS',
  [string]$ServiceName = 'TMS',
  [string]$DisplayName = 'Tank Management Service',
  [string]$Url = 'http://localhost:5080'
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $InstallPath 'Tms.Api.exe'
if (-not (Test-Path $exe)) { throw "Nije pronađen $exe. Prvo objavite servis u $InstallPath." }

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
  Write-Host "Servis $ServiceName već postoji; zaustavljam ga i brišem staru registraciju."
  Stop-Service -Name $ServiceName -ErrorAction SilentlyContinue
  sc.exe delete $ServiceName | Out-Null
  Start-Sleep -Seconds 2
}

New-Service -Name $ServiceName -BinaryPathName "`"$exe`" --urls $Url" -DisplayName $DisplayName -StartupType Automatic | Out-Null
# Okruženje servisa: produkciona podešavanja
$key = "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName"
New-ItemProperty -Path $key -Name Environment -PropertyType MultiString -Value @('ASPNETCORE_ENVIRONMENT=Production', 'DOTNET_ENVIRONMENT=Production') -Force | Out-Null
# Ponovno pokretanje posle pada: posle 5 s, 30 s, pa 60 s
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null

Start-Service -Name $ServiceName
Write-Host "Servis $ServiceName je pokrenut. Ekrani: $Url   Opis API-ja: $Url/swagger"
