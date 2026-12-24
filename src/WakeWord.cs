using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace ClaudeBuddy
{
    // Streams the microphone to listen.py, which waits for "Hey Claude" on this PC. No audio is written to disk.
    public class WakeWord : IDisposable
    {
        static readonly string LogPath = Path.Combine(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName), "listen.log");

        readonly string python, script;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        readonly DispatcherTimer check = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        Process helper;
        Microphone mic;
        bool ready, gaveUp;

        public bool On { get; private set; }
        public bool Working { get { return ready && mic != null && mic.Alive; } }

        public event Action Waking;         // The name was heard; the command may still be on its way.
        public event Action<string> Heard;  // The command, "" for a bare "Hey Claude", null for a false alarm.

        public WakeWord(string pythonPath, string scriptPath)
        {
            python = pythonPath;
            script = scriptPath;
            check.Tick += delegate { KeepListening(); };
        }

        public void Start()
        {
            On = true;
            gaveUp = false;
            check.Start();
            KeepListening();
        }

        public void Stop()
        {
            On = false;
            check.Stop();
            Close();
        }

        // Restarts whatever has stopped, for example after the microphone was unplugged or the PC slept.
        void KeepListening()
        {
            if (!On || gaveUp || !File.Exists(python) || !File.Exists(script)) return;
            if (helper == null) StartHelper();
            else if (ready && !mic.Alive)
            {
                mic.Dispose();
                mic = new Microphone(helper.StandardInput.BaseStream);
            }
        }

        void StartHelper()
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(python, "-I -B \"" + script + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
                }
            };
            p.OutputDataReceived += (s, e) => ui.BeginInvoke(new Action(() => { if (p == helper) Receive(e.Data); }));
            try { p.Start(); }
            catch (Exception) { return; }
            helper = p;
            p.BeginOutputReadLine();
        }

        void Receive(string line)
        {
            if (line == null) { Log("helper ended"); Close(); return; }
            Dictionary<string, object> m;
            try { m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line); }
            catch (ArgumentException) { return; }
            if (m.ContainsKey("ready"))
            {
                ready = true;
                mic = new Microphone(helper.StandardInput.BaseStream);
                Log("listening, microphone " + (mic.Alive ? "on" : "unavailable"));
            }
            else if (m.ContainsKey("wake")) { Log("heard the name"); if (Waking != null) Waking(); }
            else if (m.ContainsKey("command")) { Log("command of " + ((string)m["command"]).Length + " letters"); if (Heard != null) Heard((string)m["command"]); }
            else if (m.ContainsKey("none")) { Log("false alarm"); if (Heard != null) Heard(null); }
            else if (m.ContainsKey("fatal")) { Log("could not start: " + m["fatal"]); gaveUp = true; Close(); }
        }

        // Records what happened and when, never what was said.
        static void Log(string text)
        {
            try
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 100000) File.Delete(LogPath);
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + text + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void Close()
        {
            ready = false;
            if (mic != null) mic.Dispose();
            mic = null;
            Process p = helper;
            helper = null;
            if (p == null) return;
            try { p.StandardInput.Close(); }
            catch (IOException) { }
            try { if (!p.WaitForExit(300)) p.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void Dispose() { Stop(); }
    }

    // The default microphone as 16 kHz mono 16-bit audio, copied to a stream on its own thread.
    class Microphone : IDisposable
    {
        const int Buffers = 8, Bytes = 3200; // A tenth of a second each.

        readonly Stream target;
        readonly AutoResetEvent filled = new AutoResetEvent(false);
        readonly Thread thread;
        volatile bool stop;
        long lastSound = DateTime.UtcNow.Ticks;
        IntPtr device;

        public bool Alive
        {
            get { return thread != null && thread.IsAlive && DateTime.UtcNow.Ticks - Interlocked.Read(ref lastSound) < TimeSpan.TicksPerSecond * 4; }
        }

        public Microphone(Stream output)
        {
            target = output;
            var format = new WAVEFORMATEX { Tag = 1, Channels = 1, Rate = 16000, BytesPerSecond = 32000, Align = 2, Bits = 16 };
            // -1 is Windows' default microphone; 0x50000 signals the event whenever a buffer is full.
            if (waveInOpen(out device, -1, ref format, filled.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0) return;
            thread = new Thread(Pump) { IsBackground = true, Name = "Microphone" };
            thread.Start();
        }

        void Pump()
        {
            int size = Marshal.SizeOf(typeof(WAVEHDR));
            var headers = new IntPtr[Buffers];
            var data = new byte[Bytes];
            for (int i = 0; i < Buffers; i++)
            {
                headers[i] = Marshal.AllocHGlobal(size + Bytes);
                Marshal.StructureToPtr(new WAVEHDR { Data = headers[i] + size, Length = Bytes }, headers[i], false);
                waveInPrepareHeader(device, headers[i], size);
                waveInAddBuffer(device, headers[i], size);
            }
            waveInStart(device);
            try
            {
                for (int next = 0; !stop;)
                {
                    filled.WaitOne(500);
                    while (!stop)
                    {
                        var h = (WAVEHDR)Marshal.PtrToStructure(headers[next], typeof(WAVEHDR));
                        if ((h.Flags & 1) == 0) break; // Not full yet.
                        if (h.Recorded > 0)
                        {
                            Marshal.Copy(h.Data, data, 0, h.Recorded);
                            target.Write(data, 0, h.Recorded);
                            target.Flush();
                            Interlocked.Exchange(ref lastSound, DateTime.UtcNow.Ticks);
                        }
                        if (waveInAddBuffer(device, headers[next], size) != 0) return; // Unplugged.
                        next = (next + 1) % Buffers;
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                waveInReset(device);
                foreach (IntPtr h in headers)
                {
                    waveInUnprepareHeader(device, h, size);
                    Marshal.FreeHGlobal(h);
                }
                waveInClose(device);
            }
        }

        public void Dispose()
        {
            stop = true;
            filled.Set();
            if (thread != null) thread.Join(1000);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WAVEFORMATEX { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }

        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int device, ref WAVEFORMATEX f, IntPtr callback, IntPtr instance, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    }
}
