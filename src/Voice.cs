using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace ClaudeBuddy
{
    // Records a voice note and has the local Whisper helper turn it into text. The recording is deleted afterwards.
    public class Voice : IDisposable
    {
        const string Alias = "buddyNote";
        static readonly string NotePath = Path.Combine(Path.GetTempPath(), "claude-buddy-note.wav");

        readonly string python, script;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        readonly DispatcherTimer unload = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        Process helper;
        Action<string, string> pending;

        public bool Recording { get; private set; }
        public bool Transcribing { get { return pending != null; } }

        public Voice(string pythonPath, string scriptPath)
        {
            python = pythonPath;
            script = scriptPath;
            // The speech model takes a few hundred MB, so let it go when it hasn't been used for a while.
            unload.Tick += delegate { if (!Recording && !Transcribing) StopHelper(); };
        }

        // Returns null on success, otherwise what to tell the user.
        public string Start()
        {
            if (!File.Exists(python) || !File.Exists(script)) return "Voice needs Whisper, and I can't find it. Check whisperPython in settings.txt.";
            Mci("close " + Alias);
            if (Mci("open new type waveaudio alias " + Alias) != 0) return "I couldn't open your microphone.";
            if (Mci("set " + Alias + " time format ms bitspersample 16 channels 1 samplespersec 16000 bytespersec 32000 alignment 2") != 0
                || Mci("record " + Alias) != 0)
            {
                Mci("close " + Alias);
                return "I couldn't record. Check Windows' microphone settings.";
            }
            Recording = true;
            StartHelper(); // Loads the model while the user is still talking.
            return null;
        }

        public void Cancel()
        {
            if (!Recording) return;
            Recording = false;
            Mci("stop " + Alias);
            Mci("close " + Alias);
        }

        // Calls back on the UI thread with (text, error); one of them is null.
        public void Finish(Action<string, string> done)
        {
            if (!Recording) return;
            Recording = false;
            Mci("stop " + Alias);
            int saved = Mci("save " + Alias + " \"" + NotePath + "\"");
            Mci("close " + Alias);
            if (saved != 0) { done(null, "I couldn't save the voice note."); return; }
            Transcribe(NotePath, (text, error) =>
            {
                try { File.Delete(NotePath); }
                catch (IOException) { }
                done(text, error);
            });
        }

        public void Transcribe(string wav, Action<string, string> done)
        {
            if (!File.Exists(python) || !File.Exists(script)) { done(null, "Voice needs Whisper, and I can't find it."); return; }
            pending = done;
            try
            {
                StartHelper();
                byte[] line = Encoding.UTF8.GetBytes(wav + "\n");
                helper.StandardInput.BaseStream.Write(line, 0, line.Length);
                helper.StandardInput.BaseStream.Flush();
            }
            catch (Exception)
            {
                StopHelper();
                Answer(null, "The voice helper stopped. Try again.");
            }
        }

        void StartHelper()
        {
            unload.Stop();
            unload.Start();
            if (helper != null) return;
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(python, "-I -B \"" + script + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                },
                EnableRaisingEvents = true
            };
            p.OutputDataReceived += (s, e) => ui.BeginInvoke(new Action(() => { if (p == helper) OnReply(e.Data); }));
            p.Start();
            helper = p;
            p.BeginOutputReadLine();
        }

        void OnReply(string line)
        {
            if (line == null)
            {
                StopHelper();
                Answer(null, "The voice helper stopped. Try again.");
                return;
            }
            Dictionary<string, object> d;
            try { d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line); }
            catch (ArgumentException) { return; }
            if (d.ContainsKey("text")) Answer((string)d["text"], null);
            else if (d.ContainsKey("error")) Answer(null, "I couldn't understand that recording.");
            else if (d.ContainsKey("fatal"))
            {
                StopHelper();
                Answer(null, "Whisper wouldn't start: " + d["fatal"]);
            }
        }

        void Answer(string text, string error)
        {
            var done = pending;
            pending = null;
            if (done != null) done(text, error);
        }

        void StopHelper()
        {
            unload.Stop();
            if (helper == null) return;
            Process p = helper;
            helper = null;
            try { p.StandardInput.Close(); } // The helper exits when its input closes.
            catch (IOException) { }
        }

        public void Dispose()
        {
            Cancel();
            StopHelper();
        }

        static int Mci(string command) { return mciSendString(command, null, 0, IntPtr.Zero); }

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern int mciSendString(string command, StringBuilder reply, int size, IntPtr callback);
    }
}
