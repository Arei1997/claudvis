"""Waits for "Hey Claude" and writes down the command that follows, on this PC only.

Reads raw 16 kHz mono 16-bit audio on stdin and prints JSON lines:
  {"ready": true}      listening
  {"wake": true}       "Hey Claude" was heard, the command is still being spoken
  {"command": "..."}   the full command
  {"command": ""}      only "Hey Claude": the next thing said counts as the command
  {"none": true}       false alarm
Audio is only ever held in memory. Exits when stdin closes.
"""
import json
import os
import queue
import re
import sys
import threading

os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["KMP_BLOCKTIME"] = "0"  # Let worker threads sleep between checks instead of spinning.
os.environ["OMP_WAIT_POLICY"] = "PASSIVE"

RATE = 16000
CHUNK = 2048  # About an eighth of a second.
PAUSE = 0.8  # Silence that ends a command.
DRAFT = 0.35  # Silence after which it is written down, so the words are ready if nothing more is said.
LONGEST = 14.0
FOLLOW_UP = 8.0
CHECK_EVERY = 1.4
CHECK_CHATTER = 2.4  # Once talk has gone on for a while, such as a video. Checks still overlap, so nothing is skipped.
WINDOW = 10  # Seconds. Whisper normally pads every clip to 30, which makes each check several times slower.

# Whisper spells the name in several ways, more so with background noise. In noise "Hey" often comes out as a rhyme,
# which only counts when the name itself is clear. "Hey Claire", "hey guys" and plain "Claude" stay out.
WAKE = re.compile(
    r"\b(?:(?:hey|hay|hi|hello|ok|okay)\W+(?:claude?s?|clawed|clawd|clod|cloud|clause|klaud\w*|klaus|clyde|quad|claudia)"
    r"|(?:pay|pei|pray|clay|play|kay|ay|eh|hei|they)\W+[ck]laude?"
    r"|(?:hey|hay|hai|pay)[ck]laude?)\b[\s,.!?;:\-]*", re.I)


# What Whisper tends to write for a cough or a mumble, and small talk that isn't a request.
FILLER = re.compile(r"\W*(?:(?:you|thanks?|thank you|thanks for watching|bye|okay|ok|yes|yeah|no|hmm+|uh|um|oh|so|hello|hi|what)\W*)*$", re.I)


def say(**fields):
    print(json.dumps(fields), flush=True)


def after_wake(text):
    """The words after the last "Hey Claude", or None if it isn't there."""
    found = list(WAKE.finditer(text))
    return text[found[-1].end():].strip() if found else None


def read_audio(chunks):
    while True:
        data = sys.stdin.buffer.read(CHUNK * 2)
        if len(data) < CHUNK * 2:
            chunks.put(None)
            return
        chunks.put(data)


class Listener:
    def __init__(self, np, model, vad):
        from faster_whisper.tokenizer import Tokenizer

        self.np, self.model, self.vad = np, model, vad
        self.words = Tokenizer(model.hf_tokenizer, False)
        self.audio = np.zeros(0, dtype=np.float32)
        self.now = 0.0  # Seconds of audio so far; every time below is on this clock.
        self.speaking = False
        self.began = self.last_voice = self.next_check = 0.0
        self.woke = None
        self.await_until = self.done_at = 0.0
        self.draft = None  # (words, the end of the speech they cover)

    def clip(self, start):
        """Audio from `start` until now, without low rumble and brought up to a normal volume."""
        n = int(max(0.0, self.now - start) * RATE)
        x = self.audio[-n:] if n else self.audio[:0]
        if len(x):
            # Fans and desk bumps sit below speech and would otherwise decide the volume.
            spectrum = self.np.fft.rfft(x)
            pitch = self.np.fft.rfftfreq(len(x), 1 / RATE)
            x = self.np.fft.irfft(spectrum * self.np.clip((pitch - 90) / 50, 0, 1), len(x)).astype(self.np.float32)
        peak = float(self.np.percentile(self.np.abs(x), 99.8)) if len(x) else 0.0
        return self.np.clip(x * (0.6 / max(peak, 0.003)), -1, 1)

    def write_down(self, x, beam):
        if len(x) > WINDOW * RATE:
            segments, _ = self.model.transcribe(x, language="en", beam_size=beam, without_timestamps=True,
                                                condition_on_previous_text=False, temperature=0.0)
            return " ".join(s.text.strip() for s in segments).strip()
        padded = self.np.zeros(WINDOW * RATE, dtype=self.np.float32)
        padded[:len(x)] = x
        features = self.model.feature_extractor(padded)[:, :WINDOW * 100]
        prompt = [self.words.sot, self.words.no_timestamps]
        result = self.model.model.generate(self.model.encode(features), [prompt], beam_size=beam, max_length=100)
        return self.words.decode(result[0].sequences_ids[0]).strip()

    def feed(self, data):
        np = self.np
        x = np.frombuffer(data, dtype=np.int16).astype(np.float32) / 32768
        self.audio = np.concatenate([self.audio, x])[-int((LONGEST + 6) * RATE):]
        self.now += len(x) / RATE

        recent = self.clip(self.now - 1.0)
        if len(recent) >= 4096:
            recent = recent[len(recent) % 512:]
            if float(self.vad(recent).reshape(-1)[-CHUNK // 512:].max()) > 0.5:
                self.last_voice = self.now
                if not self.speaking:
                    self.speaking = True
                    self.began = max(self.now - 0.8, self.done_at)
                    self.next_check = self.now + 0.9

        if self.speaking:
            quiet = self.now - self.last_voice >= PAUSE
            resting = self.now - self.last_voice >= DRAFT
            awaiting = self.await_until > 0
            if self.woke is not None:
                if quiet or self.now - self.woke > LONGEST:
                    self.finish_command()
                elif resting:
                    self.drafted(self.read_command)
            elif awaiting:
                if quiet or self.now - self.began > LONGEST:
                    said = self.drafted(self.read_follow_up)
                    if not FILLER.match(said):  # A cough or a mumble doesn't use up the turn.
                        self.await_until = 0.0
                        say(command=said)
                    self.done_at = self.now
                    self.speaking = False
                elif resting:
                    self.drafted(self.read_follow_up)
            elif quiet or self.now >= self.next_check:
                self.next_check = self.now + (CHECK_EVERY if self.now - self.began < 10 else CHECK_CHATTER)
                start = max(self.began, self.now - 4.0)
                if after_wake(self.write_down(self.clip(start), 1)) is not None:
                    self.woke = start
                    say(wake=True)
                    if quiet:
                        self.finish_command()
            if quiet:
                self.speaking = False
        elif self.await_until and self.now > self.await_until:
            self.await_until = 0.0

    def drafted(self, read):
        """What `read` makes of the speech so far, worked out once unless more is said."""
        if self.draft is None or self.draft[1] != self.last_voice:
            self.draft = (read(), self.last_voice)
        return self.draft[0]

    def read_follow_up(self):
        text = self.write_down(self.clip(self.began), 5)
        said = after_wake(text)
        return text if said is None else said

    def read_command(self):
        # Other talk just before the name can drown it out, so start a little later if it isn't found.
        for skip, beam in ((0, 5), (0, 1), (1, 5), (2, 5), (2.6, 5)):
            said = after_wake(self.write_down(self.clip(self.woke + skip), beam))
            if said is not None:
                break
        return said

    def finish_command(self):
        said = self.drafted(self.read_command)
        self.draft = None
        self.woke = None
        self.done_at = self.now
        self.speaking = False
        if said is None:
            say(none=True)
            return
        if not re.search(r"\w", said):
            said = ""
            self.await_until = self.now + FOLLOW_UP
        say(command=said)


def main():
    try:
        import numpy as np
        from faster_whisper import WhisperModel
        from faster_whisper.vad import get_vad_model

        if sys.platform == "win32":  # Below normal priority, so games and other apps always come first.
            import ctypes

            kernel = ctypes.windll.kernel32
            kernel.GetCurrentProcess.restype = ctypes.c_void_p
            kernel.SetPriorityClass(ctypes.c_void_p(kernel.GetCurrentProcess()), 0x4000)
        model = WhisperModel("small.en", device="cpu", compute_type="int8", cpu_threads=4, local_files_only=True)
        listener = Listener(np, model, get_vad_model())
    except Exception as e:
        say(fatal=f"{type(e).__name__}: {e}")
        return
    chunks = queue.Queue()
    threading.Thread(target=read_audio, args=(chunks,), daemon=True).start()
    say(ready=True)
    while (data := chunks.get()) is not None:
        listener.feed(data)


if __name__ == "__main__":
    main()
