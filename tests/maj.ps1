# Essai du bouton « Mise à jour » du PC, face à un faux dépôt sur ce PC :  .\maj.ps1
#   nouvelle version signalée, refus, fichier non conforme, déjà à jour, dépôt muet, installation et relance.
#   Copie isolée ; aucun clic réel : les messages vont aux seules fenêtres de l'essai, ouvertes sur l'écran de VS Code.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $env:TEMP 'screenlink-maj'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force "$work\data", "$work\app", "$work\neuf", "$work\web\dl" | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll'
$src = Get-ChildItem "$root\pc\src" -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /target:winexe /platform:x64 /unsafe /optimize+ /codepage:65001 "/out:$work\neuf\ScreenLinkPC.exe" $refs $src
if ($LASTEXITCODE) { throw 'PC : échec' }
# une « nouvelle version » factice : elle note seulement comment on l'a lancée
Set-Content "$work\neuf\Factice.cs" 'using System; using System.IO; class F { static void Main(string[] a) { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lance.txt"), string.Join(" ", a)); } }'
& $csc /nologo /target:winexe "/out:$work\neuf\Factice.exe" "$work\neuf\Factice.cs"
if ($LASTEXITCODE) { throw 'factice : échec' }
$exe = "$work\app\ScreenLinkPC.exe"
$version = [regex]::Match((Get-Content "$root\pc\src\MainForm.cs" -Raw), 'Version = "([^"]+)"').Groups[1].Value

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class Fen
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, StringBuilder l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    public static string Text(IntPtr h) { StringBuilder s = new StringBuilder(1000); IntPtr r; SendMessageTimeout(h, 0x000D, (IntPtr)1000, s, 2, 2000, out r); return s.ToString(); }
    public static string Class(IntPtr h) { StringBuilder s = new StringBuilder(200); GetClassName(h, s, 200); return s.ToString(); }
    public static List<IntPtr> Windows(int pid)
    {
        List<IntPtr> r = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero);
        return r;
    }
    public static List<IntPtr> Children(IntPtr parent)
    {
        List<IntPtr> r = new List<IntPtr>();
        EnumChildWindows(parent, delegate(IntPtr h, IntPtr l) { r.Add(h); return true; }, IntPtr.Zero);
        return r;
    }
}
'@
[Fen]::SetProcessDPIAware() | Out-Null

$failures = 0
function Check($name, $ok, $detail = '') {
    if ($ok) { "  ok    $name" } else { "  ECHEC $name   -> $detail"; $script:failures++ }
}
function Wait-For([scriptblock]$cond, $seconds = 10) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 100 }
    return [bool](& $cond)
}
function Get-Main($p) { @([Fen]::Windows($p.Id) | Where-Object { [Fen]::Text($_).StartsWith('ScreenLink V') })[0] }
function Get-Dialog($p) { @([Fen]::Windows($p.Id) | Where-Object { [Fen]::Class($_) -eq '#32770' })[0] }
function Get-Button($p) { $m = Get-Main $p; if ($m) { @([Fen]::Children($m) | Where-Object { [Fen]::Class($_) -like '*BUTTON*' -and [Fen]::Text($_).StartsWith([string][char]0x2B06) })[0] } }
function Get-ButtonText($p) { $b = Get-Button $p; if ($b) { [Fen]::Text($b) } else { '' } }
function Get-DialogText($d) { (@([Fen]::Children($d) | Where-Object { [Fen]::Class($_) -eq 'Static' } | ForEach-Object { [Fen]::Text($_) }) -join ' ').Trim() }
function Press-Update($p) {
    $b = Get-Button $p
    [Fen]::PostMessage($b, 0x00F5, [IntPtr]0, [IntPtr]0) | Out-Null          # BM_CLICK
    Wait-For { Get-Dialog $p } 40 | Out-Null
    $d = Get-Dialog $p
    if ($d) { Start-Sleep -Milliseconds 300; [pscustomobject]@{ Window = $d; Text = Get-DialogText $d } }
}
function Answer($p, $d, $id) {                                                 # 1 OK, 6 Oui, 7 Non
    [Fen]::PostMessage($d.Window, 0x111, [IntPtr]$id, [IntPtr]0) | Out-Null
    Wait-For { (Get-Dialog $p) -ne $d.Window } 5 | Out-Null
}
function Save-Shot($h, $name) {
    $r = New-Object Fen+RECT; [Fen]::GetWindowRect($h, [ref]$r) | Out-Null
    $b = New-Object System.Drawing.Bitmap(($r.Right - $r.Left), ($r.Bottom - $r.Top))
    $g = [System.Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc()
    [Fen]::PrintWindow($h, $dc, 2) | Out-Null
    $g.ReleaseHdc($dc); $g.Dispose()
    $b.Save("$work\$name.png", [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}
function Sha($f) { (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant() }
function Set-Release($tag, $file, $sha) {
    Copy-Item $file "$work\web\dl\ScreenLinkPC.exe" -Force
    if (-not $sha) { $sha = Sha "$work\web\dl\ScreenLinkPC.exe" }
    Set-Content "$work\web\latest" ('{"tag_name":"' + $tag + '","assets":[{"name":"ScreenLinkPC.exe","digest":"sha256:' + $sha + '","browser_download_url":"' + $base + 'dl/ScreenLinkPC.exe"}]}') -Encoding UTF8
}
function Start-Web {
    Start-Process python -ArgumentList '-I', '-m', 'http.server', $port, '--bind', '127.0.0.1', '--directory', "`"$work\web`"" -PassThru -WindowStyle Hidden -RedirectStandardError "$work\web.log"
}
function Start-App { $p = Start-Process $exe -ArgumentList '/depot', "${base}latest" -PassThru; Wait-For { Get-Button $p } 15 | Out-Null; $p }

$vs = Get-Process Code -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$screen = if ($vs) { [System.Windows.Forms.Screen]::FromHandle($vs.MainWindowHandle) } else { [System.Windows.Forms.Screen]::PrimaryScreen }
$wa = $screen.WorkingArea
[IO.File]::WriteAllText("$work\data\settings.ini", "X=$($wa.Right - 560)`nY=$($wa.Top + 20)`nW=480`nH=$([Math]::Min(820, $wa.Height - 40))")
$port = 27900 + (Get-Random -Maximum 90)
$base = "http://127.0.0.1:$port/"
Copy-Item "$work\neuf\ScreenLinkPC.exe" $exe
$original = Sha $exe
$env:SCREENLINK_DATA = "$work\data"
Set-Release 'v9.9' "$work\neuf\Factice.exe"
$web = Start-Web
$pc = $null
try {
    Start-Sleep 1
    $pc = Start-App
    Check 'au démarrage, la nouvelle version est signalée sur le bouton' (Wait-For { (Get-ButtonText $pc) -like '*9.9' } 20) (Get-ButtonText $pc)
    Start-Sleep 1
    Save-Shot (Get-Main $pc) '1-signalee'

    $d = Press-Update $pc
    Check 'le bouton demande avant d''installer' ($d -and $d.Text -like "*9.9*$version*") $d.Text
    if ($d) { Save-Shot $d.Window '2-question'; Answer $pc $d 7 }
    Start-Sleep 1
    Check '« Non » : rien n''est changé' ((Sha $exe) -eq $original -and -not $pc.HasExited) ''

    Set-Release 'v9.9' "$work\neuf\Factice.exe" ('0' * 64)
    $d = Press-Update $pc
    if ($d) { Answer $pc $d 6 }
    Wait-For { $x = Get-Dialog $pc; $x -and (Get-DialogText $x) -like '*conforme*' } 15 | Out-Null
    $x = Get-Dialog $pc
    Check 'fichier non conforme : refusé et dit' ($x -and (Get-DialogText $x) -like '*pas conforme*') $(if ($x) { Get-DialogText $x })
    if ($x) { Answer $pc ([pscustomobject]@{ Window = $x }) 2 }
    Check 'fichier non conforme : programme intact, aucun reste' ((Sha $exe) -eq $original -and -not (Test-Path "$exe.nouveau") -and -not (Test-Path "$exe.ancien")) (Get-ChildItem "$work\app" | ForEach-Object Name)

    Set-Release "v$version" "$work\neuf\Factice.exe"
    $d = Press-Update $pc
    Check 'version publiée identique : « à jour »' ($d -and $d.Text -like "*à jour (version $version)*") $d.Text
    if ($d) { Answer $pc $d 2 }
    Check 'le bouton redevient « Mise à jour »' (Wait-For { (Get-ButtonText $pc) -like '*Mise à jour' } 5) (Get-ButtonText $pc)

    Stop-Process -Id $web.Id; $web.WaitForExit(5000) | Out-Null
    $d = Press-Update $pc
    Check 'dépôt muet : message clair' ($d -and $d.Text -like '*ne répond pas*') $d.Text
    if ($d) { Answer $pc $d 2 }

    Set-Release 'v9.9' "$work\neuf\Factice.exe"
    $web = Start-Web
    Start-Sleep 1
    $d = Press-Update $pc
    if ($d) { Answer $pc $d 6 }
    Check 'installation : le programme ouvert se ferme' ($pc.WaitForExit(20000))
    Check 'la nouvelle version a pris sa place' ((Sha $exe) -eq (Sha "$work\neuf\Factice.exe")) (Sha $exe)
    Check 'et elle est relancée' (Wait-For { Test-Path "$work\app\lance.txt" } 10) ''
    Check 'avec l''ordre d''attendre la fin de l''ancienne' ((Get-Content "$work\app\lance.txt" -ErrorAction SilentlyContinue) -like '*/restart*') (Get-Content "$work\app\lance.txt" -ErrorAction SilentlyContinue)

    # avec le vrai programme en guise de nouvelle version : la relance et le ménage
    Remove-Item "$exe.ancien" -ErrorAction SilentlyContinue
    Copy-Item "$work\neuf\ScreenLinkPC.exe" $exe -Force
    Set-Release 'v9.9' "$work\neuf\ScreenLinkPC.exe"
    $pc = Start-App
    Wait-For { (Get-ButtonText $pc) -like '*9.9' } 20 | Out-Null
    $old = $pc.Id
    $d = Press-Update $pc
    if ($d) { Answer $pc $d 6 }
    Check 'ScreenLink se ferme pour redémarrer' ($pc.WaitForExit(20000))
    Wait-For { Get-Process ScreenLinkPC -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe -and $_.Id -ne $old } } 15 | Out-Null
    $pc = Get-Process ScreenLinkPC -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe -and $_.Id -ne $old } | Select-Object -First 1
    Check 'ScreenLink redémarre tout seul' ([bool]$pc) ''
    if ($pc) {
        Check 'sa fenêtre revient' (Wait-For { Get-Button $pc } 15) ''
        Check 'l''ancien programme est effacé' (Wait-For { -not (Test-Path "$exe.ancien") } 15) ''
        Start-Sleep 2
        Save-Shot (Get-Main $pc) '3-relance'
        [Fen]::PostMessage((Get-Main $pc), 0x10, [IntPtr]0, [IntPtr]0) | Out-Null
        Check 'fermeture' ($pc.WaitForExit(8000))
    }
}
finally {
    Get-Process ScreenLinkPC -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -ErrorAction SilentlyContinue
    Stop-Process -Id $web.Id -ErrorAction SilentlyContinue
    $env:SCREENLINK_DATA = $null
}
"captures : $work"
if ($failures) { throw "mise à jour du PC : $failures échec(s)" }
"mise à jour du PC : tout est bon"
