"""Turns voice notes into text for ClaudeBuddy, on this PC only.

Reads one WAV path per line on stdin and answers with one JSON line each.
Exits when stdin closes, so it never outlives the robot.
"""
import json
import os
import sys
import wave

os.environ["HF_HUB_OFFLINE"] = "1"


def reply(**fields):
    print(json.dumps(fields), flush=True)


def load(path):
    import numpy as np

    with wave.open(path, "rb") as w:
        rate, channels = w.getframerate(), w.getnchannels()
        if w.getsampwidth() != 2:
            raise ValueError(f"expected 16-bit audio, got {w.getparams()}")
        audio = np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16).astype(np.float32) / 32768
    audio = audio.reshape(-1, channels).mean(axis=1)
    if rate != 16000:
        audio = np.interp(np.arange(0, len(audio), rate / 16000), np.arange(len(audio)), audio).astype(np.float32)
    return audio


def main():
    try:
        from faster_whisper import WhisperModel

        model = WhisperModel("small.en", device="cpu", compute_type="int8", cpu_threads=8, local_files_only=True)
    except Exception as e:
        reply(fatal=f"{type(e).__name__}: {e}")
        return
    reply(ready=True)
    sys.stdin.reconfigure(encoding="utf-8-sig")  # .NET may put a byte order mark before the first path.
    for line in sys.stdin:
        path = line.strip()
        if not path:
            continue
        try:
            segments, _ = model.transcribe(load(path), language="en", beam_size=5, vad_filter=True)
            reply(text=" ".join(s.text.strip() for s in segments))
        except Exception as e:
            reply(error=f"{type(e).__name__}: {e}")


main()
