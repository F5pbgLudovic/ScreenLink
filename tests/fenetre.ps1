# Essai de la fenêtre du PC qui affiche le téléphone, face à un faux téléphone :  .\fenetre.ps1
#   menu du clic droit, commandes masquées, téléphone en veille et réveil, liaison coupée, reprise.
#   Copie isolée ; aucun clic réel : les messages vont aux seules fenêtres de l'essai, ouvertes sur l'écran de VS Code.
#   Captures dans %TEMP%\screenlink-fenetre.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $env:TEMP 'screenlink-fenetre'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force "$work\data", "$work\tel" | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll'
$src = Get-ChildItem "$root\pc\src" -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /target:winexe /platform:x64 /unsafe /optimize+ /codepage:65001 "/out:$work\ScreenLinkPC.exe" $refs $src
if ($LASTEXITCODE) { throw 'PC : échec' }
& $csc /nologo /target:exe /platform:x64 /unsafe /codepage:65001 /main:ScreenLinkPC.FauxTelephone "/out:$work\FauxTelephone.exe" $refs $src "$PSScriptRoot\FauxTelephone.cs"
if ($LASTEXITCODE) { throw 'faux téléphone : échec' }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
public static class Win
{
    public struct RECT { public int Left, Top, Right, Bottom; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    public static List<IntPtr> Windows(int pid)
    {
        List<IntPtr> r = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero);
        return r;
    }
    public static string Title(IntPtr h) { StringBuilder s = new StringBuilder(200); GetWindowText(h, s, 200); return s.ToString(); }
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.IDispatch)] out object acc);

    /// Choisit une ligne du menu par son texte, par l'accessibilité de Windows (sans souris). Retourne "ok" ou les lignes vues.
    public static string MenuItem(IntPtr menu, string text)
    {
        Guid iid = new Guid("00020400-0000-0000-C000-000000000046");
        object acc;
        if (AccessibleObjectFromWindow(menu, 0xFFFFFFFC, ref iid, out acc) != 0) return "menu illisible";
        BindingFlags get = BindingFlags.GetProperty;
        int n = (int)acc.GetType().InvokeMember("accChildCount", get, null, acc, null);
        string seen = "";
        for (int i = 1; i <= n; i++)
        {
            object child = acc.GetType().InvokeMember("accChild", get, null, acc, new object[] { i });
            if (child == null) continue;
            string name = child.GetType().InvokeMember("accName", get, null, child, new object[] { 0 }) as string;
            seen += "[" + name + "]";
            if (name != text) continue;
            child.GetType().InvokeMember("accDoDefaultAction", BindingFlags.InvokeMethod, null, child, new object[] { 0 });
            return "ok";
        }
        return seen;
    }

    /// La vue du téléphone : le plus grand enfant direct de la fenêtre.
    public static IntPtr View(IntPtr main)
    {
        IntPtr best = IntPtr.Zero; long area = 0;
        EnumChildWindows(main, delegate(IntPtr h, IntPtr l)
        {
            if (GetParent(h) != main || !IsWindowVisible(h)) return true;
            RECT r; GetWindowRect(h, out r);
            long a = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
            if (a > area) { area = a; best = h; }
            return true;
        }, IntPtr.Zero);
        return best;
    }
}
'@
[Win]::SetProcessDPIAware() | Out-Null

$failures = 0
function Check($name, $ok, $detail = '') {
    if ($ok) { "  ok    $name" } else { "  ECHEC $name   -> $detail"; $script:failures++ }
}
function Get-Journal { if (Test-Path "$work\data\log.txt") { @(Get-Content "$work\data\log.txt" -Encoding UTF8) } else { @() } }
function Received { if (Test-Path "$work\tel\recu.txt") { @(Get-Content "$work\tel\recu.txt" -Encoding UTF8) } else { @() } }
function Wait-For([scriptblock]$cond, $seconds = 10) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 100 }
    return [bool](& $cond)
}
function Get-Main { @([Win]::Windows($script:pc.Id) | Where-Object { [Win]::Title($_).StartsWith('ScreenLink V') })[0] }
function Get-Menu { @([Win]::Windows($script:pc.Id) | Where-Object { -not [Win]::Title($_).StartsWith('ScreenLink V') })[0] }
function Get-Size($h) { $r = New-Object Win+RECT; [Win]::GetWindowRect($h, [ref]$r) | Out-Null; [pscustomobject]@{ W = $r.Right - $r.Left; H = $r.Bottom - $r.Top } }
function Get-Client($h) { $r = New-Object Win+RECT; [Win]::GetClientRect($h, [ref]$r) | Out-Null; [pscustomobject]@{ W = $r.Right; H = $r.Bottom } }
function Send-Click($h, [switch]$Right) {
    $s = Get-Size $h
    $at = [IntPtr](([int]($s.H / 2) -shl 16) -bor [int]($s.W / 2))
    if ($Right) { [Win]::PostMessage($h, 0x204, [IntPtr]2, $at) | Out-Null; Start-Sleep -Milliseconds 80; [Win]::PostMessage($h, 0x205, [IntPtr]0, $at) | Out-Null }
    else { [Win]::PostMessage($h, 0x201, [IntPtr]1, $at) | Out-Null; Start-Sleep -Milliseconds 80; [Win]::PostMessage($h, 0x202, [IntPtr]0, $at) | Out-Null }
    Start-Sleep -Milliseconds 700
}
function Save-Shot($h, $name) {
    $s = Get-Size $h
    $b = New-Object System.Drawing.Bitmap($s.W, $s.H)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $dc = $g.GetHdc()
    [Win]::PrintWindow($h, $dc, 2) | Out-Null
    $g.ReleaseHdc($dc); $g.Dispose()
    $b.Save("$work\$name.png", [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}
function Open-Menu { Send-Click ([Win]::View((Get-Main))) -Right; Wait-For { Get-Menu } 3 | Out-Null; Get-Menu }
function Invoke-Menu($text) {
    $m = Open-Menu
    if (-not $m) { throw "menu absent ($text)" }
    $seen = [Win]::MenuItem($m, $text)
    if ($seen -ne 'ok') { throw "ligne de menu absente : $text (vu : $seen)" }
    Start-Sleep -Milliseconds 900
}
function Test-BarsShown { (Get-Size ([Win]::View((Get-Main)))).H -lt (Get-Client (Get-Main)).H - 20 }

# fenêtre d'essai sur l'écran où se trouve VS Code
$vs = Get-Process Code -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$screen = if ($vs) { [System.Windows.Forms.Screen]::FromHandle($vs.MainWindowHandle) } else { [System.Windows.Forms.Screen]::PrimaryScreen }
$wa = $screen.WorkingArea
$port = 27400 + (Get-Random -Maximum 500)
$settings = "Mode=wifi`nHost=127.0.0.1`nPin=123456`nPort=$port`nAudio=1`nNoSleep=1`nX=$($wa.Right - 560)`nY=$($wa.Top + 20)`nW=450`nH=$([Math]::Min(900, $wa.Height - 40))"
[IO.File]::WriteAllText("$work\data\settings.ini", $settings)
$env:SCREENLINK_DATA = "$work\data"
$fake = Start-Process "$work\FauxTelephone.exe" -ArgumentList $port, '123456', "`"$work\tel`"" -PassThru -WindowStyle Hidden
$pc = $null
try {
    $pc = Start-Process "$work\ScreenLinkPC.exe" -ArgumentList '/connect' -PassThru
    Check 'connexion au faux téléphone' (Wait-For { Received | Where-Object { $_ -like 'réglages*' } } 15) (Received)
    Check 'case « Pas de veille » transmise au téléphone' ((Received) -contains 'réglages pas-de-veille=1') (Received)
    Start-Sleep 3
    Check 'fenêtre trouvée' ([bool](Get-Main)) ([Win]::Windows($pc.Id).Count)
    Save-Shot (Get-Main) '1-connecte'

    $m = Open-Menu
    Check 'clic droit : un menu s''ouvre' ([bool]$m)
    if ($m) { Save-Shot $m '2-menu' }
    Check 'clic droit : rien n''est envoyé au téléphone' (-not ((Received) -match '^(touche|doigt)')) (Received)
    [Win]::PostMessage($m, 0x100, [IntPtr]0x1B, [IntPtr]0) | Out-Null                        # Échap : referme
    Start-Sleep -Milliseconds 500

    Invoke-Menu 'Masquer les commandes'
    Check 'menu : commandes masquées, il ne reste que le téléphone' (-not (Test-BarsShown)) "$((Get-Size ([Win]::View((Get-Main)))).H) / $((Get-Client (Get-Main)).H)"
    Check 'choix retenu pour la prochaine fois' ((Get-Content "$work\data\settings.ini") -contains 'BarsHidden=1') (Get-Content "$work\data\settings.ini")
    Start-Sleep 1
    Save-Shot (Get-Main) '3-masque'

    Set-Content "$work\tel\veille" '1'
    Start-Sleep 2
    Save-Shot (Get-Main) '4-veille'
    $n = (Received).Count
    Send-Click ([Win]::View((Get-Main)))
    Start-Sleep 1
    $new = @(Received | Select-Object -Skip $n)
    Check 'en veille, un clic réveille le téléphone (sans le toucher)' (($new -contains 'touche 7') -and -not ($new -match '^doigt')) $new
    Start-Sleep 1
    Save-Shot (Get-Main) '5-reveille'
    $n = (Received).Count
    Send-Click ([Win]::View((Get-Main)))
    $new = @(Received | Select-Object -Skip $n)
    Check 'réveillé : le clic redevient un toucher' (($new -match '^doigt 0 ').Count -eq 1) $new

    Set-Content "$work\tel\muet" '1'
    Start-Sleep 6
    Save-Shot (Get-Main) '6-muet'
    Check 'téléphone muet : « Liaison interrompue » en attendant' (-not ((Get-Journal) -match 'Link ferme'))
    Start-Sleep 5
    Save-Shot (Get-Main) '7-coupee'
    Check 'puis la liaison est fermée' ([bool]((Get-Journal) -match 'Link ferme : Connexion perdue')) (Get-Journal)
    Remove-Item "$work\tel\muet"

    Invoke-Menu 'Afficher les commandes'
    Check 'menu : commandes de nouveau affichées' (Test-BarsShown)
    Save-Shot (Get-Main) '8-affichees'
    $n = @(Received | Where-Object { $_ -eq 'connecté' }).Count
    Invoke-Menu 'Connecter'
    Check 'menu « Connecter » : liaison reprise' (Wait-For { @(Received | Where-Object { $_ -eq 'connecté' }).Count -gt $n } 10) (Received)
    Start-Sleep 3
    Save-Shot (Get-Main) '9-reprise'
    $n = (Received).Count
    Invoke-Menu '◀ Retour'
    Check 'menu « Retour » : touche Retour du téléphone' (@(Received | Select-Object -Skip $n) -contains 'touche 1') (Received | Select-Object -Skip $n)

    [Win]::PostMessage((Get-Main), 0x10, [IntPtr]0, [IntPtr]0) | Out-Null
    Check 'fermeture' ($pc.WaitForExit(8000))

    # relancé avec les commandes masquées : écran neutre, et le menu pour se connecter
    (Get-Content "$work\data\settings.ini") -replace '^BarsHidden=0$', 'BarsHidden=1' | Set-Content "$work\data\settings.ini"
    $pc = Start-Process "$work\ScreenLinkPC.exe" -PassThru
    Wait-For { Get-Main } 10 | Out-Null
    Start-Sleep 2
    Check 'relance : commandes restées masquées' (-not (Test-BarsShown))
    Save-Shot (Get-Main) '10-relance'
    $n = @(Received | Where-Object { $_ -eq 'connecté' }).Count
    Invoke-Menu 'Connecter'
    Check 'relance : connexion par le menu' (Wait-For { @(Received | Where-Object { $_ -eq 'connecté' }).Count -gt $n } 10) (Received)
    Start-Sleep 3
    Save-Shot (Get-Main) '11-relance-connectee'
    [Win]::PostMessage((Get-Main), 0x10, [IntPtr]0, [IntPtr]0) | Out-Null
    $pc.WaitForExit(8000) | Out-Null
}
finally {
    if ($pc) { Stop-Process -Id $pc.Id -ErrorAction SilentlyContinue }
    Stop-Process -Id $fake.Id -ErrorAction SilentlyContinue
    $env:SCREENLINK_DATA = $null
}
"captures : $work"
if ($failures) { throw "fenêtre du PC : $failures échec(s)" }
"fenêtre du PC : tout est bon"
