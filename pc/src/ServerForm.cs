using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ScreenLinkPC
{
    /// <summary>Fenêtre « Accès au PC depuis le téléphone ».</summary>
    sealed class ServerForm : Form
    {
        const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run", RUN_NAME = "ScreenLinkPC";

        readonly Settings st;
        readonly PcServer server;
        readonly Action settingsChanged, elevate;
        CheckBox chkOn, chkAudio, chkUsb, chkTray, chkAutoStart;
        Label lblState, lblPin, lblIp, lblFw;
        Button btnKick, btnFw, btnAdmin;
        readonly Timer refresh = new Timer { Interval = 1000 };
        bool loading = true;
        int fwTick;
        Firewall.State fw = Firewall.State.Unknown;

        static readonly Color Dim = Color.FromArgb(170, 182, 205);

        public ServerForm(Settings settings, PcServer srv, Action onChange, Action restartElevated)
        {
            st = settings; server = srv; settingsChanged = onChange; elevate = restartElevated;
            Text = L.T("Commander ce PC depuis le téléphone", "Control this PC from the phone");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(24, 28, 36); ForeColor = Color.White;
            Font = new Font("Segoe UI", 9.5f);
            KeyPreview = true;

            FlowLayoutPanel p = new FlowLayoutPanel();
            p.FlowDirection = FlowDirection.TopDown; p.WrapContents = false; p.AutoSize = true; p.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            p.Padding = new Padding(16, 12, 16, 14);
            Controls.Add(p);

            chkOn = Check(p, L.T("Autoriser le téléphone à voir et commander ce PC", "Let the phone view and control this PC"), st.ServerOn);
            chkOn.Font = new Font(Font, FontStyle.Bold);
            lblState = Lab(p, "", Color.White);
            lblState.Margin = new Padding(20, 2, 0, 10);

            FlowLayoutPanel pinRow = Row(p);
            Label c = new Label { Text = L.T("Code :", "Code:"), AutoSize = true, Margin = new Padding(0, 12, 6, 0) };
            pinRow.Controls.Add(c);
            lblPin = new Label { AutoSize = true, Font = new Font("Consolas", 24, FontStyle.Bold), ForeColor = Color.FromArgb(255, 214, 79), Margin = new Padding(0, 0, 14, 0) };
            pinRow.Controls.Add(lblPin);
            Button np = Btn(L.T("Nouveau code", "New code"), 130);
            np.Margin = new Padding(0, 7, 0, 0);
            np.Click += delegate { st.ServerPin = PcServer.NewPin(); st.Save(); server.Disconnect(); Reload(); };
            pinRow.Controls.Add(np);

            lblIp = Lab(p, "", Color.White);
            lblIp.Margin = new Padding(0, 6, 0, 6);
            btnKick = Btn(L.T("Déconnecter le téléphone", "Disconnect the phone"), 220);
            btnKick.Click += delegate { server.Disconnect(); };
            p.Controls.Add(btnKick);

            Sep(p);
            chkAudio = Check(p, L.T("Transmettre le son du PC au téléphone", "Send the PC sound to the phone"), st.ServerAudio);
            chkUsb = Check(p, L.T("Aussi par câble USB (débogage USB activé sur le téléphone)", "Also over USB cable (USB debugging enabled on the phone)"), st.ServerUsb);
            chkTray = Check(p, L.T("Rester actif près de l'horloge quand on ferme la fenêtre", "Stay active near the clock when the window is closed"), st.Tray);
            chkAutoStart = Check(p, L.T("Démarrer avec Windows (réduit près de l'horloge)", "Start with Windows (minimized near the clock)"), AutoStartOn());

            Sep(p);
            lblFw = Lab(p, "", Color.White);
            btnFw = Btn(L.T("Autoriser dans le pare-feu Windows…", "Allow in Windows Firewall…"), 280);
            btnFw.Click += delegate
            {
                btnFw.Enabled = false;
                if (!Firewall.Allow(server.Port)) MessageBox.Show(this, L.T("L'autorisation n'a pas été accordée.", "Permission was not granted."), "ScreenLink");
                btnFw.Enabled = true;
                fwTick = 0;
                Reload();
            };
            p.Controls.Add(btnFw);

            if (!Desktop.Elevated)
            {
                Label a = Lab(p, L.T("Pour commander aussi les programmes lancés en administrateur :", "To also control programs run as administrator:"), Dim);
                a.Margin = new Padding(0, 10, 0, 2);
                btnAdmin = Btn(L.T("Relancer en administrateur", "Restart as administrator"), 220);
                btnAdmin.Click += delegate { elevate(); };
                p.Controls.Add(btnAdmin);
            }

            Sep(p);
            Lab(p, L.T("Sur le téléphone : ScreenLink → « Commander le PC », choisissez ce PC\net saisissez le code.\nRéseau de la maison uniquement ; la liaison n'est pas chiffrée.",
                        "On the phone: ScreenLink → “Control the PC”, pick this PC\nand enter the code.\nHome network only; the link is not encrypted."), Dim);

            chkOn.CheckedChanged += delegate
            {
                if (loading) return;
                st.ServerOn = chkOn.Checked; st.Save();
                if (chkOn.Checked) { if (!server.Start()) MessageBox.Show(this, server.Error, "ScreenLink"); }
                else server.Stop();
                fwTick = 0;
                settingsChanged();
                Reload();
            };
            chkAudio.CheckedChanged += delegate { if (loading) return; st.ServerAudio = chkAudio.Checked; st.Save(); server.Renew(); };
            chkUsb.CheckedChanged += delegate { if (loading) return; st.ServerUsb = chkUsb.Checked; st.Save(); };
            chkTray.CheckedChanged += delegate { if (loading) return; st.Tray = chkTray.Checked; st.Save(); settingsChanged(); };
            chkAutoStart.CheckedChanged += delegate
            {
                if (loading) return;
                SetAutoStart(chkAutoStart.Checked);
                if (chkAutoStart.Checked && !chkTray.Checked) chkTray.Checked = true;
            };

            ClientSize = p.PreferredSize;
            refresh.Tick += delegate { Reload(); };
            refresh.Start();
            FormClosed += delegate { refresh.Dispose(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            loading = false;
            Reload();
        }

        static FlowLayoutPanel Row(Control parent)
        {
            FlowLayoutPanel r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            parent.Controls.Add(r);
            return r;
        }

        static Label Lab(Control parent, string text, Color color)
        {
            Label l = new Label { Text = text, AutoSize = true, ForeColor = color, Margin = new Padding(0, 2, 0, 2), MaximumSize = new Size(470, 0) };
            parent.Controls.Add(l);
            return l;
        }

        static CheckBox Check(Control parent, string text, bool on)
        {
            CheckBox c = new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            parent.Controls.Add(c);
            return c;
        }

        static Button Btn(string text, int width)
        {
            Button b = new Button { Text = text, Width = width, Height = 30, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(48, 58, 78), ForeColor = Color.White };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        static void Sep(Control parent)
        {
            parent.Controls.Add(new Label { Height = 1, Width = 460, BackColor = Color.FromArgb(60, 70, 90), Margin = new Padding(0, 10, 0, 8) });
        }

        public static bool AutoStartOn()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY))
                {
                    string v = k == null ? null : k.GetValue(RUN_NAME) as string;
                    return v != null && v.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        static void SetAutoStart(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RUN_KEY))
                {
                    if (on) k.SetValue(RUN_NAME, "\"" + Application.ExecutablePath + "\" /tray");
                    else k.DeleteValue(RUN_NAME, false);
                }
            }
            catch (Exception e) { Log.W("Démarrage automatique : " + e.Message); }
        }

        void Reload()
        {
            PcSession s = server.Current;
            if (!server.Running)
            {
                lblState.Text = server.Error.Length > 0 ? server.Error : L.T("Désactivé", "Disabled");
                lblState.ForeColor = server.Error.Length > 0 ? Color.FromArgb(255, 130, 110) : Dim;
            }
            else if (s != null)
            {
                lblState.Text = "● " + L.T("Commandé par ", "Controlled by ") + (s.Name.Length > 0 ? s.Name : s.Address) + "  (" + s.Address + ")";
                lblState.ForeColor = Color.FromArgb(90, 220, 120);
            }
            else
            {
                lblState.Text = "● " + L.T("En attente du téléphone", "Waiting for the phone");
                lblState.ForeColor = Color.FromArgb(255, 200, 80);
            }
            btnKick.Visible = s != null;
            string pin = st.ServerPin.Length == 6 ? st.ServerPin : "······";
            lblPin.Text = pin.Substring(0, 3) + " " + pin.Substring(3);
            lblIp.Text = L.T("Adresse IP de ce PC : ", "This PC's IP address: ") + string.Join(",  ", PcServer.Addresses().ToArray()) + "   (port " + server.Port + ")";

            // lecture des règles du pare-feu : quelques secondes d'intervalle suffisent
            if (fwTick-- <= 0) { fw = Firewall.Check(server.Port); fwTick = 5; }
            if (fw == Firewall.State.Allowed)
            {
                lblFw.Text = L.T("✔ Pare-feu : le téléphone peut joindre ce PC", "✔ Firewall: the phone can reach this PC");
                lblFw.ForeColor = Color.FromArgb(90, 220, 120);
            }
            else
            {
                lblFw.Text = fw == Firewall.State.Blocked
                    ? L.T("✘ Le pare-feu Windows bloque ScreenLink (Wi-Fi impossible).", "✘ Windows Firewall blocks ScreenLink (no Wi-Fi).")
                    : L.T("Pare-feu Windows : autorisez ScreenLink pour la liaison Wi-Fi.", "Windows Firewall: allow ScreenLink for Wi-Fi.");
                lblFw.ForeColor = fw == Firewall.State.Blocked ? Color.FromArgb(255, 130, 110) : Color.FromArgb(255, 200, 80);
            }
            btnFw.Visible = fw != Firewall.State.Allowed;
            ClientSize = Controls[0].PreferredSize;
        }
    }
}
