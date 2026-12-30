using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;

namespace ScreenLinkPC
{
    /// <summary>Pare-feu Windows : le téléphone doit pouvoir joindre le PC (réseau local seulement).</summary>
    static class Firewall
    {
        public enum State { Allowed, Blocked, Missing, Unknown }

        static object Get(object o, string name) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }

        /// <summary>Lit les règles (sans droits administrateur).</summary>
        public static State Check(int port)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                if (t == null) return State.Unknown;
                object policy = Activator.CreateInstance(t);
                IEnumerable rules = (IEnumerable)Get(policy, "Rules");
                string exe = Application.ExecutablePath;
                bool allowed = false;
                foreach (object r in rules)
                {
                    if (!(bool)Get(r, "Enabled") || (int)Get(r, "Direction") != 1) continue;       // règles entrantes actives
                    string app = Get(r, "ApplicationName") as string;
                    if (string.IsNullOrEmpty(app) || !string.Equals(Environment.ExpandEnvironmentVariables(app), exe, StringComparison.OrdinalIgnoreCase)) continue;
                    int proto = (int)Get(r, "Protocol");
                    if (proto != 6 && proto != 256) continue;                                          // TCP ou tous
                    string ports = Get(r, "LocalPorts") as string;
                    if (!string.IsNullOrEmpty(ports) && ports != "*" && Array.IndexOf(ports.Split(','), port.ToString()) < 0) continue;
                    if ((int)Get(r, "Action") == 0) return State.Blocked;                              // un blocage l'emporte
                    allowed = true;
                }
                return allowed ? State.Allowed : State.Missing;
            }
            catch (Exception e) { Log.W("Pare-feu : " + e.Message); return State.Unknown; }
        }

        /// <summary>Ajoute les règles (une fenêtre Windows demande l'autorisation). Retourne faux si refusé.</summary>
        public static bool Allow(int port)
        {
            string exe = Application.ExecutablePath;
            string from = "remoteip=LocalSubnet,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,100.64.0.0/10";
            string add = "netsh advfirewall firewall add rule name=\"ScreenLink PC\" dir=in action=allow profile=any " + from
                         + " program=\"" + exe + "\" localport=" + port + " protocol=";
            string cmd = "netsh advfirewall firewall delete rule name=all dir=in program=\"" + exe + "\" & " + add + "TCP & " + add + "UDP";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c " + cmd);
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi)) p.WaitForExit(30000);
                return true;
            }
            catch (Win32Exception) { return false; }          // demande refusée
            catch (Exception e) { Log.W("Pare-feu : " + e.Message); return false; }
        }
    }
}
