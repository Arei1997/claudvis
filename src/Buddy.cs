using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ClaudeBuddy
{
    public class Buddy : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "ClaudeBuddy";
        const double SleepAfter = 180, LongestCommand = 16;

        static readonly string ExePath = Process.GetCurrentProcess().MainModule.FileName;
        static readonly string SettingsPath = Path.Combine(Path.GetDirectoryName(ExePath), "settings.txt");

        readonly Robot robot = new Robot();
        readonly SessionWatcher watcher = new SessionWatcher();
        readonly WriteableBitmap bitmap = new WriteableBitmap(Robot.W, Robot.H, 96, 96, PixelFormats.Bgra32, null);
        readonly Image image = new Image();
        readonly Popup bubble = new Popup();
        readonly TextBlock bubbleText = new TextBlock();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly DispatcherTimer frames = new DispatcherTimer(DispatcherPriority.Render);
        readonly Dictionary<string, string> settings = new Dictionary<string, string>();

        readonly PromptPanel panel;
        readonly Voice voice;
        readonly Agent agent;
        readonly WakeWord wake;
        readonly Speech speech = new Speech();
        readonly Pointer pointer = new Pointer();
        readonly DispatcherTimer leaving = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        bool panelMuted; // Set after the panel has done its job, until the cursor leaves the robot.

        List<Session> sessions = new List<Session>();
        Mood mood = Mood.Idle;
        double moodStart, lastActive, doneUntil, bubbleUntil, nextPoll;
        bool pressed, held, needsYouShown, firstPoll = true;
        bool hush; // The user cut the talking short, so the rest of that answer stays unsaid.
        int clicks;
        POINT grabbed;
        Point grabbedAt;
        int scale;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--mcp") { PcServer.Run(args.Length > 1 && args[1].StartsWith("see:") ? args[1].Substring(4) : null); return; }
            bool first;
            using (var mutex = new Mutex(true, "ClaudeBuddy.SingleInstance", out first))
            {
                if (!first) return;
                new Application().Run(new Buddy());
            }
        }

        Buddy()
        {
            bool newInstall = !File.Exists(SettingsPath);
            LoadSettings();

            Title = "Claude Buddy";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Cursor = Cursors.Hand;

            image.Source = bitmap;
            image.Stretch = Stretch.Fill;
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            Content = image;
            BuildBubble();
            BuildMenu();

            string python;
            settings.TryGetValue("whisperPython", out python);
            voice = new Voice(python ?? "", Path.Combine(Path.GetDirectoryName(ExePath), "transcribe.py"));
            string claude;
            settings.TryGetValue("claudePath", out claude);
            agent = new Agent(claude ?? Agent.FindClaude(), ExePath);
            agent.Changed += OnAgentChanged;
            agent.Finished += OnTaskDone;
            agent.Said += Speak;
            agent.Pointed += pointer.PointAt;
            agent.ScreenPrivate = SeeScreen ? PrivateWords : null;
            panel = new PromptPanel(voice, agent);
            panel.TaskGiven += RunTask;
            panel.MuteToggled += delegate { SetListening(!wake.On); };
            wake = new WakeWord(python ?? "", Path.Combine(Path.GetDirectoryName(ExePath), "listen.py"));
            wake.Waking += OnWaking;
            wake.Heard += OnHeard;
            panel.SessionChosen += GoTo;
            panel.PromptSent += SendPrompt;
            panel.Recording += speech.Stop;
            panel.Dismissed += delegate { agent.Answer(false); HidePanel(); };
            panel.SizeChanged += delegate { PlacePanel(); };
            panel.IsVisibleChanged += delegate { leaving.IsEnabled = panel.IsVisible; };
            leaving.Tick += delegate { FollowHover(); };
            MouseEnter += delegate { FollowHover(); };
            // The first showing of a window is slow, so get it over with out of sight.
            ContentRendered += delegate
            {
                panel.Left = panel.Top = -20000;
                panel.Show();
                panel.Hide();
            };

            scale = (int)Number("size", 2);
            ApplySize();
            Rect area = SystemParameters.WorkArea;
            // The saved position is the robot's feet, so changing size keeps it standing in the same spot.
            PlaceFeet(Number("x", area.Right - 90), Number("y", area.Bottom));

            if (newInstall)
            {
                SetAutostart(true);
                Save();
            }

            SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                // Tool window: stays out of Alt+Tab. No-activate: clicking it never steals focus.
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80 | 0x08000000);
            };
            MouseLeftButtonDown += OnPress;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnRelease;
            LostMouseCapture += OnLetGo;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            Closed += delegate
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
                voice.Dispose();
                wake.Dispose();
                agent.Dispose();
                speech.Dispose();
                pointer.Close();
                panel.Close();
            };

            if (Number("listen", 1) != 0) wake.Start();
            panel.SetListening(wake.On);

            frames.Interval = TimeSpan.FromMilliseconds(70);
            frames.Tick += delegate { Step(); };
            frames.Start();
            Step();
        }

        double Now { get { return clock.Elapsed.TotalSeconds; } }

        void Step()
        {
            double now = Now;
            if (now >= nextPoll)
            {
                nextPoll = now + 1;
                Poll();
                if (!pressed) StayVisible();
            }
            if (bubble.IsOpen && now > bubbleUntil) bubble.IsOpen = false;
            UpdateMood();
            FollowHover();
            if (Visibility != Visibility.Visible) return;

            double gx = 0, gy = 0;
            POINT p;
            if (mood == Mood.Idle && GetCursorPos(out p) && PresentationSource.FromVisual(this) != null)
            {
                Point eye = PointToScreen(new Point(Width * 0.47, Height * 0.42));
                gx = Math.Max(-1, Math.Min(1, (p.X - eye.X) / 300));
                gy = Math.Max(-1, Math.Min(1, (p.Y - eye.Y) / 300));
            }
            robot.Draw(mood, now, now - moodStart, gx, gy, wake.On && wake.Working);
            bitmap.WritePixels(new Int32Rect(0, 0, Robot.W, Robot.H), robot.Px, Robot.W * 4, 0);
        }

        void Poll()
        {
            List<Session> latest;
            try { latest = watcher.Read().Where(s => s.Pid != agent.Pid).ToList(); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            if (!firstPoll)
                foreach (Session s in latest)
                {
                    Session before = sessions.FirstOrDefault(o => o.Id == s.Id);
                    if (before == null || before.Status == s.Status) continue;
                    if (s.Status == "waiting")
                    {
                        Say("Needs you: " + Short(s.Name), 12);
                        needsYouShown = true;
                    }
                    else if (before.Status == "busy" && s.Status != "")
                    {
                        doneUntil = Now + 5;
                        Say("Done: " + Short(s.Name), 6);
                    }
                }
            if (needsYouShown && !latest.Any(s => s.Status == "waiting"))
            {
                bubble.IsOpen = false;
                needsYouShown = false;
            }
            sessions = latest;
            panel.SetSessions(ByUrgency());
            firstPoll = false;
        }

        // What the robot is showing comes first: sessions that need you, then working ones, newest first.
        List<Session> ByUrgency()
        {
            return sessions.OrderBy(s => s.Status == "waiting" ? 0 : s.Status == "busy" ? 1 : 2).ThenByDescending(s => s.Changed).ToList();
        }

        void FollowHover()
        {
            POINT p;
            PresentationSource source = PresentationSource.FromVisual(this);
            if (source == null || !GetCursorPos(out p)) return;
            if (held || Visibility != Visibility.Visible || ContextMenu.IsOpen)
            {
                if (panel.IsVisible && !panel.Busy) panel.Hide();
                return;
            }
            Point c = source.CompositionTarget.TransformFromDevice.Transform(new Point(p.X, p.Y));
            var body = new Rect(Left + Width * 0.12, Top + Height * 0.1, Width * 0.72, Height * 0.88);
            bool onRobot = body.Contains(c);
            if (!onRobot) panelMuted = false;
            if (panel.IsVisible)
            {
                // Stretched to the robot's edge, so crossing the gap between them doesn't count as leaving.
                var area = new Rect(panel.Left, panel.Top, panel.ActualWidth, panel.ActualHeight);
                area.Union(new Point(Left + Width / 2, panel.Top < Top ? body.Top : body.Bottom));
                if (onRobot || area.Contains(c) || panel.Busy) lastActive = Now;
                else panel.Hide();
            }
            else if (onRobot && !panelMuted && !pressed) ShowPanel();
        }

        void ShowPanel()
        {
            bubble.IsOpen = false;
            panel.UpdateLayout();
            PlacePanel();
            panel.Show();
            PlacePanel();
        }

        void SetListening(bool on)
        {
            if (on) wake.Start();
            else wake.Stop();
            settings["listen"] = on ? "1" : "0";
            Save();
            panel.SetListening(on);
        }

        void RunTask(string text)
        {
            if (agent.Running) return;
            speech.Stop();
            hush = false;
            pointer.Clear();
            panel.SetTask(text);
            agent.Run(text);
        }

        void OnAgentChanged()
        {
            if (agent.Running && agent.Pending == null && agent.Status != "Thinking…") Say(Cut(agent.Status, 120), 30);
            if (agent.Pending == null || panel.IsVisible) return;
            Visibility = Visibility.Visible;
            ShowPanel();
            Speak(agent.Pending.Title);
        }

        void Speak(string text)
        {
            if (SpeakAnswers && !hush) speech.Add(text);
        }

        void OnTaskDone(string text)
        {
            FollowHover(); // Closes a box nobody is pointing at, so the answer shows in a bubble instead.
            doneUntil = Now + 4;
            Say(Cut(text, 700), Math.Max(10, text.Length / 12.0)); // Long enough to be read out.
        }

        // Reacts as soon as the name is heard, while the command is still being spoken.
        void OnWaking()
        {
            lastActive = Now;
            agent.Warm();
            speech.Stop();
            hush = true;
            if (!voice.Recording) Say("Listening…", LongestCommand);
        }

        void OnHeard(string command)
        {
            bubble.IsOpen = false;
            hush = command == ""; // After a bare "Hey Claude" the user is about to speak.
            if (command == null || voice.Recording) return;
            if (command == "") Say("Yes? I'm listening.", 8);
            else if (Regex.IsMatch(command, @"^(stop|cancel|never ?mind|be quiet|quiet|shush)\W*$", RegexOptions.IgnoreCase)) agent.Stop(); // The talking already stopped at "Hey Claude".
            else if (agent.Pending != null) Say("Click Yes or No first.", 5);
            else if (agent.Running) Say("I'm still on the last one. Say \u201CHey Claude, stop\u201D to cancel it.", 6);
            else
            {
                Say("On it: " + Cut(command, 120), 5);
                RunTask(command);
            }
        }

        void PlacePanel()
        {
            double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
            double r = l + SystemParameters.VirtualScreenWidth;
            panel.Left = Math.Max(l + 4, Math.Min(Left + (Width - panel.Width) / 2, r - panel.Width - 4));
            double above = Top + 4 - panel.ActualHeight;
            panel.Top = above >= t ? above : Top + Height + 4;
        }

        void HidePanel()
        {
            panelMuted = true;
            panel.Hide();
        }

        void GoTo(Session s)
        {
            HidePanel();
            if (!Links.Open(s)) Say("I couldn't find the window for " + Short(s.Name) + ".", 5);
        }

        void SendPrompt(string text)
        {
            HidePanel();
            string link = Links.NewSession(text);
            if (link.Length <= Links.MaxLink)
            {
                Say(Links.Open(link) ? "It's in Claude. Press Enter there to start." : "I couldn't open the Claude app.", 6);
                return;
            }
            try { Clipboard.SetText(text); }
            catch (COMException)
            {
                Say("Another app is using the clipboard, so I couldn't pass that on.", 6);
                return;
            }
            Links.Open(Links.NewSession(""));
            Say("That's a long one, so I copied it. Press Ctrl+V in Claude.", 8);
        }

        void UpdateMood()
        {
            double now = Now;
            bool waiting = agent.Pending != null || sessions.Any(s => s.Status == "waiting");
            bool busy = agent.Running || sessions.Any(s => s.Status == "busy");
            if (waiting || busy || held || now < doneUntil) lastActive = now;

            Mood next = held ? Mood.Held
                : waiting ? Mood.Waiting
                : now < doneUntil ? Mood.Done
                : busy ? Mood.Working
                : now - lastActive > SleepAfter ? Mood.Sleep
                : Mood.Idle;
            if (next == mood) return;
            mood = next;
            moodStart = now;
            frames.Interval = TimeSpan.FromMilliseconds(mood == Mood.Sleep ? 160 : 70);
        }

        void OnPress(object sender, MouseButtonEventArgs e)
        {
            lastActive = Now;
            clicks = e.ClickCount;
            GetCursorPos(out grabbed);
            grabbedAt = new Point(Left, Top);
            pressed = CaptureMouse();
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            POINT p;
            if (!pressed || !GetCursorPos(out p)) return;
            if (!held && Math.Abs(p.X - grabbed.X) + Math.Abs(p.Y - grabbed.Y) < 5) return;
            held = true;
            bubble.IsOpen = false;
            Matrix toUnits = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            Vector d = toUnits.Transform(new Vector(p.X - grabbed.X, p.Y - grabbed.Y));
            Left = grabbedAt.X + d.X;
            Top = grabbedAt.Y + d.Y;
            if (panel.IsVisible) PlacePanel();
        }

        void OnRelease(object sender, MouseButtonEventArgs e)
        {
            if (!pressed) return;
            bool dragged = held;
            ReleaseMouseCapture();
            if (dragged) return;
            if (speech.Speaking)
            {
                speech.Stop();
                hush = true;
                bubble.IsOpen = false;
            }
            else if (clicks == 1) GoToCurrent(); // The second half of a double-click does nothing more.
        }

        // Also runs if Windows takes the mouse away mid-drag, so the robot can't get stuck to the cursor.
        void OnLetGo(object sender, MouseEventArgs e)
        {
            pressed = false;
            if (!held) return;
            held = false;
            ClampToScreen();
            Save();
        }

        // A click goes to whatever the robot is showing; with nothing going on, to the latest session.
        void GoToCurrent()
        {
            List<Session> list = ByUrgency();
            if (list.Count > 0) { GoTo(list[0]); return; }
            HidePanel();
            OpenClaude();
        }

        static string Short(string s)
        {
            return Cut(s, 42);
        }

        static string Cut(string s, int max)
        {
            return s.Length > max ? s.Substring(0, max - 2).TrimEnd() + "…" : s;
        }

        void Say(string text, double seconds)
        {
            if (Visibility != Visibility.Visible || panel.IsVisible) return;
            bubbleText.Text = text;
            needsYouShown = false;
            bubble.IsOpen = false;
            bubble.IsOpen = true;
            bubbleUntil = Now + seconds;
        }

        void OpenClaude()
        {
            if (!Links.Open("claude://")) Say("I couldn't open the Claude app.", 5);
        }

        void BuildBubble()
        {
            bubbleText.Foreground = new SolidColorBrush(Color.FromRgb(0x2B, 0x17, 0x14));
            bubbleText.FontFamily = new FontFamily("Segoe UI");
            bubbleText.FontSize = 13;
            bubbleText.MaxWidth = 300;
            bubbleText.TextWrapping = TextWrapping.Wrap;
            bubble.Child = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF6, 0xE9)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x1D, 0x13)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 7),
                Child = bubbleText
            };
            bubble.AllowsTransparency = true;
            bubble.StaysOpen = true;
            bubble.PlacementTarget = image;
            bubble.Placement = PlacementMode.Custom;
            bubble.CustomPopupPlacementCallback = (popup, target, offset) => new[]
            {
                new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, -popup.Height + 2), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, target.Height), PopupPrimaryAxis.Horizontal)
            };
        }

        void BuildMenu()
        {
            var menu = new ContextMenu();
            menu.Opened += delegate
            {
                menu.Items.Clear();
                Add(menu, "Open Claude", false, OpenClaude);
                menu.Items.Add(new Separator());
                AddSize(menu, "Small", 1);
                AddSize(menu, "Medium", 2);
                AddSize(menu, "Large", 3);
                menu.Items.Add(new Separator());
                Add(menu, "Listen for \u201CHey Claude\u201D", wake.On, delegate { SetListening(!wake.On); });
                Add(menu, "Speak answers", SpeakAnswers, delegate
                {
                    settings["speak"] = SpeakAnswers ? "0" : "1";
                    if (!SpeakAnswers) speech.Stop();
                    Save();
                });
                Add(menu, "See my screen when I ask", SeeScreen, delegate
                {
                    settings["see"] = SeeScreen ? "0" : "1";
                    agent.ScreenPrivate = SeeScreen ? PrivateWords : null;
                    Save();
                });
                Add(menu, "Start with Windows", Autostart(), delegate { SetAutostart(!Autostart()); });
                Add(menu, "Hide during full-screen apps", HideInFullScreen, delegate
                {
                    settings["hideFullScreen"] = HideInFullScreen ? "0" : "1";
                    Save();
                });
                menu.Items.Add(new Separator());
                Add(menu, "Quit", false, Close);
            };
            menu.Items.Add(new MenuItem());
            ContextMenu = menu;
        }

        static void Add(ContextMenu menu, string label, bool ticked, Action action)
        {
            var item = new MenuItem { Header = label, IsChecked = ticked };
            item.Click += delegate { action(); };
            menu.Items.Add(item);
        }

        void AddSize(ContextMenu menu, string label, int size)
        {
            Add(menu, label, scale == size, delegate
            {
                double x = Left + Width / 2, y = Top + Height;
                scale = size;
                ApplySize();
                PlaceFeet(x, y);
                Save();
            });
        }

        void ApplySize()
        {
            scale = Math.Max(1, Math.Min(3, scale));
            Width = image.Width = Robot.W * scale;
            Height = image.Height = Robot.H * scale;
        }

        void PlaceFeet(double x, double y)
        {
            Left = x - Width / 2;
            Top = y - Height;
            ClampToScreen();
        }

        void ClampToScreen()
        {
            double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
            Left = Math.Max(l, Math.Min(Left, l + SystemParameters.VirtualScreenWidth - Width));
            Top = Math.Max(t, Math.Min(Top, t + SystemParameters.VirtualScreenHeight - Height));
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(ClampToScreen));
        }

        // Off until the user turns it on, because pictures of the screen go to Claude.
        bool SeeScreen { get { return Number("see", 0) != 0; } }

        string PrivateWords
        {
            get
            {
                string words;
                return settings.TryGetValue("private", out words) ? words : "";
            }
        }

        bool SpeakAnswers { get { return Number("speak", 1) != 0; } }

        bool HideInFullScreen { get { return Number("hideFullScreen", 1) != 0; } }

        void StayVisible()
        {
            bool hide = HideInFullScreen && FullScreenAppInFront();
            if (hide && !panel.Busy)
            {
                panel.Hide();
                bubble.IsOpen = false;
                Visibility = Visibility.Hidden;
                return;
            }
            if (!IsLoaded) return;
            Visibility = Visibility.Visible;
            // Other always-on-top windows can climb above ours, so claim the top again without taking focus.
            if (!ContextMenu.IsOpen)
                SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        static bool FullScreenAppInFront()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            var name = new StringBuilder(64);
            GetClassName(h, name, 64);
            string cls = name.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Windows.UI.Core.CoreWindow") return false;
            const int caption = 0x00C00000;
            if ((GetWindowLong(h, -16) & caption) == caption) return false;

            RECT r;
            var m = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetWindowRect(h, out r) || !GetMonitorInfo(MonitorFromWindow(h, 2), ref m)) return false;
            return r.Left <= m.Monitor.Left && r.Top <= m.Monitor.Top && r.Right >= m.Monitor.Right && r.Bottom >= m.Monitor.Bottom;
        }

        static bool Autostart()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        static void SetAutostart(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + ExePath + "\"");
                else k.DeleteValue(RunName, false);
            }
        }

        double Number(string key, double fallback)
        {
            string s;
            double v;
            return settings.TryGetValue(key, out s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        void LoadSettings()
        {
            if (!File.Exists(SettingsPath)) return;
            foreach (string line in File.ReadAllLines(SettingsPath))
            {
                int i = line.IndexOf('=');
                if (i > 0) settings[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        }

        void Save()
        {
            settings["size"] = scale.ToString(CultureInfo.InvariantCulture);
            settings["x"] = (Left + Width / 2).ToString(CultureInfo.InvariantCulture);
            settings["y"] = (Top + Height).ToString(CultureInfo.InvariantCulture);
            try { File.WriteAllLines(SettingsPath, settings.Select(p => p.Key + "=" + p.Value)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        struct POINT { public int X, Y; }
        struct RECT { public int Left, Top, Right, Bottom; }
        struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    }
}
