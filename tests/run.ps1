# Essais de la commande du PC depuis le téléphone, sans téléphone :  .\run.ps1  [-Saisie]
#   gestes et zoom (Java), puis un serveur isolé (localhost, commandes seulement notées) interrogé par le même
#   code Java que l'application Android, et l'image reçue est décodée.
#   -Saisie : en plus, vraie souris et vrai clavier dans une fenêtre d'essai (seulement si le PC est inutilisé depuis 60 s).
param([switch]$Saisie)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8      # accents des programmes Java et C#
$root = Split-Path $PSScriptRoot -Parent
$jdk = 'J:\claude\SDRLINK Smartphone\toolchain\jdk\bin'
$work = Join-Path $env:TEMP 'screenlink-essais'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force "$work\java", "$work\data", "$work\out" | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll'
$src = Get-ChildItem "$root\pc\src" -Filter *.cs | ForEach-Object { $_.FullName }

"--- compilation"
& $csc /nologo /target:winexe /platform:x64 /unsafe /optimize+ /codepage:65001 "/out:$work\ScreenLinkPC.exe" $refs $src
if ($LASTEXITCODE) { throw 'PC : échec' }
& $csc /nologo /target:exe /platform:x64 /unsafe /codepage:65001 "/out:$work\DecodeCheck.exe" $refs "$root\pc\src\MfDecoder.cs" "$PSScriptRoot\DecodeCheck.cs"
if ($LASTEXITCODE) { throw 'DecodeCheck : échec' }
$pure = Get-ChildItem "$root\android\app\src\main\java\fr\f5pbg\screenlink\pc" -Filter *.java | ForEach-Object { $_.FullName }
& "$jdk\javac.exe" -encoding UTF-8 -d "$work\java" $pure "$PSScriptRoot\GestureTest.java" "$PSScriptRoot\PcLinkTest.java"
if ($LASTEXITCODE) { throw 'Java : échec' }

"--- gestes et zoom"
& "$jdk\java.exe" '-Dfile.encoding=UTF-8' '-Dsun.stdout.encoding=UTF-8' -cp "$work\java" GestureTest
if ($LASTEXITCODE) { throw 'gestes : échec' }

"--- liaison"
$port = 27300 + (Get-Random -Maximum 600)
Set-Content "$work\data\settings.ini" "ServerOn=1`nServerPin=123456`nServerPort=$port`nServerAudio=1`nTray=1" -Encoding ASCII
$env:SCREENLINK_DATA = "$work\data"
$server = Start-Process "$work\ScreenLinkPC.exe" -ArgumentList '/tray', '/srv-loopback', '/srv-dryinput' -PassThru
try {
    Start-Sleep 2
    & "$jdk\java.exe" '-Dfile.encoding=UTF-8' '-Dsun.stdout.encoding=UTF-8' -cp "$work\java" PcLinkTest 127.0.0.1 $port 123456 "$work\out" 6 255 commandes     # réglages de départ du téléphone
    if ($LASTEXITCODE) { throw 'liaison : échec' }
}
finally {
    Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
    $env:SCREENLINK_DATA = $null
}
Add-Type -AssemblyName System.Windows.Forms
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
"--- image reçue ($($b.Width)x$($b.Height) attendu, $work\out\image.png)"
& "$work\DecodeCheck.exe" "$work\out\video.bin" "$work\out\image.png" $b.Width $b.Height
"--- journal du serveur"
Get-Content "$work\data\log.txt" -Encoding UTF8 | Select-String 'essai :|Écran|DXGI|Appareil'

if ($Saisie) {
    "--- vraie souris et vrai clavier (ne touchez à rien)"
    & $csc /nologo /target:exe /platform:x64 /unsafe /codepage:65001 /main:InjectCheck "/out:$work\InjectCheck.exe" $refs $src "$PSScriptRoot\InjectCheck.cs"
    if ($LASTEXITCODE) { throw 'InjectCheck : échec' }
    $env:SCREENLINK_DATA = "$work\data"
    try { & "$work\InjectCheck.exe" 60 600 } finally { $env:SCREENLINK_DATA = $null }
}
