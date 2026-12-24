using System;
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
        SoundPlayer player;
        int turn;

        public bool Speaking { get { return player != null; } }

        public Speech()
        {
            ending.Tick += delegate { Stop(); };
        }

        public async void Say(string text)
        {
            Stop();
            int mine = turn;
            try
            {
                byte[] sound;
                using (SpeechSynthesisStream made = await Done(voice.SynthesizeTextToStreamAsync(Speakable(text))))
                using (var reader = new DataReader(made.GetInputStreamAt(0)))
                {
                    sound = new byte[await Done(reader.LoadAsync((uint)made.Size))];
                    reader.ReadBytes(sound);
                }
                if (mine != turn) return; // Something newer was said, or it was stopped, in the meantime.
                double seconds = (double)sound.Length / BitConverter.ToInt32(sound, 28); // Bytes per second, from the WAV header.
                player = new SoundPlayer(new MemoryStream(sound));
                player.Play();
                ending.Interval = TimeSpan.FromSeconds(seconds + 0.2);
                ending.Start();
            }
            catch (Exception) { Stop(); } // No voice or speakers: the answer is still in the bubble.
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
