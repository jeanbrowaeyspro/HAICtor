# Construction de publication de HAICtor (essai X.Y.n ou livraison X.Y.0), appelee par publication.json.
# Publie HAICtor.exe et HAICtor.Relay.exe (relais en .NET normal, pas d'AOT : le linker C++ n'est pas installe
# sur le poste), verifie l'injection du depot de mise a jour, puis compile l'installeur Inno Setup.
# Fichier en ASCII pur et CRLF (Windows PowerShell 5.1).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File build\Construire.ps1 -Version 2.8.2

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Racine
)

# $PSScriptRoot est vide dans une valeur par defaut de param sous Windows PowerShell 5.1.
if (-not $Racine) {
    $Racine = if ($PSScriptRoot) { Split-Path -Parent $PSScriptRoot } else { (Get-Location).Path }
}

$ErrorActionPreference = "Stop"
Set-Location $Racine

function Stop-Construction([string]$message) {
    Write-Host "ECHEC : $message" -ForegroundColor Red
    exit 1
}

function Invoke-Etape([string]$titre, [scriptblock]$action) {
    Write-Host "== $titre"
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { Stop-Construction "$titre (code $LASTEXITCODE)" }
}

# Depot GitHub de mise a jour, lu sur le remote (injecte dans HAICtor.exe).
$url = (git remote get-url origin).Trim()
if ($url -notmatch 'github\.com[:/](.+?)(\.git)?$') { Stop-Construction "depot GitHub introuvable dans '$url'" }
$depot = $Matches[1]
$env:HAICTOR_UPDATE_REPOSITORY = $depot

$sortie = Join-Path $Racine 'build\publication'
$publication = Join-Path $sortie 'publish'
$installeur = Join-Path $sortie 'installer'
if (Test-Path $sortie) { Remove-Item $sortie -Recurse -Force }
New-Item -ItemType Directory -Force $publication, $installeur | Out-Null

Invoke-Etape 'Publication de HAICtor' {
    dotnet publish src/HAICtor/HAICtor.csproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        -o $publication --nologo -v q
}

Invoke-Etape 'Publication du relais HAICtor.Relay (.NET normal)' {
    dotnet publish src/HAICtor.Relay/HAICtor.Relay.csproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        -o $publication --nologo -v q
}
if (-not (Test-Path (Join-Path $publication 'HAICtor.Relay.exe'))) { Stop-Construction "HAICtor.Relay.exe absent de la publication" }

$texteExe = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes((Join-Path $publication 'HAICtor.exe')))
if (-not $texteExe.Contains('HaictorUpdateRepository')) {
    Stop-Construction "depot de mise a jour absent de HAICtor.exe : verifier l'AssemblyMetadata de HAICtor.csproj"
}

$iscc = $null
foreach ($cle in 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
                 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
                 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1') {
    $info = Get-ItemProperty $cle -ErrorAction SilentlyContinue
    if ($info -and $info.InstallLocation) {
        $chemin = Join-Path $info.InstallLocation 'ISCC.exe'
        if (Test-Path $chemin) { $iscc = $chemin; break }
    }
}
if (-not $iscc) {
    $defaut = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    if (Test-Path $defaut) { $iscc = $defaut }
}
if (-not $iscc) { Stop-Construction "ISCC.exe (Inno Setup 6) introuvable" }

Invoke-Etape "Compilation de l'installeur" {
    & $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$publication" "/DOutputDir=$installeur" `
        (Join-Path $Racine 'installer\HAICtor.iss')
}
$setup = Join-Path $installeur "HAICtor-Setup-$Version.exe"
if (-not (Test-Path $setup)) { Stop-Construction "installeur $setup absent" }

Write-Host "Construction HAICtor $Version terminee : $setup"
