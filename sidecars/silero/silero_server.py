"""Persistent Silero TTS worker for DiffTTS.

Run with the python of an environment that has torch installed. Loads a Silero v5 package (.pt) once and speaks one request per stdin line,
with the same protocol as the TTS host: one JSON object per stdin line, one JSON object per stdout line.
Request:  {"id": 1, "engine": "silero", "model": "<path to v5_cis_base_nostress.pt>", "voice": "ru_marat", "text": "...", "out": "<path of the float32 file>"}
          {"id": 2, "engine": "voices", "model": "<path>"}
Response: {"id": 1, "ok": true, "sampleRate": 24000}  (the audio is mono float32 samples in the "out" file)
          {"id": 2, "ok": true, "voices": ["ru_marat", "ru_karina", ...]}
The v5 CIS base models are MIT; the other Silero v5 models are CC BY-NC-SA 4.0 (non-commercial).
"""

import json
import sys
import traceback

SAMPLE_RATE = 24000
MODELS = {}


def load(path):
    if path not in MODELS:
        import torch

        importer = torch.package.PackageImporter(path)
        model = importer.load_pickle("tts_models", "model")
        model.to(torch.device("cpu"))
        MODELS[path] = model
    return MODELS[path]


def speakers(model):
    return [s for s in model.speakers if s != "random"]


def handle(request):
    model = load(request["model"])
    if request.get("engine") == "voices":
        return {"voices": speakers(model)}
    voice = request.get("voice") or speakers(model)[0]
    if voice not in model.speakers:
        raise ValueError(f"Unknown Silero voice {voice!r}. Known: {', '.join(speakers(model))}")
    audio = model.apply_tts(
        text=request["text"],
        speaker=voice,
        sample_rate=SAMPLE_RATE,
    )
    samples = audio.detach().cpu().numpy().astype("float32")
    with open(request["out"], "wb") as stream:
        stream.write(samples.tobytes())
    return {"sampleRate": SAMPLE_RATE}


def main():
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request = json.loads(line)
        try:
            response = {"id": request["id"], "ok": True, **handle(request)}
        except Exception as error:  # noqa: BLE001 - every failure goes back to the caller as text
            traceback.print_exc(file=sys.stderr)
            response = {"id": request["id"], "ok": False, "error": f"{type(error).__name__}: {error}"}
        sys.stdout.write(json.dumps(response) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
