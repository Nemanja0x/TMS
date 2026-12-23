<#
.SYNOPSIS
  Pravi paket Tank Management Service-a za Windows: gradi nove web ekrane, pa objavljuje servis zajedno s njima.
.DESCRIPTION
  Potrebni su .NET 8 SDK i Node.js 22 (sa npm). Pokreće se iz bilo kog foldera:
    .\scripts\Publish-Tms.ps1 -Output C:\TMS
  Koraci: npm ci i npm run build u src/Tms.Web (rezultat ide u src/Tms.Api/wwwroot/app), zatim dotnet publish.
  Posle toga se servis registruje skriptom Install-TmsService.ps1.
#>
param(
  [string]$Output = 'publish',
  [string]$Runtime = 'win-x64'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function Invoke-Step([string]$Name, [scriptblock]$Step) {
  Write-Host "== $Name"
  & $Step
  if ($LASTEXITCODE -ne 0) { throw "Korak '$Name' nije uspeo (izlazni kod $LASTEXITCODE)." }
}

Push-Location (Join-Path $root 'src/Tms.Web')
try {
  Invoke-Step 'Zavisnosti web ekrana (npm ci)' { npm ci --no-audit --no-fund }
  Invoke-Step 'Izgradnja web ekrana (npm run build)' { npm run build }
}
finally { Pop-Location }

Invoke-Step 'Objava servisa (dotnet publish)' { dotnet publish (Join-Path $root 'src/Tms.Api') -c Release -r $Runtime --self-contained false -o $Output }

$index = Join-Path $Output 'wwwroot/app/index.html'
if (-not (Test-Path $index)) { throw "U paketu nema novih web ekrana ($index)." }
Write-Host "Paket je u folderu: $Output"
