# Publication d'une version d'essai de HAICtor depuis le poste, sans passer par le workflow GitHub.
# Mêmes contrôles et même installeur que le workflow Release, sauf le relais HAICtor.Relay.exe, compilé en .NET
# normal (pas d'AOT : le linker C++ n'est pas installé sur le poste).
# Les livraisons (vX.Y, branche main) restent publiées par le workflow.
#
# Prérequis : branche essai, tout commité, Versions.props en X.Y.n (n > 0), rubrique [X.Y.n] dans CHANGELOG.md,
# suite de tests passée (RELEASE.md). Le script pousse la branche essai et l'étiquette, puis crée la préversion.
#
#   powershell -ExecutionPolicy Bypass -File publier-essai.ps1

$ErrorActionPreference = 'Stop'
$racine = $PSScriptRoot
Set-Location $racine
$debut = Get-Date

function Stop-Publication([string]$message) {
    Write-Host "ÉCHEC : $message" -ForegroundColor Red
    exit 1
}

function Invoke-Etape([string]$titre, [scriptblock]$action) {
    Write-Host "== $titre" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { Stop-Publication "$titre (code $LASTEXITCODE)" }
}

# --- Contrôles ---------------------------------------------------------------------------------------------------

$branche = (git rev-parse --abbrev-ref HEAD).Trim()
if ($branche -ne 'essai') { Stop-Publication "branche '$branche' : les versions d'essai se publient depuis essai" }
if (git status --porcelain) { Stop-Publication "des fichiers ne sont pas commités" }

$props = [xml](Get-Content (Join-Path $racine 'Versions.props') -Raw -Encoding UTF8)
$version = "$($props.Project.PropertyGroup.HaictorVersion)".Trim()
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)$' -or [int]$Matches[3] -eq 0) {
    Stop-Publication "Versions.props porte $version : une version d'essai s'écrit X.Y.n avec n > 0"
}
$tag = "v$version"

if (git tag --list $tag) { Stop-Publication "l'étiquette $tag existe déjà : monter Versions.props à l'indice suivant" }
if (git ls-remote --tags origin "refs/tags/$tag") { Stop-Publication "l'étiquette $tag existe déjà sur GitHub" }

$notes = @()
$dedans = $false
$trouvee = $false
foreach ($ligne in Get-Content (Join-Path $racine 'CHANGELOG.md') -Encoding UTF8) {
    if ($ligne -match '^##\s') {
        if ($dedans) { break }
        $dedans = $ligne -match ('^##\s+\[?v?' + [regex]::Escape($version) + '\]?(\s|$)')
        $trouvee = $trouvee -or $dedans
        continue
    }
    if ($dedans) { $notes += $ligne }
}
if (-not $trouvee) { Stop-Publication "rubrique $version absente de CHANGELOG.md" }
$texteNotes = ($notes -join "`n").Trim()
if (-not $texteNotes) { Stop-Publication "rubrique $version de CHANGELOG.md vide" }

$url = (git remote get-url origin).Trim()
if ($url -notmatch 'github\.com[:/](.+?)(\.git)?$') { Stop-Publication "dépôt GitHub introuvable dans '$url'" }
$depot = $Matches[1]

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
if (-not $iscc) { Stop-Publication "ISCC.exe (Inno Setup 6) introuvable" }

Write-Host "Version d'essai $version ($tag) vers $depot" -ForegroundColor Green

# --- Compilation et installeur -----------------------------------------------------------------------------------

$sortie = Join-Path $racine 'build\essai'
$publication = Join-Path $sortie 'publish'
$installeur = Join-Path $sortie 'installer'
if (Test-Path $sortie) { Remove-Item $sortie -Recurse -Force }
New-Item -ItemType Directory -Force $publication, $installeur | Out-Null
$fichierNotes = Join-Path $sortie 'notes.md'
[IO.File]::WriteAllText($fichierNotes, $texteNotes, (New-Object Text.UTF8Encoding $false))

Invoke-Etape 'Publication de HAICtor' {
    # Lu par HAICtor.csproj comme propriété MSBuild (variable d'environnement).
    $env:HAICTOR_UPDATE_REPOSITORY = $depot
    dotnet publish src/HAICtor/HAICtor.csproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        -o $publication --nologo -v q
}

Invoke-Etape 'Publication du relais HAICtor.Relay' {
    dotnet publish src/HAICtor.Relay/HAICtor.Relay.csproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        -o $publication --nologo -v q
}
if (-not (Test-Path (Join-Path $publication 'HAICtor.Relay.exe'))) { Stop-Publication "HAICtor.Relay.exe absent de la publication" }

$texteExe = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes((Join-Path $publication 'HAICtor.exe')))
if (-not $texteExe.Contains('HaictorUpdateRepository')) {
    Stop-Publication "dépôt de mise à jour absent de HAICtor.exe : vérifier l'AssemblyMetadata de HAICtor.csproj"
}

Invoke-Etape "Compilation de l'installeur" {
    & $iscc /Q "/DAppVersion=$version" "/DSourceDir=$publication" "/DOutputDir=$installeur" `
        (Join-Path $racine 'installer\HAICtor.iss')
}
$setup = Join-Path $installeur "HAICtor-Setup-$version.exe"
if (-not (Test-Path $setup)) { Stop-Publication "installeur $setup absent" }

# --- Publication -------------------------------------------------------------------------------------------------

Invoke-Etape 'Envoi de la branche essai' { git push origin essai }
Invoke-Etape "Création et envoi de l'étiquette $tag" {
    git tag $tag
    if ($LASTEXITCODE -eq 0) { git push origin $tag }
}
Invoke-Etape 'Création de la préversion GitHub' {
    gh release create $tag $setup --repo $depot --title "HAICtor $version" --notes-file $fichierNotes `
        --prerelease --verify-tag
}

$duree = [int]((Get-Date) - $debut).TotalSeconds
Write-Host "HAICtor $version publié en préversion ($duree s) : la recherche de mise à jour peut le trouver." -ForegroundColor Green
