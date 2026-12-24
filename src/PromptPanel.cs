using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClaudeBuddy
{
    // The box that appears when you hover over the robot: running sessions, a prompt field, a mic and send.
    public class PromptPanel : Window
    {
        static readonly Brush Paper = Colour(0xFF, 0xF6, 0xE9), Ink = Colour(0x2B, 0x17, 0x14), Line = Colour(0x4A, 0x1D, 0x13);
        static readonly Brush Muted = Colour(0x7A, 0x5A, 0x4C), Hover = Colour(0xF6, 0xE2, 0xCC), Accent = Colour(0xB4, 0x4F, 0x2F), Red = Colour(0xC2, 0x2B, 0x2B);

        readonly Voice voice;
        readonly Agent agent;
        readonly StackPanel activity = new StackPanel();
        readonly Button openInClaude, mute;
        bool listening;
        string asked, shownActivity;
        readonly StackPanel rows = new StackPanel();
        readonly TextBox input = new TextBox();
        readonly TextBlock placeholder = new TextBlock(), note = new TextBlock();
        readonly Button mic, send;
        readonly DispatcherTimer recordingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        DateTime recordingSince;
        string shownRows;

        public event Action<Session> SessionChosen;
        public event Action<string> TaskGiven, PromptSent;
        public event Action MuteToggled;
        public event Action Dismissed, Recording;

        // True while hiding the box would interrupt the user: half-written text, a voice note or a question.
        public bool Busy
        {
            get { return voice.Recording || voice.Transcribing || agent.Pending != null || (IsActive && input.Text.Trim() != ""); }
        }

        public PromptPanel(Voice v, Agent a)
        {
            voice = v;
            agent = a;
            agent.Changed += ShowActivity;
            Title = "Claude Buddy prompt";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false; // Hovering must never steal the keyboard from what you're typing elsewhere.
            Topmost = true;
            Width = 340;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            Foreground = Ink;

            input.AcceptsReturn = true;
            input.TextWrapping = TextWrapping.Wrap;
            input.MaxLines = 6;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            input.BorderThickness = new Thickness(0);
            input.Background = Brushes.Transparent;
            input.Foreground = Ink;
            input.CaretBrush = Ink;
            input.FontSize = 14;
            input.Padding = new Thickness(6, 7, 6, 7);
            AutomationProperties.SetName(input, "Prompt for Claude");
            input.PreviewKeyDown += OnKey;
            input.TextChanged += delegate
            {
                if (input.Text != "") agent.Warm();
                Refresh();
            };

            placeholder.Text = "Ask me to do something";
            placeholder.Foreground = Muted;
            placeholder.FontSize = 14;
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(9, 7, 6, 7);

            mic = MakeButton("\uE720", "Record a voice note", ToggleMic);
            send = MakeButton("\uE724", "Do it", SendOrStop);

            var field = new Grid();
            field.Children.Add(placeholder);
            field.Children.Add(input);
            var row = new DockPanel();
            DockPanel.SetDock(send, Dock.Right);
            DockPanel.SetDock(mic, Dock.Right);
            row.Children.Add(send);
            row.Children.Add(mic);
            row.Children.Add(field);

            note.Foreground = Muted;
            note.FontSize = 12;
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(4, 5, 4, 0);
            openInClaude = TextButton("Open in Claude Code", "Send this to a new Claude Code session instead (Ctrl+Enter)", OpenInClaude);
            mute = TextButton("", "", () => { if (MuteToggled != null) MuteToggled(); });
            var links = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            DockPanel.SetDock(mute, Dock.Left);
            DockPanel.SetDock(openInClaude, Dock.Right);
            links.Children.Add(mute);
            links.Children.Add(openInClaude);
            links.Children.Add(new Border());

            var stack = new StackPanel();
            stack.Children.Add(rows);
            stack.Children.Add(activity);
            stack.Children.Add(new Border
            {
                Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Child = row
            });
            stack.Children.Add(note);
            stack.Children.Add(links);
            Content = new Border
            {
                Background = Paper, BorderBrush = Line, BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8), Child = stack
            };

            recordingTimer.Tick += delegate
            {
                var t = DateTime.Now - recordingSince;
                if (t.TotalMinutes >= 5) ToggleMic();
                else note.Text = "Listening " + t.ToString(@"m\:ss") + ". Click the red button when you're done.";
            };
            Deactivated += delegate { input.CaretIndex = input.Text.Length; };
            Refresh();
        }

        public void SetSessions(IEnumerable<Session> sessions)
        {
            var list = sessions.Take(4).ToList();
            string key = string.Join("|", list.Select(s => s.Id + s.Status + s.Name));
            if (key == shownRows) return;
            shownRows = key;
            rows.Children.Clear();
            foreach (Session s in list)
            {
                Session target = s;
                string state = s.Status == "waiting" ? "Needs you" : s.Status == "busy" ? "Working" : "Idle";
                var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                text.Inlines.Add(new System.Windows.Documents.Run(state + "  ")
                {
                    Foreground = s.Status == "waiting" ? Red : s.Status == "busy" ? Accent : Muted,
                    FontWeight = FontWeights.SemiBold
                });
                text.Inlines.Add(new System.Windows.Documents.Run(s.Name));
                Button b = Flat(text, "Go to " + s.Name, () => { if (SessionChosen != null) SessionChosen(target); });
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                b.Padding = new Thickness(5, 4, 5, 4);
                rows.Children.Add(b);
            }
            rows.Margin = new Thickness(0, 0, 0, list.Count > 0 ? 6 : 0);
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                if (agent.Pending != null) return; // Approving always takes a click, so a stray Enter can't do it.
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) OpenInClaude();
                else if (!agent.Running) SendOrStop();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelRecording();
                if (Dismissed != null) Dismissed();
            }
        }

        void SendOrStop()
        {
            if (agent.Running) { agent.Stop(); return; }
            string text = TakeText();
            if (text != null && TaskGiven != null) TaskGiven(text);
        }

        void OpenInClaude()
        {
            string text = TakeText();
            if (text != null && PromptSent != null) PromptSent(text);
        }

        string TakeText()
        {
            string text = input.Text.Trim();
            if (text == "" || voice.Recording || voice.Transcribing) return null;
            input.Clear();
            return text;
        }

        public void SetListening(bool on)
        {
            listening = on;
            Refresh();
        }

        public void SetTask(string text)
        {
            asked = text;
            ShowActivity();
        }

        // What was asked, how it's going, and the approval buttons when Claude needs a yes.
        void ShowActivity()
        {
            Approval p = agent.Pending;
            string key = asked + "|" + agent.Status + "|" + (p == null ? "" : p.RequestId);
            if (key != shownActivity)
            {
                shownActivity = key;
                activity.Children.Clear();
                if (asked != null)
                    activity.Children.Add(new TextBlock { Text = "You: " + asked, Foreground = Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                if (p != null) activity.Children.Add(ApprovalCard(p));
                else if (asked != null)
                    activity.Children.Add(Scroll(new TextBlock { Text = agent.Status, TextWrapping = TextWrapping.Wrap }, 170));
                activity.Margin = asked == null ? new Thickness(0) : new Thickness(5, 0, 5, 8);
            }
            Refresh();
        }

        UIElement ApprovalCard(Approval p)
        {
            var card = new StackPanel();
            card.Children.Add(new TextBlock { Text = p.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2) });
            if (!string.IsNullOrEmpty(p.Detail))
                card.Children.Add(new TextBlock { Text = p.Detail, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(p.Code))
                card.Children.Add(new Border
                {
                    Background = Brushes.White, BorderBrush = Muted, BorderThickness = new Thickness(1), Margin = new Thickness(0, 5, 0, 0), Padding = new Thickness(6),
                    Child = Scroll(new TextBlock { Text = p.Code, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap }, 130)
                });
            Button yes = Choice(p.Yes, true), no = Choice("No", false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            buttons.Children.Add(yes);
            buttons.Children.Add(no);
            card.Children.Add(buttons);
            return card;
        }

        Button Choice(string label, bool yes)
        {
            Button b = Flat(label, label, () => agent.Answer(yes));
            b.Focusable = false;
            b.Padding = new Thickness(12, 5, 12, 6);
            b.Margin = new Thickness(0, 0, 8, 0);
            b.FontWeight = FontWeights.SemiBold;
            b.Background = yes ? Accent : Hover;
            b.Foreground = yes ? Brushes.White : Ink;
            return b;
        }

        static ScrollViewer Scroll(UIElement content, double max)
        {
            return new ScrollViewer { Content = content, MaxHeight = max, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        static Button TextButton(string label, string name, Action action)
        {
            Button b = Flat(label, name, action);
            b.Foreground = Accent;
            b.FontSize = 12;
            b.Padding = new Thickness(4, 2, 4, 2);
            b.ToolTip = name;
            return b;
        }

        void ToggleMic()
        {
            if (voice.Transcribing) return;
            if (!voice.Recording)
            {
                if (Recording != null) Recording();
                string problem = voice.Start();
                if (problem != null) { Refresh(); note.Text = problem; return; }
                agent.Warm();
                recordingSince = DateTime.Now;
                recordingTimer.Start();
                Refresh();
                return;
            }
            recordingTimer.Stop();
            voice.Finish(AddSpokenText);
            Refresh();
        }

        public void AddSpokenText(string text, string error)
        {
            Refresh();
            if (error != null) note.Text = error;
            else if (string.IsNullOrWhiteSpace(text)) note.Text = "I didn't hear any words. Try again.";
            else
            {
                string before = input.Text.TrimEnd();
                input.Text = before == "" ? text : before + " " + text;
                input.CaretIndex = input.Text.Length;
                input.Focus();
            }
        }

        void CancelRecording()
        {
            recordingTimer.Stop();
            voice.Cancel();
            Refresh();
        }

        void Refresh()
        {
            if (mic == null || send == null || mute == null) return;
            bool recording = voice.Recording, thinking = voice.Transcribing, empty = input.Text.Trim() == "";
            placeholder.Visibility = input.Text == "" ? Visibility.Visible : Visibility.Collapsed;
            mic.Content = recording ? "\uE71A" : "\uE720";
            mic.Foreground = recording ? Brushes.White : Ink;
            mic.Background = recording ? Red : Brushes.Transparent;
            mic.IsEnabled = !thinking;
            string name = recording ? "Stop recording" : "Record a voice note";
            mic.ToolTip = name;
            AutomationProperties.SetName(mic, name);
            bool running = agent.Running;
            send.Content = running ? "\uE71A" : "\uE724";
            send.ToolTip = running ? "Stop" : "Do it";
            AutomationProperties.SetName(send, running ? "Stop" : "Do it");
            send.IsEnabled = running || (!empty && !recording && !thinking);
            openInClaude.Visibility = empty || recording ? Visibility.Collapsed : Visibility.Visible;
            mute.Content = listening ? "Mute \u201CHey Claude\u201D" : "Listen for \u201CHey Claude\u201D";
            mute.ToolTip = listening ? "Stop listening until you turn it back on" : "Listen all the time for Hey Claude";
            AutomationProperties.SetName(mute, (string)mute.ToolTip);
            note.Text = recording ? "Listening 0:00. Click the red button when you're done."
                : thinking ? "Writing down what you said…"
                : agent.Pending != null ? "Nothing happens until you choose."
                : running ? "The square stops it."
                : empty ? (listening ? "Type, click the mic, or say \u201CHey Claude\u201D." : "Type, or click the mic to talk.")
                : "Enter does it. Shift+Enter adds a line.";
        }

        static Button MakeButton(string glyph, string name, Action action)
        {
            Button b = Flat(glyph, name, action);
            b.FontFamily = new FontFamily("Segoe MDL2 Assets");
            b.FontSize = 15;
            b.Width = b.Height = 32;
            b.Margin = new Thickness(0, 2, 3, 2);
            b.VerticalAlignment = VerticalAlignment.Bottom;
            b.ToolTip = name;
            return b;
        }

        static Button Flat(object content, string name, Action action)
        {
            var box = new FrameworkElementFactory(typeof(Border), "box");
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            box.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            box.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            var inner = new FrameworkElementFactory(typeof(ContentPresenter));
            inner.SetBinding(HorizontalAlignmentProperty, new Binding("HorizontalContentAlignment") { RelativeSource = RelativeSource.TemplatedParent });
            inner.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            box.AppendChild(inner);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = box };
            var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(OpacityProperty, 0.35));
            template.Triggers.Add(disabled);
            // The red stop button keeps its colour; only see-through buttons get the hover tint.
            var over = new MultiTrigger();
            over.Conditions.Add(new Condition(IsMouseOverProperty, true));
            over.Conditions.Add(new Condition(BackgroundProperty, Brushes.Transparent));
            over.Setters.Add(new Setter(Border.BackgroundProperty, Hover, "box"));
            template.Triggers.Add(over);
            var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "box"));
            focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1.5), "box"));
            template.Triggers.Add(focus);

            var b = new Button
            {
                Content = content, Template = template, Background = Brushes.Transparent, Foreground = Ink,
                Cursor = Cursors.Hand, FocusVisualStyle = null
            };
            AutomationProperties.SetName(b, name);
            b.Click += delegate { action(); };
            return b;
        }

        static Brush Colour(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
