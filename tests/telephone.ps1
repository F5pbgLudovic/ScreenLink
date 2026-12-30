# Essais de l'application du téléphone, sans téléphone :  .\telephone.ps1
#   Android simulé sur le PC (Robolectric) : les vrais écrans de l'application face au vrai serveur PC
#   (commandes seulement notées) : connexion, gestes, zoom, clavier, barres, écrans, reconnexion, code faux.
#   La première fois, Gradle télécharge Robolectric. L'image et le son ne sont pas décodés ici.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot -Parent
$tc = 'J:\claude\SDRLINK Smartphone\toolchain'
$work = Join-Path $env:TEMP 'screenlink-telephone'
foreach ($d in "$work\pc", "$work\data") {
    if (Test-Path $d) { Remove-Item -Recurse -Force $d }
    New-Item -ItemType Directory -Force $d | Out-Null
}

"--- compilation du PC"
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll'
$src = Get-ChildItem "$root\pc\src" -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /target:winexe /platform:x64 /unsafe /optimize+ /codepage:65001 "/out:$work\pc\ScreenLinkPC.exe" $refs $src
if ($LASTEXITCODE) { throw 'PC : échec' }

"--- application du téléphone (Android simulé)"
$env:JAVA_HOME = "$tc\jdk"
$env:GRADLE_OPTS = '-Dfile.encoding=UTF-8'
$sdk = "$tc\sdk" -replace '\\', '/' -replace ':', '\:'
Set-Content "$PSScriptRoot\telephone\local.properties" "sdk.dir=$sdk" -Encoding ASCII
& "$tc\gradle\bin\gradle.bat" --no-daemon -p "$PSScriptRoot\telephone" --project-cache-dir "$work\cache" testDebugUnitTest "-PslWork=$work" *> "$work\journal.txt"
$code = $LASTEXITCODE
Get-Content "$work\journal.txt" -Encoding UTF8 | Select-String '  ok  |ECHEC|FAILED|PASSED|error:| vue |BUILD' | ForEach-Object Line
"essais réussis : $(@(Get-Content "$work\journal.txt" -Encoding UTF8 | Select-String '  ok  ').Count)"
if ($code) { throw "application du téléphone : échec (détail dans $work\journal.txt)" }
