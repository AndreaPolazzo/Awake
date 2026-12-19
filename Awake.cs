// Awake — keeps your Windows PC awake from the system tray.
// The whole app lives in this file: power requests, session timer, triggers, tray icon, menu, updates.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Awake
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            using (var mutex = new Mutex(true, @"Local\Awake.AndreaPolazzo", out bool first))
            {
                if (!first) return; // already running
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new AwakeApp(args.Contains("--startup")));
            }
        }
    }

    // ---------------------------------------------------------------- power

    static class Power
    {
        [Flags]
        enum ES : uint
        {
            SystemRequired = 0x00000001,
            DisplayRequired = 0x00000002,
            AwayModeRequired = 0x00000040,
            Continuous = 0x80000000,
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern ES SetThreadExecutionState(ES flags);

        /// Must be called from the UI thread: the request belongs to the calling thread.
        public static void KeepAwake(bool display) =>
            SetThreadExecutionState(ES.Continuous | ES.SystemRequired | (display ? ES.DisplayRequired : 0));

        public static void Release() => SetThreadExecutionState(ES.Continuous);
    }

    // ---------------------------------------------------------------- session

    enum SessionKind { None, Indefinite, Timed, WhileProcess, Trigger }

    sealed class Session
    {
        public SessionKind Kind = SessionKind.None;
        public DateTime Ends;          // Timed
        public string ProcessName;     // WhileProcess
        public bool Active => Kind != SessionKind.None;
    }

    // ---------------------------------------------------------------- settings (HKCU\Software\Awake)

    static class Settings
    {
        const string Key = @"Software\Awake";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static object Get(string name, object def)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k?.GetValue(name, def) ?? def;
        }
        static void Set(string name, object value)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value);
        }
        static bool B(string n, bool d) => Convert.ToInt32(Get(n, d ? 1 : 0)) != 0;
        static void SetB(string n, bool v) => Set(n, v ? 1 : 0);

        public static bool KeepDisplayOn { get => B("KeepDisplayOn", true); set => SetB("KeepDisplayOn", value); }
        public static bool ActivateAtLaunch { get => B("ActivateAtLaunch", false); set => SetB("ActivateAtLaunch", value); }
        public static bool CheckUpdates { get => B("CheckUpdates", true); set => SetB("CheckUpdates", value); }
        public static bool TriggersEnabled { get => B("TriggersEnabled", false); set => SetB("TriggersEnabled", value); }
        public static bool TriggerCharger { get => B("TriggerCharger", true); set => SetB("TriggerCharger", value); }
        public static bool TriggerDisplay { get => B("TriggerDisplay", false); set => SetB("TriggerDisplay", value); }
        public static string TriggerAudio { get => (string)Get("TriggerAudio", ""); set => Set("TriggerAudio", value ?? ""); }
        public static string SkippedVersion { get => (string)Get("SkippedVersion", ""); set => Set("SkippedVersion", value ?? ""); }

        public static bool LaunchAtLogin
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k?.GetValue("Awake") is string s && s.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("Awake", $"\"{Application.ExecutablePath}\" --startup");
                    else k.DeleteValue("Awake", false);
                }
            }
        }
    }

    // ---------------------------------------------------------------- triggers

    static class Triggers
    {
        public static bool OnAC() => SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;

        // WmiMonitorConnectionParams.VideoOutputTechnology values for built-in panels
        static readonly HashSet<long> Internal = new HashSet<long> { 6 /*LVDS*/, 11 /*eDP*/, 13 /*UDI embedded*/, 0x80000000 /*internal*/ };

        public static bool ExternalDisplay()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT Active, VideoOutputTechnology FROM WmiMonitorConnectionParams"))
                {
                    bool any = false;
                    foreach (ManagementObject m in s.Get())
                    {
                        any = true;
                        if (m["Active"] is bool a && !a) continue;
                        long tech = Convert.ToInt64(m["VideoOutputTechnology"]) & 0xFFFFFFFF;
                        if (!Internal.Contains(tech)) return true;
                    }
                    if (any) return false;
                }
            }
            catch { }
            return Screen.AllScreens.Length > 1; // fallback
        }

        public static List<string> AudioDevices()
        {
            var list = new List<string>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, ConfigManagerErrorCode FROM Win32_SoundDevice"))
                    foreach (ManagementObject m in s.Get())
                    {
                        if (m["ConfigManagerErrorCode"] is uint e && e != 0) continue;
                        if (m["Name"] is string n && !string.IsNullOrWhiteSpace(n)) list.Add(n.Trim());
                    }
            }
            catch { }
            return list.Distinct().OrderBy(n => n).ToList();
        }

        /// True when every enabled condition is satisfied (and at least one is enabled).
        public static bool Met()
        {
            bool any = false;
            if (Settings.TriggerCharger) { any = true; if (!OnAC()) return false; }
            if (Settings.TriggerDisplay) { any = true; if (!ExternalDisplay()) return false; }
            string audio = Settings.TriggerAudio;
            if (audio.Length > 0) { any = true; if (!AudioDevices().Contains(audio)) return false; }
            return any;
        }
    }

    // ---------------------------------------------------------------- tray icon drawing

    static class Icons
    {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public static bool LightTaskbar()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return Convert.ToInt32(k?.GetValue("SystemUsesLightTheme", 0) ?? 0) == 1;
            }
            catch { return false; }
        }

        static readonly Color Amber = Color.FromArgb(255, 184, 48);      // same as the app icon
        static readonly Color TimerBlue = Color.FromArgb(124, 140, 255);  // session with an end

        static GraphicsPath Capsule(float x, float y, float w, float h)
        {
            var p = new GraphicsPath();
            p.AddArc(x, y, h, h, 90, 180);
            p.AddArc(x + w - h, y, h, h, 270, 180);
            p.CloseFigure();
            return p;
        }

        /// A capsule: outline when the PC is free to sleep, solid (like the app icon) when it's kept awake.
        public static Icon Pill(bool active, bool timed, int size)
        {
            var fg = LightTaskbar() ? Color.FromArgb(28, 28, 28) : Color.White;
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float s = size, w = Math.Max(1.5f, s / 12f);
                float L = s * 0.90f, H = s * 0.40f;

                var state = g.Save();
                g.TranslateTransform(s / 2, s / 2);
                g.RotateTransform(-35);
                float x = -L / 2 + w / 2, y = -H / 2 + w / 2, cw = L - w, ch = H - w;
                if (active)
                {
                    // solid capsule like the app icon: left half fg, right half amber, thin transparent seam
                    using (var cap = Capsule(-L / 2, -H / 2, L, H))
                    {
                        g.SetClip(new RectangleF(-L, -H, L, H * 2));
                        using (var b = new SolidBrush(fg)) g.FillPath(b, cap);
                        g.SetClip(new RectangleF(0, -H, L, H * 2));
                        using (var b = new SolidBrush(Amber)) g.FillPath(b, cap);
                        g.ResetClip();
                    }
                    g.CompositingMode = CompositingMode.SourceCopy;
                    using (var seam = new Pen(Color.Transparent, Math.Max(1f, s / 22f)))
                        g.DrawLine(seam, 0, -H, 0, H);
                    g.CompositingMode = CompositingMode.SourceOver;
                }
                else
                {
                    using (var cap = Capsule(x, y, cw, ch))
                    using (var pen = new Pen(fg, w) { LineJoin = LineJoin.Round })
                    {
                        g.DrawPath(pen, cap);
                        g.DrawLine(pen, 0, y, 0, y + ch);
                    }
                }
                g.Restore(state);

                if (timed) // small blue dot: session with an end
                {
                    float d = s * 0.36f;
                    using (var clear = new SolidBrush(Color.Transparent))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.FillEllipse(clear, s - d - s * 0.06f, s - d - s * 0.06f, d + s * 0.12f, d + s * 0.12f);
                        g.CompositingMode = CompositingMode.SourceOver;
                    }
                    using (var b = new SolidBrush(TimerBlue)) g.FillEllipse(b, s - d, s - d, d, d);
                }

                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                DestroyIcon(h);
                return icon;
            }
        }
    }

    // ---------------------------------------------------------------- strings

    static class L
    {
        static readonly string Lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        static readonly Dictionary<string, string[]> T = new Dictionary<string, string[]>
        {
            //                       en                                   it                                         es                                        fr                                          de
            ["active"]        = new[] { "Active",                          "Attivo",                                  "Activo",                                 "Actif",                                    "Aktiv" },
            ["inactive"]      = new[] { "Inactive",                        "Non attivo",                              "Inactivo",                               "Inactif",                                  "Inaktiv" },
            ["left"]          = new[] { "{0} left",                        "ancora {0}",                              "quedan {0}",                             "encore {0}",                               "noch {0}" },
            ["while"]         = new[] { "while {0} runs",                  "finché {0} è aperto",                     "mientras {0} esté abierto",              "tant que {0} est ouvert",                  "solange {0} läuft" },
            ["bytrigger"]     = new[] { "by trigger",                      "da trigger",                              "por disparador",                         "par déclencheur",                          "durch Auslöser" },
            ["start"]         = new[] { "Start session",                   "Avvia sessione",                          "Iniciar sesión",                         "Démarrer une session",                     "Sitzung starten" },
            ["indefinitely"]  = new[] { "Indefinitely",                    "A tempo indeterminato",                   "Indefinidamente",                        "Indéfiniment",                             "Unbegrenzt" },
            ["minutes"]       = new[] { "{0} minutes",                     "{0} minuti",                              "{0} minutos",                            "{0} minutes",                              "{0} Minuten" },
            ["hour"]          = new[] { "1 hour",                          "1 ora",                                   "1 hora",                                 "1 heure",                                  "1 Stunde" },
            ["hours"]         = new[] { "{0} hours",                       "{0} ore",                                 "{0} horas",                              "{0} heures",                               "{0} Stunden" },
            ["whileapp"]      = new[] { "While an app is running",         "Finché un'app è aperta",                  "Mientras una app esté abierta",          "Tant qu'une app est ouverte",              "Solange eine App läuft" },
            ["noapps"]        = new[] { "No apps with a window",           "Nessuna app con finestra",                "Ninguna app con ventana",                "Aucune app avec fenêtre",                  "Keine Apps mit Fenster" },
            ["end"]           = new[] { "End session",                     "Termina sessione",                        "Terminar sesión",                        "Terminer la session",                      "Sitzung beenden" },
            ["display"]       = new[] { "Keep display on",                 "Tieni acceso lo schermo",                 "Mantener la pantalla encendida",         "Garder l'écran allumé",                    "Bildschirm anlassen" },
            ["triggers"]      = new[] { "Triggers",                        "Trigger",                                 "Disparadores",                           "Déclencheurs",                             "Auslöser" },
            ["trigon"]        = new[] { "Activate automatically",          "Attiva automaticamente",                  "Activar automáticamente",                "Activer automatiquement",                  "Automatisch aktivieren" },
            ["trigwhen"]      = new[] { "When all of these are true:",     "Quando sono vere tutte queste:",          "Cuando se cumpla todo esto:",            "Quand tout ceci est vrai :",               "Wenn alles davon zutrifft:" },
            ["charger"]       = new[] { "Charger is connected",            "Alimentatore collegato",                  "Cargador conectado",                     "Chargeur branché",                         "Netzteil angeschlossen" },
            ["extdisplay"]    = new[] { "External display is connected",   "Schermo esterno collegato",               "Pantalla externa conectada",             "Écran externe branché",                    "Externer Bildschirm angeschlossen" },
            ["audio"]         = new[] { "Audio device is connected",       "Dispositivo audio collegato",             "Dispositivo de audio conectado",         "Périphérique audio branché",               "Audiogerät angeschlossen" },
            ["any"]           = new[] { "(not required)",                  "(non richiesto)",                         "(no requerido)",                         "(non requis)",                             "(nicht erforderlich)" },
            ["metyes"]        = new[] { "Conditions met right now",        "Condizioni soddisfatte adesso",           "Condiciones cumplidas ahora",            "Conditions remplies maintenant",           "Bedingungen jetzt erfüllt" },
            ["metno"]         = new[] { "Conditions not met right now",    "Condizioni non soddisfatte adesso",       "Condiciones no cumplidas ahora",         "Conditions non remplies maintenant",       "Bedingungen jetzt nicht erfüllt" },
            ["atlaunch"]      = new[] { "Activate when Awake starts",      "Attiva all'avvio di Awake",               "Activar al iniciar Awake",               "Activer au lancement d'Awake",             "Beim Start von Awake aktivieren" },
            ["login"]         = new[] { "Launch at login",                 "Avvia con Windows",                       "Iniciar con Windows",                    "Lancer au démarrage",                      "Mit Windows starten" },
            ["checkupd"]      = new[] { "Check for updates",               "Controlla aggiornamenti",                 "Buscar actualizaciones",                 "Rechercher des mises à jour",              "Nach Updates suchen" },
            ["about"]         = new[] { "About Awake {0}",                 "Informazioni su Awake {0}",               "Acerca de Awake {0}",                    "À propos d'Awake {0}",                     "Über Awake {0}" },
            ["quit"]          = new[] { "Quit",                            "Esci",                                    "Salir",                                  "Quitter",                                  "Beenden" },
            ["updtitle"]      = new[] { "Awake update",                    "Aggiornamento di Awake",                  "Actualización de Awake",                 "Mise à jour d'Awake",                      "Awake-Update" },
            ["updask"]        = new[] { "Awake {0} is available (you have {1}).\n\nDownload and install it now?",
                                        "È disponibile Awake {0} (hai la {1}).\n\nScaricarla e installarla adesso?",
                                        "Awake {0} está disponible (tienes la {1}).\n\n¿Descargarla e instalarla ahora?",
                                        "Awake {0} est disponible (vous avez la {1}).\n\nLa télécharger et l'installer maintenant ?",
                                        "Awake {0} ist verfügbar (installiert: {1}).\n\nJetzt herunterladen und installieren?" },
            ["upddone"]       = new[] { "You're up to date ({0}).",        "Sei aggiornato ({0}).",                   "Estás al día ({0}).",                    "Vous êtes à jour ({0}).",                  "Awake ist aktuell ({0})." },
            ["updfail"]       = new[] { "Couldn't check for updates.",     "Impossibile controllare gli aggiornamenti.", "No se pudieron buscar actualizaciones.", "Impossible de rechercher les mises à jour.", "Updates konnten nicht geprüft werden." },
            ["autoupd"]       = new[] { "Check for updates automatically", "Controlla aggiornamenti in automatico",   "Buscar actualizaciones automáticamente", "Rechercher automatiquement",               "Automatisch nach Updates suchen" },
        };

        static readonly int Index = Array.IndexOf(new[] { "en", "it", "es", "fr", "de" }, Lang) is int i && i >= 0 ? i : 0;

        public static string S(string key, params object[] args)
        {
            string s = T[key][Index];
            return args.Length > 0 ? string.Format(s, args) : s;
        }

        public static string Duration(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m"
            : t.TotalMinutes >= 1 ? $"{(int)Math.Ceiling(t.TotalMinutes)} min"
            : $"{Math.Max(0, t.Seconds)} s";
    }

    // ---------------------------------------------------------------- app

    sealed class AwakeApp : ApplicationContext
    {
        const string Repo = "AndreaPolazzo/Awake";
        static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
        static string CurrentText => $"{Current.Major}.{Current.Minor}.{Current.Build}";

        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Session session = new Session();
        readonly Control ui = new Control(); // for marshalling back to the UI thread
        Icon iconOff, iconOn, iconTimed;
        int ticks;
        bool triggerWasMet;

        public AwakeApp(bool startup)
        {
            _ = ui.Handle; // create it now, on the UI thread
            BuildIcons();

            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
            menu.Opening += (s, e) => { e.Cancel = false; BuildMenu(); };
            tray.Visible = true;

            tick.Tick += (s, e) => OnTick();
            tick.Start();

            SystemEvents.UserPreferenceChanged += OnThemeChanged;
            SystemEvents.PowerModeChanged += (s, e) => ui.BeginInvoke((Action)EvaluateTriggers);
            SystemEvents.DisplaySettingsChanged += (s, e) => ui.BeginInvoke((Action)EvaluateTriggers);

            if (Settings.ActivateAtLaunch) Start(SessionKind.Indefinite);
            EvaluateTriggers();
            Refresh();

            if (Settings.CheckUpdates)
                Task.Delay(startup ? 60000 : 8000).ContinueWith(_ => CheckForUpdates(false));
        }

        void OnThemeChanged(object s, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            ui.BeginInvoke((Action)(() => { BuildIcons(); Refresh(); }));
        }

        void BuildIcons()
        {
            iconOff?.Dispose(); iconOn?.Dispose(); iconTimed?.Dispose();
            int size = SystemInformation.SmallIconSize.Width;
            iconOff = Icons.Pill(false, false, size);
            iconOn = Icons.Pill(true, false, size);
            iconTimed = Icons.Pill(true, true, size);
        }

        // ---- session control

        void Start(SessionKind kind, TimeSpan? duration = null, string process = null)
        {
            session.Kind = kind;
            session.Ends = duration.HasValue ? DateTime.Now + duration.Value : DateTime.MaxValue;
            session.ProcessName = process;
            Power.KeepAwake(Settings.KeepDisplayOn);
            Refresh();
        }

        void Stop()
        {
            session.Kind = SessionKind.None;
            Power.Release();
            Refresh();
        }

        void Toggle()
        {
            if (session.Active) Stop();
            else Start(SessionKind.Indefinite);
        }

        void OnTick()
        {
            ticks++;
            if (session.Kind == SessionKind.Timed && DateTime.Now >= session.Ends) Stop();
            if (session.Kind == SessionKind.WhileProcess && ticks % 3 == 0 &&
                Process.GetProcessesByName(session.ProcessName).Length == 0) Stop();
            if (ticks % 10 == 0) EvaluateTriggers();
            if (session.Kind == SessionKind.Timed) UpdateTooltip();
        }

        void EvaluateTriggers()
        {
            if (!Settings.TriggersEnabled)
            {
                if (session.Kind == SessionKind.Trigger) Stop();
                triggerWasMet = false;
                return;
            }
            bool met = Triggers.Met();
            if (met && !triggerWasMet && !session.Active) Start(SessionKind.Trigger);
            if (!met && session.Kind == SessionKind.Trigger) Stop();
            triggerWasMet = met;
        }

        // ---- tray

        void Refresh()
        {
            tray.Icon = !session.Active ? iconOff : session.Kind == SessionKind.Timed ? iconTimed : iconOn;
            UpdateTooltip();
        }

        string Status()
        {
            switch (session.Kind)
            {
                case SessionKind.None: return L.S("inactive");
                case SessionKind.Timed: return L.S("active") + " · " + L.S("left", L.Duration(session.Ends - DateTime.Now));
                case SessionKind.WhileProcess: return L.S("active") + " · " + L.S("while", session.ProcessName);
                case SessionKind.Trigger: return L.S("active") + " · " + L.S("bytrigger");
                default: return L.S("active");
            }
        }

        void UpdateTooltip()
        {
            string t = "Awake · " + Status();
            tray.Text = t.Length > 63 ? t.Substring(0, 60) + "…" : t;
        }

        void BuildMenu()
        {
            foreach (ToolStripItem i in menu.Items.Cast<ToolStripItem>().ToList()) i.Dispose();
            menu.Items.Clear();

            menu.Items.Add(new ToolStripMenuItem("Awake · " + Status()) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());

            if (session.Active)
                menu.Items.Add(Item(L.S("end"), Stop));

            var start = new ToolStripMenuItem(L.S("start"));
            start.DropDownItems.Add(Item(L.S("indefinitely"), () => Start(SessionKind.Indefinite)));
            start.DropDownItems.Add(new ToolStripSeparator());
            foreach (int m in new[] { 15, 30 })
                start.DropDownItems.Add(Item(L.S("minutes", m), () => Start(SessionKind.Timed, TimeSpan.FromMinutes(m))));
            start.DropDownItems.Add(Item(L.S("hour"), () => Start(SessionKind.Timed, TimeSpan.FromHours(1))));
            foreach (int h in new[] { 2, 4, 8 })
                start.DropDownItems.Add(Item(L.S("hours", h), () => Start(SessionKind.Timed, TimeSpan.FromHours(h))));
            start.DropDownItems.Add(new ToolStripSeparator());
            start.DropDownItems.Add(AppsMenu());
            menu.Items.Add(start);

            menu.Items.Add(Check(L.S("display"), Settings.KeepDisplayOn, v =>
            {
                Settings.KeepDisplayOn = v;
                if (session.Active) Power.KeepAwake(v);
            }));

            menu.Items.Add(TriggersMenu());
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(Check(L.S("atlaunch"), Settings.ActivateAtLaunch, v => Settings.ActivateAtLaunch = v));
            menu.Items.Add(Check(L.S("login"), Settings.LaunchAtLogin, v => Settings.LaunchAtLogin = v));
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(Item(L.S("checkupd"), () => Task.Run(() => CheckForUpdates(true))));
            menu.Items.Add(Check(L.S("autoupd"), Settings.CheckUpdates, v => Settings.CheckUpdates = v));
            menu.Items.Add(Item(L.S("about", CurrentText), () => Open($"https://github.com/{Repo}")));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item(L.S("quit"), Quit));
        }

        ToolStripMenuItem AppsMenu()
        {
            var apps = new ToolStripMenuItem(L.S("whileapp"));
            apps.DropDownItems.Add(new ToolStripMenuItem("…") { Enabled = false });
            apps.DropDownOpening += (s, e) =>
            {
                apps.DropDownItems.Clear();
                int me = Process.GetCurrentProcess().Id;
                var names = Process.GetProcesses()
                    .Where(p => { try { return p.Id != me && p.MainWindowHandle != IntPtr.Zero; } catch { return false; } })
                    .Select(p => p.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                if (names.Count == 0) apps.DropDownItems.Add(new ToolStripMenuItem(L.S("noapps")) { Enabled = false });
                foreach (var n in names)
                    apps.DropDownItems.Add(Item(n, () => Start(SessionKind.WhileProcess, process: n)));
            };
            return apps;
        }

        ToolStripMenuItem TriggersMenu()
        {
            var m = new ToolStripMenuItem(L.S("triggers"));
            m.DropDownItems.Add(Check(L.S("trigon"), Settings.TriggersEnabled, v => { Settings.TriggersEnabled = v; triggerWasMet = false; EvaluateTriggers(); }));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(new ToolStripMenuItem(L.S("trigwhen")) { Enabled = false });
            m.DropDownItems.Add(Check(L.S("charger"), Settings.TriggerCharger, v => { Settings.TriggerCharger = v; triggerWasMet = false; EvaluateTriggers(); }));
            m.DropDownItems.Add(Check(L.S("extdisplay"), Settings.TriggerDisplay, v => { Settings.TriggerDisplay = v; triggerWasMet = false; EvaluateTriggers(); }));

            var audio = new ToolStripMenuItem(L.S("audio")) { Checked = Settings.TriggerAudio.Length > 0 };
            audio.DropDownItems.Add(new ToolStripMenuItem("…") { Enabled = false });
            audio.DropDownOpening += (s, e) =>
            {
                audio.DropDownItems.Clear();
                string chosen = Settings.TriggerAudio;
                Action<string> pick = name => { Settings.TriggerAudio = name; triggerWasMet = false; EvaluateTriggers(); };
                audio.DropDownItems.Add(new ToolStripMenuItem(L.S("any"), null, (a, b) => pick("")) { Checked = chosen.Length == 0 });
                audio.DropDownItems.Add(new ToolStripSeparator());
                var devices = Triggers.AudioDevices();
                if (chosen.Length > 0 && !devices.Contains(chosen)) devices.Insert(0, chosen); // remembered but unplugged
                foreach (var d in devices)
                    audio.DropDownItems.Add(new ToolStripMenuItem(d, null, (a, b) => pick(d)) { Checked = d == chosen });
            };
            m.DropDownItems.Add(audio);

            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(new ToolStripMenuItem(Triggers.Met() ? "✓ " + L.S("metyes") : "✕ " + L.S("metno")) { Enabled = false });
            return m;
        }

        static ToolStripMenuItem Item(string text, Action a) => new ToolStripMenuItem(text, null, (s, e) => a());

        static ToolStripMenuItem Check(string text, bool on, Action<bool> set)
        {
            var i = new ToolStripMenuItem(text) { Checked = on, CheckOnClick = true };
            i.CheckedChanged += (s, e) => set(i.Checked);
            return i;
        }

        static void Open(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        void Quit()
        {
            tick.Stop();
            Power.Release();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }

        // ---- self-update from GitHub Releases

        void CheckForUpdates(bool manual)
        {
            try
            {
                string json;
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Awake/" + CurrentText;
                    wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                    json = wc.DownloadString($"https://api.github.com/repos/{Repo}/releases/latest");
                }
                var tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9.]+)\"").Groups[1].Value;
                var asset = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+/Awake\\.exe)\"").Groups[1].Value;
                if (!Version.TryParse(tag, out var latest)) throw new Exception("no tag");

                bool newer = latest > new Version(Current.Major, Current.Minor, Math.Max(0, Current.Build));
                ui.BeginInvoke((Action)(() =>
                {
                    if (!newer)
                    {
                        if (manual) MessageBox.Show(L.S("upddone", CurrentText), L.S("updtitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (!manual && Settings.SkippedVersion == tag) return;
                    var r = MessageBox.Show(L.S("updask", tag, CurrentText), L.S("updtitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (r != DialogResult.Yes) { Settings.SkippedVersion = tag; return; }
                    if (asset.Length == 0) { Open($"https://github.com/{Repo}/releases/latest"); return; }
                    Task.Run(() => InstallUpdate(asset));
                }));
            }
            catch
            {
                if (manual) ui.BeginInvoke((Action)(() =>
                    MessageBox.Show(L.S("updfail"), L.S("updtitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning)));
            }
        }

        void InstallUpdate(string url)
        {
            try
            {
                string tmp = Path.Combine(Path.GetTempPath(), "Awake-update.exe");
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Awake/" + CurrentText;
                    wc.DownloadFile(url, tmp);
                }
                string exe = Application.ExecutablePath;
                int pid = Process.GetCurrentProcess().Id;
                string cmd = Path.Combine(Path.GetTempPath(), "awake-update.cmd");
                File.WriteAllText(cmd,
                    "@echo off\r\n" +
                    ":wait\r\n" +
                    $"tasklist /fi \"PID eq {pid}\" | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto wait)\r\n" +
                    $"move /y \"{tmp}\" \"{exe}\" >nul || start \"\" \"https://github.com/{Repo}/releases/latest\"\r\n" +
                    $"start \"\" \"{exe}\"\r\n" +
                    "del \"%~f0\"\r\n");
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmd}\"") { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false });
                ui.BeginInvoke((Action)Quit);
            }
            catch
            {
                Open($"https://github.com/{Repo}/releases/latest");
            }
        }
    }
}
