using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace ClaudeBuddy
{
    // Reads answers out loud with the voice chosen in Windows' speech settings. Nothing leaves the PC.
    public class Speech : IDisposable
    {
        readonly SpeechSynthesizer voice = new SpeechSynthesizer();
        readonly DispatcherTimer ending = new DispatcherTimer();
        readonly Queue<byte[]> ready = new Queue<byte[]>();
        Task making = Task.FromResult(0);
        SoundPlayer player;
        int turn;

        public bool Speaking { get { return player != null; } }

        public Speech()
        {
            voice.Options.SpeakingRate = 1.15;
            ending.Tick += delegate { Next(); };
        }

        // Adds to what's being said, so an answer can start before its last sentence is written.
        public void Add(string text)
        {
            making = Make(text, making, turn);
        }

        async Task Make(string text, Task before, int mine)
        {
            try
            {
                byte[] sound;
                using (SpeechSynthesisStream made = await Done(voice.SynthesizeTextToStreamAsync(Speakable(text))))
                using (var reader = new DataReader(made.GetInputStreamAt(0)))
                {
                    sound = new byte[await Done(reader.LoadAsync((uint)made.Size))];
                    reader.ReadBytes(sound);
                }
                await before; // Keeps the sentences in order.
                if (mine != turn) return; // It was stopped in the meantime.
                ready.Enqueue(sound);
                if (player == null) Next();
            }
            catch (Exception) { } // No voice or speakers: the answer is still in the bubble.
        }

        void Next()
        {
            ending.Stop();
            if (player != null) player.Dispose();
            player = null;
            if (ready.Count == 0) return;
            byte[] sound = ready.Dequeue();
            player = new SoundPlayer(new MemoryStream(sound));
            player.Play();
            ending.Interval = TimeSpan.FromSeconds((double)sound.Length / BitConverter.ToInt32(sound, 28) + 0.05); // Bytes per second, from the WAV header.
            ending.Start();
        }

        // The usual way to await Windows' own operations needs files that only come with the Windows SDK.
        static Task<T> Done<T>(IAsyncOperation<T> work)
        {
            var done = new TaskCompletionSource<T>();
            work.Completed = (w, status) =>
            {
                if (status == AsyncStatus.Completed) done.SetResult(w.GetResults());
                else done.SetException(w.ErrorCode ?? new OperationCanceledException());
            };
            return done.Task;
        }

        public void Stop()
        {
            turn++;
            ready.Clear();
            ending.Stop();
            if (player == null) return;
            player.Stop();
            player.Dispose();
            player = null;
        }

        public static string Speakable(string text)
        {
            text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");
            text = Regex.Replace(text, @"https?://(?:www\.)?([^\s/]+)\S*", "$1");
            // The microphone hears this too, so an answer must never contain the robot's own wake words.
            text = Regex.Replace(text, @"\b(?:hey|hay|hi|hello|ok|okay)\b\W*(?=[ck]l)", "", RegexOptions.IgnoreCase);
            return Regex.Replace(text, @"[*_#`|]+", " ").Trim();
        }

        public void Dispose()
        {
            Stop();
            voice.Dispose();
        }
    }
}
