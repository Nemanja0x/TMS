<#
.SYNOPSIS
  Pravi spisak sastavnih delova programa (SBOM) u formatu CycloneDX 1.5.
.DESCRIPTION
  Čita ono što je stvarno razrešeno pri izgradnji: NuGet pakete iz src/Tms.Api/obj/project.assets.json i npm pakete iz
  package-lock.json obe aplikacije. Ne traži dodatni alat ni pristup mreži. Razvojni npm paketi (dev) ne idu u spisak,
  jer nisu u paketu servisa. Licenca se čita iz samog paketa; gde je nema, ostaje prazna i treba je proveriti ručno.
    .\scripts\New-Sbom.ps1 -Output publish\sbom.cdx.json
#>
param(
  [string]$Output = 'sbom.cdx.json',
  [string]$Version = '0.1.0'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function Read-JsonFile([string]$Path) {
  if (-not (Test-Path $Path)) { throw "Nema fajla $Path. Prvo izgradite servis (dotnet build)." }
  # Lockfile ima ključ sa praznim imenom, koji ConvertFrom-Json u PowerShell-u 5.1 ne prima; preimenuje se samo za čitanje.
  return ([IO.File]::ReadAllText($Path) -replace '(?m)^(\s*)"":\s*\{', '$1"(root)": {') | ConvertFrom-Json
}
function Convert-Hash([string]$Base64) { return -join ([Convert]::FromBase64String($Base64) | ForEach-Object { $_.ToString('x2') }) }
function New-License([string]$Text) {
  if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
  if ($Text -match '^https?://') { return , @(@{ license = @{ name = 'vidi adresu'; url = $Text } }) }
  return , @(@{ expression = $Text })
}

$components = New-Object System.Collections.ArrayList; $seen = @{}
$assets = Read-JsonFile (Join-Path $root 'src/Tms.Api/obj/project.assets.json')
$folders = @($assets.packageFolders.PSObject.Properties | ForEach-Object { $_.Name })
# U paket ide samo ono što pri izvršavanju daje biblioteku; alati za izgradnju se izostavljaju.
$runtime = @{}
foreach ($p in $assets.targets.PSObject.Properties | Select-Object -First 1 | ForEach-Object { $_.Value.PSObject.Properties }) {
  $files = @(); foreach ($kind in 'runtime', 'runtimeTargets', 'native') { if ($p.Value.$kind) { $files += @($p.Value.$kind.PSObject.Properties | ForEach-Object { $_.Name }) } }
  $runtime[$p.Name] = @($files | Where-Object { $_ -notmatch '(^|/)_\._$' }).Count -gt 0
}
foreach ($p in $assets.libraries.PSObject.Properties) {
  if ($p.Value.type -ne 'package' -or -not $runtime[$p.Name]) { continue }
  $name, $ver = $p.Name.Split('/'); $license = $null
  foreach ($folder in $folders) {
    $nuspec = Get-ChildItem -Path (Join-Path $folder $p.Value.path) -Filter '*.nuspec' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($nuspec) {
      $meta = ([xml][IO.File]::ReadAllText($nuspec.FullName)).package.metadata
      if ($meta.license -and $meta.license.type -eq 'expression') { $license = $meta.license.InnerText }
      elseif ($meta.license) { $license = "https://www.nuget.org/packages/$name/$ver/license" }
      elseif ($meta.licenseUrl) { $license = $meta.licenseUrl }
      break
    }
  }
  $c = [ordered]@{ type = 'library'; 'bom-ref' = "pkg:nuget/$name@$ver"; name = $name; version = $ver; purl = "pkg:nuget/$name@$ver" }
  if ($p.Value.sha512) { $c.hashes = @(@{ alg = 'SHA-512'; content = (Convert-Hash $p.Value.sha512) }) }
  $l = New-License $license; if ($l) { $c.licenses = $l }
  [void]$components.Add($c); $seen[$c.purl] = $true
}
foreach ($app in 'Tms.Web', 'Tms.Kiosk') {
  $lock = Read-JsonFile (Join-Path $root "src/$app/package-lock.json")
  foreach ($p in $lock.packages.PSObject.Properties) {
    if ($p.Name -eq '(root)' -or $p.Value.dev -or $p.Value.devOptional -or $p.Value.link) { continue }
    $name = $p.Name -replace '^.*node_modules/', ''; $purl = "pkg:npm/$($name -replace '^@', '%40')@$($p.Value.version)"
    if ($seen[$purl]) { continue }; $seen[$purl] = $true
    $c = [ordered]@{ type = 'library'; 'bom-ref' = $purl; name = $name; version = $p.Value.version; purl = $purl }
    if ($p.Value.integrity -match '^sha512-(\S+)') { $c.hashes = @(@{ alg = 'SHA-512'; content = (Convert-Hash $Matches[1]) }) }
    $l = New-License $p.Value.license; if ($l) { $c.licenses = $l }
    [void]$components.Add($c)
  }
}
$bom = [ordered]@{
  bomFormat = 'CycloneDX'; specVersion = '1.5'; serialNumber = "urn:uuid:$([guid]::NewGuid())"; version = 1
  metadata = [ordered]@{ timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); component = [ordered]@{ type = 'application'; 'bom-ref' = 'tms'; name = 'Tank Management Service'; version = $Version } }
  components = @($components | Sort-Object { $_.purl })
}
$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
[IO.File]::WriteAllText($path, ($bom | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding $false))
$missing = @($components | Where-Object { -not $_.licenses } | ForEach-Object { $_.name })
Write-Host "Spisak sastavnih delova: $path ($($components.Count) paketa)."
if ($missing.Count -gt 0) { Write-Warning "Bez podatka o licenci: $($missing -join ', ')" }
$gpl = @($components | Where-Object { $_.licenses -and ($_.licenses | ConvertTo-Json -Depth 5) -match '\b(A?GPL)' -and ($_.licenses | ConvertTo-Json -Depth 5) -notmatch ' OR ' } | ForEach-Object { $_.name })
if ($gpl.Count -gt 0) { throw "Paketi sa licencom koja ne dolazi u obzir: $($gpl -join ', ')" }
