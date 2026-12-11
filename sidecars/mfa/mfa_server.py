"""Persistent Montreal Forced Aligner worker for DiffTTS.

Run with the python of an environment that has montreal-forced-aligner installed (conda/micromamba).
Loads acoustic models once and aligns one utterance per request against a pronunciation dictionary built from the request.

Protocol: one JSON object per stdin line, one JSON object per stdout line.
Request:  {"id": 1, "acousticModel": "<path to russian_mfa.zip>", "wav": "<path>",
           "words": [{"id": "w0", "phones": ["p", "r\\u02b2"]}, ...]}
Response: {"id": 1, "ok": true, "words": [{"id": "w0", "start": 0.03, "end": 0.52,
           "phones": [{"phone": "p", "start": 0.03, "end": 0.07}, ...]}, ...]}
Silence between words is not reported; gaps between word intervals are pauses.
"""

import json
import sys
import tempfile
import traceback
from pathlib import Path

from kalpy.aligner import KalpyAligner
from kalpy.feat.cmvn import CmvnComputer
from kalpy.fstext.lexicon import LexiconCompiler
from kalpy.utterance import Segment
from kalpy.utterance import Utterance as KalpyUtterance
from montreal_forced_aligner.models import AcousticModel

MODELS = {}


def acoustic_model(path):
    if path not in MODELS:
        MODELS[path] = AcousticModel(Path(path))
    return MODELS[path]


def lexicon(model, words, work_dir):
    params = model.parameters
    compiler = LexiconCompiler(
        disambiguation=False,
        silence_probability=params["silence_probability"],
        initial_silence_probability=params["initial_silence_probability"],
        final_silence_correction=params["final_silence_correction"],
        final_non_silence_correction=params["final_non_silence_correction"],
        silence_phone=params["optional_silence_phone"],
        oov_phone=params["oov_phone"],
        position_dependent_phones=params["position_dependent_phones"],
        phones=params["non_silence_phones"],
        ignore_case=True,
    )
    unknown = sorted({p for w in words for p in w["phones"] if p not in params["non_silence_phones"]})
    if unknown:
        raise ValueError("phones not in the acoustic model: " + " ".join(unknown))
    dict_path = Path(work_dir) / "utt.dict"
    dict_path.write_text("".join(f"{w['id']}\t{' '.join(w['phones'])}\n" for w in words), encoding="utf-8")
    compiler.load_pronunciations(dict_path)
    compiler.create_fsts()
    return compiler


def align(request):
    model = acoustic_model(request["acousticModel"])
    words = request["words"]
    with tempfile.TemporaryDirectory() as work_dir:
        compiler = lexicon(model, words, work_dir)
        utt = KalpyUtterance(Segment(Path(request["wav"]), 0.0, None, 0), " ".join(w["id"] for w in words))
        utt.generate_mfccs(model.mfcc_computer)
        cmvn = CmvnComputer().compute_cmvn_from_features([utt.mfccs])
        utt.apply_cmvn(cmvn)
        aligner = KalpyAligner(model, compiler, beam=request.get("beam", 10), retry_beam=request.get("retryBeam", 40))
        ctm = aligner.align_utterance(utt)
    result = []
    for interval in ctm.word_intervals:
        if interval.label in ("<eps>", "sil", ""):
            continue
        result.append(
            {
                "id": interval.label,
                "start": round(interval.begin, 4),
                "end": round(interval.end, 4),
                "phones": [{"phone": p.label, "start": round(p.begin, 4), "end": round(p.end, 4)} for p in interval.phones],
            }
        )
    return result


def main():
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request = {}
        try:
            request = json.loads(line)
            if request.get("cmd") == "ping":
                response = {"id": request.get("id", 0), "ok": True}
            else:
                response = {"id": request.get("id", 0), "ok": True, "words": align(request)}
        except Exception as e:  # noqa: BLE001 - every failure is reported to the client
            traceback.print_exc(file=sys.stderr)
            response = {"id": request.get("id", 0), "ok": False, "error": f"{type(e).__name__}: {e}"}
        sys.stdout.write(json.dumps(response, ensure_ascii=True) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
