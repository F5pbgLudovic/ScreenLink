using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace ScreenLinkPC
{
    sealed class MainForm : Form
    {
        public const string Version = "2.2";
        const string Title = "ScreenLink V" + Version + " @F5PBG 2026";
        readonly Settings st = Settings.Load();
        readonly VideoView view = new VideoView();
        readonly Panel top = new Panel();
        readonly StatusStrip strip = new StatusStrip();
        readonly ToolStripStatusLabel lbl = new ToolStripStatusLabel();
        ComboBox cbMode, cbSize, cbFps, cbRate, cbDev;
        TextBox tbHost, tbPin;
        CheckBox chkAudio, chkFinger, chkMute, chkMuteTel, chkNoNotif, chkNoSleep;
        bool dndOk = true;
        Button btnConnect;
        CheckBox chkAuto;
        const int RETRY_S = 15;
        readonly System.Windows.Forms.Timer retryTimer = new System.Windows.Forms.Timer();
        bool wantLink;          // l'utilisateur a demandé la connexion (et ne l'a pas coupée lui-même)
        int retryIn = RETRY_S;
        string lastFail = "";

        Link link;
        AudioOut aout;
        readonly object decLock = new object();
        volatile bool connecting;
        int frames, fpsShown;
        long fpsT = Stopwatch.GetTimestamp();
        string phoneName = "", extra = "";
        bool inputOk = true;
        int curW, curH;
        bool loading = true;
        bool restoredGeom;
        bool shownOnce;
        bool barsHidden;                 // commandes masquées : la fenêtre ne montre que le téléphone
        bool lost;                       // la liaison est tombée toute seule : « interrompue » plutôt qu'« absence »
        bool stale;                      // plus rien reçu du téléphone depuis quelques secondes
        bool asleep, knowsAwake;         // écran du téléphone éteint ; knowsAwake : l'application sait le dire
        ContextMenuStrip viewMenu;
        Button btnUpdate;
        volatile Updater.Found found;    // version plus récente publiée sur GitHub
        bool updating;
        int untilCheck;                  // secondes avant la prochaine recherche automatique

        // sens PC → téléphone
        public readonly PcServer Server;
        Button btnServer;
        NotifyIcon tray;
        ServerForm serverForm;
        bool startHidden, quitting, trayHintShown;
        string lastClient = "";

        public MainForm(bool hidden, string[] args)
        {
            Server = new PcServer(st);
            Server.LoopbackOnly = Array.IndexOf(args, "/srv-loopback") >= 0;   // essais
            Server.ForceGdi = Array.IndexOf(args, "/srv-gdi") >= 0;
            Server.SoftwareOnly = Array.IndexOf(args, "/srv-soft") >= 0;
            Injector.DryRun = Array.IndexOf(args, "/srv-dryinput") >= 0;
            startHidden = hidden;

            Text = Title;
            Icon = SystemIcons.Application;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.White;
            KeyPreview = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(480, 900);

            BuildTop();
            strip.Items.Add(lbl);
            strip.BackColor = Color.FromArgb(24, 28, 36);
            lbl.ForeColor = Color.White;
            view.Dock = DockStyle.Fill;
            Controls.Add(view);
            Controls.Add(strip);
            Controls.Add(top);
            view.BringToFront();

            view.Touch = delegate(int a, float x, float y) { if (link != null) link.Touch(a, x, y); };
            view.Wheel = delegate(float x, float y, int dx, int dy, bool c) { if (link != null) link.Scroll(x, y, dx, dy, c); };
            view.Key = delegate(int k) { if (link != null) link.Key(k); };
            view.WakeRequest = delegate { K(Link.KEY_WAKE); };
            view.MenuRequest = ShowViewMenu;
            barsHidden = st.BarsHidden;
            if (barsHidden) { top.Visible = false; strip.Visible = false; }

            Rectangle saved = new Rectangle(st.X, st.Y, Math.Max(st.W, 1), Math.Max(st.H, 1));
            bool visibleSaved = false;
            foreach (Screen sc in Screen.AllScreens) { Rectangle i = Rectangle.Intersect(sc.WorkingArea, saved); if (i.Width > 100 && i.Height > 100) visibleSaved = true; }
            if (st.W > 200 && st.H > 200 && visibleSaved)
            {
                Location = new Point(st.X, st.Y);
                Size = new Size(st.W, st.H);
                restoredGeom = true;
            }
            else CenterToScreen();
            loading = false;
            SetStatus(L.T("Non connecté", "Not connected"));
            Shown += delegate
            {
                shownOnce = true;
                FixRows();
                if (st.Host.Length == 0 && st.Mode == "wifi") tbHost.Focus();
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "/connect") > 0) { wantLink = true; Connect(); }
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "/srv-form") > 0) BeginInvoke((MethodInvoker)OpenServerForm);   // essais
            };
            MinimumSize = new Size(430, 500);
            FormClosing += OnClosing;
            ResizeEnd += delegate { SaveSettings(); };

            tray = new NotifyIcon();
            tray.Icon = Icon;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Ouvrir ScreenLink", "Open ScreenLink"), null, delegate { ShowFromTray(); });
            menu.Items.Add(L.T("Accès depuis le téléphone…", "Phone access…"), null, delegate { ShowFromTray(); OpenServerForm(); });
            menu.Items.Add(L.T("Rechercher une mise à jour", "Check for updates"), null, delegate { ShowFromTray(); UpdateClicked(); });
            menu.Items.Add(L.T("Quitter", "Quit"), null, delegate { Quit(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowFromTray(); };
            Server.Changed += delegate { try { if (IsHandleCreated) BeginInvoke((MethodInvoker)UpdateServerUi); } catch { } };
            if (st.ServerOn) Server.Start();
            if (startHidden && !(Server.Running && st.Tray)) startHidden = false;    // sinon l'application serait invisible et inutile
            UpdateServerUi();
            CheckQuietly();
        }

        // ------------------------------------------------------------------ mise à jour

        /// <summary>Au démarrage puis une fois par jour : le bouton signale la nouvelle version, rien n'est installé sans le demander.</summary>
        void CheckQuietly()
        {
            untilCheck = 24 * 3600;
            Thread t = new Thread(delegate()
            {
                Updater.Clean(Application.ExecutablePath);
                try { found = Updater.Look(Version); }
                catch (Exception e) { Log.W("Recherche de mise à jour : " + e.Message); }
            }) { IsBackground = true };
            t.Start();
        }

        void ShowUpdate()
        {
            if (btnUpdate == null) return;
            Updater.Found f = found;
            string text = updating ? L.T("Mise à jour…", "Updating…") : f != null ? "⬆ " + L.T("Installer la ", "Install ") + f.Version : "⬆ " + L.T("Mise à jour", "Update");
            Color back = f != null ? Color.FromArgb(210, 120, 20) : Color.FromArgb(70, 80, 100);
            if (btnUpdate.Text != text) btnUpdate.Text = text;
            if (btnUpdate.BackColor != back) btnUpdate.BackColor = back;
            btnUpdate.Enabled = !updating;
        }

        /// <summary>Bouton « Mise à jour » : recherche, demande, installe puis relance.</summary>
        void UpdateClicked()
        {
            if (updating) return;
            updating = true;
            ShowUpdate();
            Thread t = new Thread(delegate()
            {
                Updater.Found f = null;
                string error = null;
                try { f = Updater.Look(Version); }
                catch (Exception e) { error = e.Message; }
                try { BeginInvoke((MethodInvoker)delegate { Offer(f, error); }); } catch { }
            }) { IsBackground = true };
            t.Start();
        }

        void Offer(Updater.Found f, string error)
        {
            if (error != null) { UpdateEnded(error, MessageBoxIcon.Warning); return; }
            found = f;
            if (f == null) { UpdateEnded(L.T("ScreenLink est à jour (version " + Version + ").", "ScreenLink is up to date (version " + Version + ")."), MessageBoxIcon.Information); return; }
            string q = L.T("La version " + f.Version + " est disponible (vous avez la " + Version + ").\n\nL'installer maintenant ? ScreenLink redémarre tout seul.",
                           "Version " + f.Version + " is available (you have " + Version + ").\n\nInstall it now? ScreenLink restarts by itself.")
                     + (link != null || Server.Current != null ? L.T("\nLa connexion en cours sera coupée quelques secondes.", "\nThe current connection will drop for a few seconds.") : "")
                     + L.T("\n\nSur le téléphone, l'application a son propre bouton « Mise à jour ».", "\n\nThe phone application has its own “Update” button.");
            if (MessageBox.Show(this, q, "ScreenLink", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { updating = false; ShowUpdate(); return; }
            Thread t = new Thread(delegate()
            {
                string failed = null;
                try { Updater.Install(f, Version, Application.ExecutablePath); }
                catch (Exception e) { failed = e.Message; Log.W("Mise à jour : " + e); }
                try { BeginInvoke((MethodInvoker)delegate { if (failed == null) Relaunch(); else UpdateEnded(failed, MessageBoxIcon.Warning); }); } catch { }
            }) { IsBackground = true };
            t.Start();
        }

        void UpdateEnded(string message, MessageBoxIcon icon)
        {
            updating = false;
            ShowUpdate();
            MessageBox.Show(this, message, "ScreenLink", MessageBoxButtons.OK, icon);
        }

        /// <summary>Ouvre la version installée, qui attend la fermeture de celle-ci, puis quitte.</summary>
        void Relaunch()
        {
            List<string> a = Environment.GetCommandLineArgs().Skip(1).Where(x => x != "/restart" && x != "/tray" && x != "/connect").ToList();
            a.Add("/restart");
            if (link != null) a.Add("/connect");
            if (!Visible) a.Add("/tray");
            SaveSettings();
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", a.Select(x => "\"" + x + "\"").ToArray())) { UseShellExecute = false });
            }
            catch (Exception e)
            {
                Log.W("Relance : " + e.Message);
                UpdateEnded(L.T("La nouvelle version est installée : fermez puis rouvrez ScreenLink.", "The new version is installed: close and reopen ScreenLink."), MessageBoxIcon.Information);
                return;
            }
            Server.Renew();                       // sans « au revoir » : le téléphone se reconnecte à la nouvelle
            BeginInvoke((MethodInvoker)Quit);
        }

        // ------------------------------------------------------------------ accès depuis le téléphone

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
                BeginInvoke((MethodInvoker)UpdateServerUi);
            }
            base.SetVisibleCore(value);
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            SaveSettings();
            if (!quitting && e.CloseReason == CloseReason.UserClosing && st.Tray && Server.Running)
            {
                e.Cancel = true;
                Disconnect();
                wantLink = false;
                Hide();
                if (!trayHintShown)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(4000, "ScreenLink", L.T("ScreenLink reste actif ici pour le téléphone. Clic droit sur l'icône pour quitter.",
                                                           "ScreenLink stays here for the phone. Right-click the icon to quit."), ToolTipIcon.Info);
                }
                return;
            }
            Disconnect();
            Server.Stop();
            tray.Visible = false;
            tray.Dispose();
            if (!quitting) { quitting = true; Application.ExitThread(); }
        }

        public void Quit()
        {
            if (quitting) return;
            quitting = true;
            SaveSettings();
            Disconnect();
            Server.Stop();
            tray.Visible = false;
            tray.Dispose();
            Application.ExitThread();
        }

        public void ShowFromTray()
        {
            if (quitting) return;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            UpdateServerUi();
        }

        void OpenServerForm()
        {
            if (serverForm != null && !serverForm.IsDisposed) { serverForm.Activate(); return; }
            serverForm = new ServerForm(st, Server, UpdateServerUi, RestartElevated);
            serverForm.ShowDialog(this);
            serverForm.Dispose();
            serverForm = null;
            UpdateServerUi();
        }

        void RestartElevated()
        {
            try
            {
                SaveSettings();
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "/restart");
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);                   // la nouvelle instance attend que celle-ci se ferme
                Server.Renew();                       // sans « au revoir » : le téléphone se reconnecte à la nouvelle
                if (serverForm != null) serverForm.Close();
                BeginInvoke((MethodInvoker)Quit);
            }
            catch (System.ComponentModel.Win32Exception) { }          // demande refusée
        }

        void UpdateServerUi()
        {
            if (btnServer == null || tray == null || quitting) return;
            PcSession s = Server.Current;
            string who = s == null ? "" : (s.Name.Length > 0 ? s.Name : s.Address);
            string state;
            Color color;
            if (!Server.Running) { state = st.ServerOn ? L.T("erreur", "error") : L.T("désactivé", "off"); color = st.ServerOn ? Color.FromArgb(200, 30, 30) : Color.FromArgb(70, 80, 100); }
            else if (s != null) { state = L.T("commandé par ", "controlled by ") + who; color = Color.FromArgb(30, 130, 60); }
            else { state = L.T("activé, en attente", "on, waiting"); color = Color.FromArgb(30, 90, 170); }
            btnServer.Text = "📱 " + L.T("Commander ce PC depuis le téléphone", "Control this PC from the phone") + " — " + state;
            btnServer.BackColor = color;
            tray.Visible = Server.Running || !Visible;
            string tip = "ScreenLink — " + state;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            if (who != lastClient && (s == null || s.Name.Length > 0))       // on attend le nom du téléphone
            {
                if (tray.Visible)
                    tray.ShowBalloonTip(3000, "ScreenLink", who.Length > 0 ? L.T("Ce PC est commandé par ", "This PC is controlled by ") + who
                                                                          : L.T("Le téléphone est déconnecté", "The phone disconnected"), ToolTipIcon.Info);
                lastClient = who;
            }
        }

        // ------------------------------------------------------------------ interface
        Label Lab(string t) { Label l = new Label(); l.Text = t; l.AutoSize = true; l.Margin = new Padding(8, 8, 2, 0); l.ForeColor = Color.FromArgb(200, 210, 230); return l; }

        ComboBox Combo(int w, params string[] items)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList; c.Width = w; c.Margin = new Padding(2, 4, 2, 0);
            c.Items.AddRange(items);
            return c;
        }

        Button Btn(string t, int w, EventHandler h)
        {
            Button b = new Button();
            b.Text = t; b.Width = w; b.Height = 26; b.Margin = new Padding(2, 3, 2, 0);
            b.FlatStyle = FlatStyle.System; b.TabStop = false;
            b.Click += delegate(object s, EventArgs e) { h(s, e); view.Focus(); };
            return b;
        }

        void BuildTop()
        {
            FlowLayoutPanel r1 = new FlowLayoutPanel(), r2 = new FlowLayoutPanel(), r3 = new FlowLayoutPanel();
            foreach (FlowLayoutPanel r in new FlowLayoutPanel[] { r1, r2, r3 })
            { r.Dock = DockStyle.Top; r.AutoSize = true; r.WrapContents = true; r.AutoSizeMode = AutoSizeMode.GrowAndShrink; r.Padding = new Padding(2, 0, 2, 2); }

            cbMode = Combo(70, "Wi-Fi", "USB");
            cbMode.SelectedIndex = st.Mode == "usb" ? 1 : 0;
            cbMode.SelectedIndexChanged += delegate { tbHost.Enabled = cbMode.SelectedIndex == 0; };
            tbHost = new TextBox { Width = 110, Text = st.Host, Margin = new Padding(2, 4, 2, 0) };
            tbHost.Enabled = cbMode.SelectedIndex == 0;
            tbPin = new TextBox { Width = 60, Text = st.Pin, MaxLength = 6, Margin = new Padding(2, 4, 2, 0) };
            btnConnect = Btn(L.T("Connecter", "Connect"), 90, delegate { ToggleConnect(); });
            btnConnect.FlatStyle = FlatStyle.Flat; btnConnect.FlatAppearance.BorderSize = 0; btnConnect.ForeColor = Color.White;
            btnConnect.Font = new Font(btnConnect.Font, FontStyle.Bold);
            chkAuto = new CheckBox { Text = "Auto", Checked = st.Auto, AutoSize = true, Margin = new Padding(4, 6, 2, 0) };
            new ToolTip().SetToolTip(chkAuto, L.T("Reconnexion automatique toutes les 15 secondes si la connexion est perdue", "Automatic reconnection every 15 seconds if the connection is lost"));
            chkAuto.CheckedChanged += delegate { SaveSettings(); retryIn = RETRY_S; };
            retryTimer.Interval = 1000; retryTimer.Tick += delegate { RetryTick(); }; retryTimer.Start();
            UpdateConnectUi();
            r1.Controls.AddRange(new Control[] { Lab(L.T("Liaison", "Link")), cbMode, Lab("IP"), tbHost, Lab(L.T("Code", "Code")), tbPin, btnConnect, chkAuto });

            cbSize = Combo(78, "1280", "1600", "1920", "2400", L.T("Originale", "Native"));
            int[] sizes = { 1280, 1600, 1920, 2400, 4096 };
            cbSize.SelectedIndex = Math.Max(0, Array.IndexOf(sizes, st.MaxSize));
            if (Array.IndexOf(sizes, st.MaxSize) < 0) cbSize.SelectedIndex = 2;
            cbFps = Combo(50, "24", "30", "60");
            cbFps.SelectedIndex = st.Fps >= 60 ? 2 : st.Fps >= 30 ? 1 : 0;
            cbRate = Combo(64, "2", "4", "8", "12", "20", "30");
            int[] rates = { 2000, 4000, 8000, 12000, 20000, 30000 };
            cbRate.SelectedIndex = Math.Max(0, Array.IndexOf(rates, st.Kbps)); if (Array.IndexOf(rates, st.Kbps) < 0) cbRate.SelectedIndex = 2;
            chkAudio = new CheckBox { Text = L.T("Son", "Audio"), Checked = st.Audio, AutoSize = true, Margin = new Padding(8, 6, 2, 0) };
            chkMute = new CheckBox { Text = L.T("Muet", "Mute"), AutoSize = true, Margin = new Padding(4, 6, 2, 0) };
            chkMute.CheckedChanged += delegate { if (aout != null) aout.Muted = chkMute.Checked; };
            chkMuteTel = new CheckBox { Text = "Mute tel", Checked = st.MuteTel, AutoSize = true, Margin = new Padding(4, 6, 2, 0) };
            chkNoNotif = new CheckBox { Text = L.T("Pas de notif", "No notif"), Checked = st.NoNotif, AutoSize = true, Margin = new Padding(4, 6, 2, 0) };
            chkNoSleep = new CheckBox { Text = L.T("Pas de veille", "No sleep"), Checked = st.NoSleep, AutoSize = true, Margin = new Padding(4, 6, 2, 0) };
            new ToolTip().SetToolTip(chkNoSleep, L.T("L'écran du téléphone reste allumé tant que le PC est connecté", "The phone screen stays on while the PC is connected"));
            cbDev = Combo(170);
            cbDev.Items.Add(L.T("Sortie son par défaut", "Default audio output"));
            foreach (string d in AudioOut.Devices()) cbDev.Items.Add(d);
            cbDev.SelectedIndex = (st.AudioDev >= 0 && st.AudioDev + 1 < cbDev.Items.Count) ? st.AudioDev + 1 : 0;
            chkFinger = new CheckBox { Text = L.T("Montrer le doigt", "Show finger"), Checked = st.ShowFinger, AutoSize = true, Margin = new Padding(8, 6, 2, 0) };
            chkFinger.CheckedChanged += delegate { view.ShowFinger = chkFinger.Checked; };
            view.ShowFinger = st.ShowFinger;
            r2.Controls.AddRange(new Control[] { Lab(L.T("Taille max", "Max size")), cbSize, Lab("fps"), cbFps, Lab("Mbit/s"), cbRate, chkAudio, chkMute, chkMuteTel, chkNoNotif, chkNoSleep, cbDev, chkFinger });
            EventHandler apply = delegate { ApplySettings(); };
            cbSize.SelectedIndexChanged += apply; cbFps.SelectedIndexChanged += apply; cbRate.SelectedIndexChanged += apply; chkAudio.CheckedChanged += apply; chkMuteTel.CheckedChanged += apply; chkNoNotif.CheckedChanged += apply; chkNoSleep.CheckedChanged += apply;

            r3.Controls.AddRange(new Control[] {
                Btn("◀ " + L.T("Retour", "Back"), 80, delegate { K(Link.KEY_BACK); }),
                Btn("● " + L.T("Accueil", "Home"), 80, delegate { K(Link.KEY_HOME); }),
                Btn("■ " + L.T("Récents", "Recents"), 80, delegate { K(Link.KEY_RECENTS); }),
                Btn(L.T("Notifs", "Notifs"), 58, delegate { K(Link.KEY_NOTIF); }),
                Btn(L.T("Réglages", "Quick"), 64, delegate { K(Link.KEY_QUICK); }),
                Btn("Vol +", 50, delegate { K(Link.KEY_VOLUP); }),
                Btn("Vol −", 50, delegate { K(Link.KEY_VOLDOWN); }),
                Btn(L.T("Réveil", "Wake"), 60, delegate { K(Link.KEY_WAKE); }),
                Btn(L.T("Verrou", "Lock"), 60, delegate { K(Link.KEY_LOCK); }),
                Btn("PNG", 44, delegate { SavePng(); }),
                Btn(L.T("Barre : F10", "Bars: F10"), 88, delegate { ToggleBars(); })
            });
            btnUpdate = Btn("", 112, delegate { UpdateClicked(); });
            btnUpdate.FlatStyle = FlatStyle.Flat; btnUpdate.FlatAppearance.BorderSize = 0; btnUpdate.ForeColor = Color.White;
            btnUpdate.UseVisualStyleBackColor = false;
            r3.Controls.Add(btnUpdate);
            ShowUpdate();
            FlowLayoutPanel r0 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(2, 2, 2, 0) };
            btnServer = Btn("", 420, delegate { OpenServerForm(); });
            btnServer.FlatStyle = FlatStyle.Flat; btnServer.FlatAppearance.BorderSize = 0; btnServer.ForeColor = Color.White;
            btnServer.UseVisualStyleBackColor = false;
            r0.Controls.Add(btnServer);
            top.Dock = DockStyle.Top; top.AutoSize = true; top.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            top.Controls.Add(r3); top.Controls.Add(r2); top.Controls.Add(r1); top.Controls.Add(r0);
        }

        void K(int k) { if (link != null) link.Key(k); }

        void ToggleBars()
        {
            bool show = barsHidden;
            barsHidden = !show;
            int vh = Math.Max(200, ClientSize.Height - Chrome());
            top.Visible = show; strip.Visible = show;
            if (!show) Text = Title;
            else FixRows();
            PerformLayout();
            FitWindow(vh, false);
            SaveSettings();
            UpdateCover();
            if (show) SetStatus(lbl.Text);
        }

        void ToggleConnect()
        {
            if (link != null || connecting) { wantLink = false; Disconnect(); }
            else { wantLink = true; Connect(); }
        }

        /// <summary>Clic droit sur l'écran du téléphone.</summary>
        void ShowViewMenu(Point at)
        {
            if (viewMenu != null) viewMenu.Dispose();
            viewMenu = new ContextMenuStrip();
            ToolStripMenuItem bars = new ToolStripMenuItem(barsHidden ? L.T("Afficher les commandes", "Show the controls")
                                                                      : L.T("Masquer les commandes", "Hide the controls"), null, delegate { ToggleBars(); });
            bars.ShortcutKeyDisplayString = "F10";
            viewMenu.Items.Add(bars);
            viewMenu.Items.Add(link != null ? L.T("Déconnecter", "Disconnect") : connecting ? L.T("Annuler la connexion", "Cancel connecting")
                                            : L.T("Connecter", "Connect"), null, delegate { ToggleConnect(); });
            Updater.Found f = found;
            viewMenu.Items.Add(f != null ? L.T("Installer la version " + f.Version + "…", "Install version " + f.Version + "…") : L.T("Rechercher une mise à jour", "Check for updates"),
                               null, delegate { UpdateClicked(); }).Enabled = !updating;
            viewMenu.Items.Add(new ToolStripSeparator());
            MenuKey("◀ " + L.T("Retour", "Back"), Link.KEY_BACK);
            MenuKey("● " + L.T("Accueil", "Home"), Link.KEY_HOME);
            MenuKey("■ " + L.T("Applications récentes", "Recent apps"), Link.KEY_RECENTS);
            MenuKey(L.T("Réveiller le téléphone", "Wake the phone"), Link.KEY_WAKE);
            viewMenu.Show(view, at);
        }

        void MenuKey(string text, int k)
        {
            ToolStripItem i = viewMenu.Items.Add(text, null, delegate { K(k); });
            i.Enabled = link != null;
        }

        /// <summary>Jamais la dernière image quand la liaison est coupée : un écran neutre la remplace, et annonce la veille.</summary>
        void UpdateCover()
        {
            if (InvokeRequired) { try { BeginInvoke((MethodInvoker)delegate { UpdateCover(); }); } catch { } return; }
            string title = null, hint = "";
            if (link == null)
            {
                title = lost ? L.T("Liaison interrompue", "Connection lost") : L.T("Absence de liaison", "No connection");
                if (lbl.Text != L.T("Non connecté", "Not connected")) hint = lbl.Text ?? "";
            }
            else if (stale)
            {
                title = L.T("Liaison interrompue", "Connection lost");
                hint = L.T("Le téléphone ne répond plus (Wi-Fi ?)", "The phone is no longer answering (Wi-Fi?)");
            }
            else if (asleep)
            {
                title = L.T("Téléphone en veille", "Phone asleep");
                hint = L.T("Cliquez pour le réveiller", "Click to wake it");
            }
            if (barsHidden && title != null) hint += (hint.Length > 0 ? "\n\n" : "") + L.T("Clic droit : menu", "Right-click: menu");
            view.Asleep = link != null && !stale && asleep;
            view.SetCover(title, hint);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F10) { ToggleBars(); e.Handled = true; e.SuppressKeyPress = true; return; }
            if (view.Focused && link != null)
            {
                if (e.KeyCode == Keys.Back) { link.Key(Link.KEY_BACKSPACE); e.Handled = true; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter) { link.Key(Link.KEY_ENTER); e.Handled = true; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { link.Key(Link.KEY_BACK); e.Handled = true; e.SuppressKeyPress = true; }
                else if (e.Control && e.KeyCode == Keys.V && Clipboard.ContainsText()) { link.Text(Clipboard.GetText()); e.Handled = true; e.SuppressKeyPress = true; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (view.Focused && link != null && e.KeyChar >= ' ') { link.Text(e.KeyChar.ToString()); e.Handled = true; }
            base.OnKeyPress(e);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>Les rangées de boutons (AutoSize + ancrées en haut) ne recalculent pas leur hauteur quand la largeur change : on la fixe.</summary>
        void FixRows()
        {
            int cw = ClientSize.Width;
            if (cw <= 0) return;
            int total = 0;
            foreach (Control c in top.Controls)
            {
                int h = c.GetPreferredSize(new Size(cw, 0)).Height;
                if (c.AutoSize) c.AutoSize = false;
                if (c.Height != h) c.Height = h;
                total += h;
            }
            // le panneau lui-même ne suit pas toujours : sans cela la dernière rangée passe sous l'image
            if (top.AutoSize) top.AutoSize = false;
            if (top.Height != total) top.Height = total;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (top.Controls.Count > 0) FixRows();
        }

        int Chrome() { return (top.Visible ? top.Height : 0) + (strip.Visible ? strip.Height : 0); }

        /// <summary>Hauteur des barres pour une largeur donnée (les boutons passent à la ligne quand la fenêtre est étroite).</summary>
        int ChromeFor(int cw)
        {
            int h = 0;
            if (top.Visible) foreach (Control c in top.Controls) h += c.GetPreferredSize(new Size(cw, 0)).Height;
            if (strip.Visible) h += strip.Height;
            return h;
        }

        /// <summary>Pendant qu'on tire sur un bord de la fenêtre, garde les proportions du téléphone.</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x214 && curW > 0 && curH > 0 && WindowState == FormWindowState.Normal)
            {
                RECT r = (RECT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(RECT));
                int nonW = Width - ClientSize.Width, nonH0 = Height - ClientSize.Height, nonH = nonH0 + Chrome();
                double ratio = curW / (double)curH;
                int edge = m.WParam.ToInt32();
                int cw = r.Right - r.Left - nonW, ch = r.Bottom - r.Top - nonH;
                if (edge == 3 || edge == 6) r.Right = r.Left + (int)Math.Round(ch * ratio) + nonW;
                else
                {
                    int nh = (int)Math.Round(cw / ratio) + nonH0 + ChromeFor(cw);
                    if (edge == 4 || edge == 5) r.Top = r.Bottom - nh; else r.Bottom = r.Top + nh;
                }
                System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
            }
            base.WndProc(ref m);
        }

        /// <summary>Dimensionne la fenêtre aux proportions du téléphone, sans dépasser 90 % de l'écran.</summary>
        void FitWindow(int wantVideoH, bool center)
        {
            if (curW <= 0 || curH <= 0 || WindowState != FormWindowState.Normal) return;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int nonW = Width - ClientSize.Width, nonH = Height - ClientSize.Height;
            double ratio = curW / (double)curH;
            int minCW = Math.Max(1, MinimumSize.Width - nonW);
            int maxCW = Math.Max(minCW, (int)(wa.Width * 0.9) - nonW);
            // la hauteur des barres dépend de la largeur (les boutons passent à la ligne) : on itère
            int vh = Math.Max(200, wantVideoH), vw = vh, chrome = 0;
            for (int it = 0; it < 4; it++)
            {
                vw = (int)Math.Round(vh * ratio);
                if (vw > maxCW) vw = maxCW;
                if (vw < minCW) vw = minCW;
                chrome = ChromeFor(vw);
                int maxVH = (int)(wa.Height * 0.9) - nonH - chrome;
                int nh = Math.Min((int)Math.Round(vw / ratio), maxVH);
                if (nh < 200) nh = 200;
                if (nh == vh) break;
                vh = nh;
            }
            ClientSize = new Size(vw, vh + chrome);
            PerformLayout();
            top.PerformLayout();
            int real = Chrome();
            if (real != chrome) { ClientSize = new Size(vw, vh + real); PerformLayout(); }
            int x = center ? wa.Left + (wa.Width - Width) / 2 : Left, y = center ? wa.Top + (wa.Height - Height) / 2 : Top;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
            Location = new Point(x, y);
            Invalidate(true);
        }

        void KeepAspect() { FitWindow(Math.Max(200, ClientSize.Height - Chrome()), false); }
        void FitFirst()
        {
            if (!restoredGeom) { FitWindow(curH, true); return; }
            // taille et position mémorisées : on ne les change que si les proportions ne correspondent plus au téléphone
            double want = curW / (double)curH, have = ClientSize.Width / (double)Math.Max(1, ClientSize.Height - Chrome());
            if (Math.Abs(have / want - 1) > 0.03) KeepAspect();
        }

        void SavePng()
        {
            Bitmap b = view.Snapshot();
            if (b == null) return;
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            string f = Path.Combine(dir, "ScreenLink-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
            b.Save(f, ImageFormat.Png); b.Dispose();
            SetStatus(L.T("Image enregistrée : ", "Saved: ") + f);
        }

        // ------------------------------------------------------------------ état
        void SetStatus(string s)
        {
            if (InvokeRequired) { try { BeginInvoke((MethodInvoker)delegate { SetStatus(s); }); } catch { } return; }
            lbl.Text = s;
            if (link == null) UpdateCover();
            if (!top.Visible) return;
            Text = Title + " — " + s;
        }

        void SaveSettings()
        {
            st.Mode = cbMode.SelectedIndex == 1 ? "usb" : "wifi";
            st.Host = tbHost.Text.Trim(); st.Pin = tbPin.Text.Trim();
            int[] sizes = { 1280, 1600, 1920, 2400, 4096 };
            st.MaxSize = sizes[cbSize.SelectedIndex];
            st.Fps = new int[] { 24, 30, 60 }[cbFps.SelectedIndex];
            st.Kbps = new int[] { 2000, 4000, 8000, 12000, 20000, 30000 }[cbRate.SelectedIndex];
            st.Audio = chkAudio.Checked; st.ShowFinger = chkFinger.Checked; st.MuteTel = chkMuteTel.Checked; st.NoNotif = chkNoNotif.Checked; if (chkAuto != null) st.Auto = chkAuto.Checked;
            st.NoSleep = chkNoSleep.Checked; st.BarsHidden = barsHidden;
            st.AudioDev = cbDev.SelectedIndex - 1;
            if (WindowState == FormWindowState.Normal && !loading && shownOnce) { st.X = Left; st.Y = Top; st.W = Width; st.H = Height; }
            st.Save();
        }

        void ApplySettings()
        {
            if (loading) return;
            SaveSettings();
            if (link != null) link.SendSettings(st);
        }

        // ------------------------------------------------------------------ connexion
        void Connect()
        {
            SaveSettings();
            if (st.Pin.Length < 6) { wantLink = false; MessageBox.Show(this, L.T("Saisissez le code à 6 chiffres affiché sur le téléphone.", "Enter the 6-digit code shown on the phone."), "ScreenLink"); return; }
            bool usb = st.Mode == "usb";
            if (!usb && st.Host.Length == 0) { wantLink = false; MessageBox.Show(this, L.T("Saisissez l'adresse IP affichée sur le téléphone.", "Enter the IP address shown on the phone."), "ScreenLink"); return; }
            connecting = true;
            UpdateConnectUi();
            Thread t = new Thread(delegate() { ConnectWork(usb); }) { IsBackground = true };
            t.Start();
        }

        void ConnectWork(bool usb)
        {
            string host = st.Host;
            int port = st.Port;
            string err = null;
            try
            {
                if (usb)
                {
                    string adb = Adb.Find(st.AdbPath);
                    if (adb == null) { Fail(L.T("adb.exe introuvable : placez-le à côté de ScreenLinkPC.exe ou dans le PATH.", "adb.exe not found: put it next to ScreenLinkPC.exe or in PATH.")); return; }
                    SetStatus(L.T("Recherche du téléphone USB…", "Looking for the USB phone…"));
                    string dv = Adb.Run(adb, "devices", 15000);
                    string serial = null;
                    foreach (string line in dv.Split('\n'))
                    {
                        string[] p = line.Trim().Split('\t');
                        if (p.Length == 2 && p[1] == "device") { serial = p[0]; break; }
                        if (p.Length == 2 && p[1] == "unauthorized") { Fail(L.T("Acceptez le débogage USB sur le téléphone, puis recommencez.", "Accept USB debugging on the phone, then try again.")); return; }
                    }
                    if (serial == null) { Fail(L.T("Aucun téléphone USB trouvé (débogage USB activé ?).", "No USB phone found (USB debugging enabled?).")); return; }
                    string s = "-s " + serial + " ";
                    Adb.Run(adb, s + "forward tcp:" + port + " tcp:" + port, 15000);
                    host = "127.0.0.1";
                    Link probe = new Link();
                    err = probe.Connect(host, port, st.Pin, st);
                    if (err == null) { Attach(probe); return; }
                    if (err == L.T("Code incorrect", "Wrong code")) { Fail(err); return; }
                    // le partage n'est pas démarré : on lance l'application sur le téléphone
                    SetStatus(L.T("Démarrage sur le téléphone — acceptez la capture d'écran…", "Starting on the phone — accept the screen capture…"));
                    Adb.Run(adb, s + "shell am start -n fr.f5pbg.screenlink/.MainActivity --ez start true", 15000);
                    DateTime end = DateTime.Now.AddSeconds(60);
                    while (connecting && DateTime.Now < end)
                    {
                        Thread.Sleep(1200);
                        Adb.Run(adb, s + "forward tcp:" + port + " tcp:" + port, 15000);
                        Link l2 = new Link();
                        err = l2.Connect(host, port, st.Pin, st);
                        if (err == null) { Attach(l2); return; }
                        if (err == L.T("Code incorrect", "Wrong code")) { Fail(err); return; }
                    }
                    if (connecting) Fail(L.T("Le téléphone n'a pas démarré le partage.", "The phone did not start sharing."));
                    return;
                }
                SetStatus(L.T("Connexion à ", "Connecting to ") + host + "…");
                Link l = new Link();
                err = l.Connect(host, port, st.Pin, st);
                if (err == null) Attach(l); else Fail(err);
            }
            catch (Exception e) { Fail(e.Message); }
        }

        void Fail(string msg)
        {
            connecting = false;
            lastFail = msg;
            retryIn = RETRY_S;
            // un code faux n'est jamais réessayé tout seul (le téléphone bloque après 5 erreurs)
            if (msg == L.T("Code incorrect", "Wrong code")) wantLink = false;
            SetStatus(msg);
            UpdateConnectUi();
        }

        /// <summary>Bouton Connecter : rouge tant qu'il n'y a pas de connexion, orange pendant l'essai, vert une fois connecté.</summary>
        void UpdateConnectUi()
        {
            if (btnConnect == null) return;
            if (InvokeRequired) { try { BeginInvoke((MethodInvoker)delegate { UpdateConnectUi(); }); } catch { } return; }
            if (link != null) { btnConnect.Text = L.T("Déconnecter", "Disconnect"); btnConnect.BackColor = Color.FromArgb(30, 130, 60); }
            else if (connecting) { btnConnect.Text = L.T("Annuler", "Cancel"); btnConnect.BackColor = Color.FromArgb(210, 120, 20); }
            else { btnConnect.Text = L.T("Connecter", "Connect"); btnConnect.BackColor = Color.FromArgb(200, 30, 30); }
        }

        /// <summary>Toutes les secondes : si la connexion est perdue et que « Auto » est cochée, nouvel essai toutes les 15 s.</summary>
        void RetryTick()
        {
            if (--untilCheck <= 0) CheckQuietly();
            ShowUpdate();
            Link l = link;
            bool quiet = l != null && knowsAwake && l.SilenceMs > 4500;
            if (quiet != stale) { stale = quiet; UpdateCover(); }
            if (!chkAuto.Checked || !wantLink || link != null || connecting) { retryIn = RETRY_S; return; }
            if (--retryIn <= 0) { retryIn = RETRY_S; Connect(); return; }
            SetStatus((lastFail.Length > 0 ? lastFail + " — " : "") + L.T("reconnexion auto dans ", "auto reconnect in ") + retryIn + " s");
        }

        void Attach(Link l)
        {
            if (!connecting) { l.Close(null); return; }
            l.VideoConfig = OnVideoConfig;
            l.VideoFrame = OnVideoFrame;
            l.AudioConfig = OnAudioConfig;
            l.Audio = delegate(byte[] pcm) { AudioOut a = aout; if (a != null) a.Push(pcm); };
            l.Info = OnInfo;
            l.Closed = delegate(string why)
            {
                try { BeginInvoke((MethodInvoker)delegate { if (link == l) { Disconnect(); lost = true; lastFail = why ?? L.T("Connexion perdue", "Connection lost"); SetStatus(lastFail); } }); } catch { }
            };
            StartDecoder();
            lost = stale = asleep = knowsAwake = false;
            link = l;
            l.Start();
            connecting = false;
            UpdateCover();
            UpdateConnectUi();
            try { BeginInvoke((MethodInvoker)delegate { view.Focus(); }); } catch { }
            SetStatus(L.T("Connecté — en attente de l'image…", "Connected — waiting for video…"));
        }

        void Disconnect()
        {
            connecting = false;
            Link l = link;
            link = null;
            if (l != null) l.Close(null);
            StopDecoder();
            view.Clear();
            lost = stale = asleep = knowsAwake = false;
            if (aout != null) { aout.Dispose(); aout = null; }
            UpdateConnectUi();
            retryIn = RETRY_S;
            SetStatus(L.T("Non connecté", "Not connected"));
        }

        void OnInfo(string t)
        {
            foreach (string line in t.Split('\n'))
            {
                int i = line.IndexOf('=');
                if (i < 0) continue;
                string k = line.Substring(0, i), v = line.Substring(i + 1).Trim();
                if (k == "name") phoneName = v;
                else if (k == "input") inputOk = v == "1";
                else if (k == "dnd") dndOk = v == "1";
                else if (k == "error") SetStatus(L.T("Erreur côté téléphone : ", "Phone error: ") + v);
                else if (k == "awake")
                {
                    bool off = v == "0";
                    if (asleep && !off) { Link l = link; if (l != null) l.RequestKeyFrame(); }
                    asleep = off;
                    knowsAwake = true;
                    UpdateCover();
                }
            }
            if (t.StartsWith("awake=") && t.IndexOf('\n') == t.Length - 1) return;      // simple réponse à un ping
            if (!inputOk) extra = L.T("  ⚠ commande non activée sur le téléphone", "  ⚠ control not enabled on the phone"); else extra = "";
            if (!dndOk) extra += L.T("  ⚠ « Ne pas déranger » non autorisé sur le téléphone", "  ⚠ “Do not disturb” not allowed on the phone");
            ShowRunning();
        }

        void ShowRunning()
        {
            SetStatus(phoneName + "  " + curW + "×" + curH + "  " + fpsShown + " fps" + extra);
        }

        sealed class Job { public int W, H, Off, Len; public byte[] D; public bool Key, Config; }
        readonly Queue<Job> jobs = new Queue<Job>();
        readonly AutoResetEvent jobEv = new AutoResetEvent(false);
        Thread decThread;
        volatile bool decStop;
        bool needKey;

        void StartDecoder()
        {
            StopDecoder();
            lock (jobs) { jobs.Clear(); needKey = false; }
            decStop = false;
            decThread = new Thread(DecodeLoop) { IsBackground = true, Name = "SL-decode" };
            decThread.Start();
        }

        void StopDecoder()
        {
            decStop = true;
            jobEv.Set();
            Thread t = decThread;
            decThread = null;
            if (t != null && t != Thread.CurrentThread) t.Join(1500);
        }

        void DecodeLoop()
        {
            MfDecoder d = null;
            while (!decStop)
            {
                jobEv.WaitOne(200);
                while (!decStop)
                {
                    Job j;
                    lock (jobs) { if (jobs.Count == 0) break; j = jobs.Dequeue(); }
                    try
                    {
                        if (j.Config)
                        {
                            if (d != null) d.Dispose();
                            d = null;
                            d = new MfDecoder(j.W, j.H);
                            d.Frame = delegate(IntPtr p, int stride, int fw, int fh) { view.Present(p, stride, fw, fh); frames++; };
                            view.Reset(j.W, j.H);
                            d.Decode(j.D, 0, j.D.Length);
                        }
                        else if (d != null) d.Decode(j.D, j.Off, j.Len);
                    }
                    catch (Exception e) { Log.W("Decodeur : " + e); SetStatus(L.T("Décodeur H.264 : ", "H.264 decoder: ") + e.Message); if (d != null) { try { d.Dispose(); } catch { } d = null; } }
                    long now = Stopwatch.GetTimestamp();
                    if (now - fpsT >= Stopwatch.Frequency) { fpsShown = frames; frames = 0; fpsT = now; ShowRunning(); }
                }
            }
            if (d != null) d.Dispose();
        }

        void OnVideoConfig(int w, int h, byte[] csd)
        {
            lock (jobs)
            {
                jobs.Clear();
                jobs.Enqueue(new Job { Config = true, W = w, H = h, D = csd });
                needKey = false;
            }
            jobEv.Set();
            bool first = curW == 0;
            curW = w; curH = h;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (first) FitFirst(); else KeepAspect();
                    Invalidate();
                    // la mise en page des barres (boutons à la ligne) ne se termine qu'après le redimensionnement : on ajuste une 2e fois
                    System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer { Interval = 250 };
                    tm.Tick += delegate { tm.Stop(); tm.Dispose(); if (first) FitFirst(); else KeepAspect(); };
                    tm.Start();
                });
            }
            catch { }
        }

        /// <summary>Thread de réception : ne fait que mettre l'image en file (le son n'est jamais retardé par le décodage).</summary>
        void OnVideoFrame(byte[] d, int off, int len, bool key)
        {
            bool askKey = false;
            lock (jobs)
            {
                if (jobs.Count > 6)
                {
                    Queue<Job> keep = new Queue<Job>();
                    foreach (Job x in jobs) if (x.Config) keep.Enqueue(x);
                    jobs.Clear();
                    foreach (Job x in keep) jobs.Enqueue(x);
                    needKey = true; askKey = true;
                }
                if (needKey && !key) return;
                if (key) needKey = false;
                jobs.Enqueue(new Job { D = d, Off = off, Len = len, Key = key });
            }
            jobEv.Set();
            if (askKey) { Link l = link; if (l != null) l.RequestKeyFrame(); }
        }

        void OnAudioConfig(int rate, int ch)
        {
            if (aout != null) { aout.Dispose(); aout = null; }
            try
            {
                aout = new AudioOut(rate, ch, cbDev.SelectedIndex - 1);
                aout.Muted = chkMute.Checked;
            }
            catch (Exception e) { Log.W("Audio : " + e); SetStatus(L.T("Sortie son : ", "Audio output: ") + e.Message); }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // une seule instance par emplacement de l'exe (deux copies à part restent possibles)
            string key = "ScreenLinkPC-" + Application.ExecutablePath.ToLowerInvariant().GetHashCode().ToString("X8");
            // droits complets pour l'utilisateur : sans eux, une copie lancée normalement plante
            // en ouvrant les objets créés par la copie relancée en administrateur
            // (et pour les administrateurs : la demande d'autorisation peut être validée avec un autre compte)
            SecurityIdentifier me = WindowsIdentity.GetCurrent().User;
            SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            MutexSecurity oneRights = new MutexSecurity();
            EventWaitHandleSecurity showRights = new EventWaitHandleSecurity();
            foreach (SecurityIdentifier who in new SecurityIdentifier[] { me, admins })
            {
                oneRights.AddAccessRule(new MutexAccessRule(who, MutexRights.FullControl, AccessControlType.Allow));
                showRights.AddAccessRule(new EventWaitHandleAccessRule(who, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            }
            bool created, showNew;
            Mutex one;
            EventWaitHandle show;
            try
            {
                one = new Mutex(true, key, out created, oneRights);
                if (!created && Array.IndexOf(args, "/restart") >= 0)
                {
                    try { created = one.WaitOne(8000); } catch (AbandonedMutexException) { created = true; }
                }
                show = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-show", out showNew, showRights);
            }
            catch (UnauthorizedAccessException)
            {
                MessageBox.Show(L.T("ScreenLink est déjà ouvert avec un autre compte Windows.",
                                    "ScreenLink is already open under another Windows account."), "ScreenLink");
                return;
            }
            if (!created) { show.Set(); return; }          // déjà ouverte : on la montre

            int depot = Array.IndexOf(args, "/depot");                 // essais : faux dépôt de mises à jour, sur ce PC seulement
            if (depot >= 0 && depot + 1 < args.Length) Updater.Server = args[depot + 1];
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MainForm form = new MainForm(Array.IndexOf(args, "/tray") >= 0, args);
            RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(show, delegate
            {
                try { if (form.IsHandleCreated) form.BeginInvoke((MethodInvoker)form.ShowFromTray); } catch { }
            }, null, -1, false);
            Application.Run(form);
            wait.Unregister(null);
            GC.KeepAlive(one);
        }
    }
}
