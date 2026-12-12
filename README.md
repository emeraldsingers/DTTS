# DiffTTS

**Text to speech with your own DiffSinger voice.**

DiffTTS speaks any text with a [DiffSinger](https://github.com/openvpi/DiffSinger) voicebank, the same banks you use in [OpenUtau](https://github.com/stakira/OpenUtau). Ordinary speech engines (Piper, Kokoro, Qwen3-TTS, Silero, VOICEVOX) do not make the sound: they only supply the *rhythm and intonation*. The voice you hear is always your DiffSinger singer.

You write lines, pick a singer for each line, and press play. Then you can fix any phoneme, boundary, pitch or voice color by hand, and send the result to OpenUtau as a project.

- Russian, English, Japanese, Chinese and more, mixed in one sentence.
- Every line has its own singer, voice color, speed, pitch, intonation, volume and pause.
- Phoneme editor: drag boundaries, change phonemes, draw pitch, set the voice color of single phonemes.
- Export to **WAV** or to an **OpenUtau project (`.ustx`)**.
- Interface in English, Russian and Ukrainian.

## Download

Get the build for your system from the [**Releases**](../../releases) page. You do not need to install .NET or Python.

| Build | Use it on |
|---|---|
| `DiffTTS-<version>-win-x64.zip` | Windows, any GPU (DirectML) or just the CPU. **Pick this one if unsure.** |
| `DiffTTS-<version>-win-x64-cuda.zip` | Windows with an NVIDIA GPU (needs CUDA 12.8 and cuDNN 9 installed) |
| `DiffTTS-<version>-linux-x64.tar.gz` | Linux, NVIDIA GPU (CUDA 12.8 and cuDNN 9) or just the CPU |

Every build falls back to the CPU when the graphics card cannot be used, and tells you which one it uses in the status bar.

## First start

1. **Unpack** the archive anywhere (not into `Program Files`: DiffTTS keeps its settings and downloads next to the program) and run `DiffTTS` (`DiffTTS.exe` on Windows).
2. **Add a voice.** Press **Voice** and choose the folder of a DiffSinger singer: the one with `character.yaml` and `dsconfig.yaml`, the same folder OpenUtau uses. Nothing is copied or changed inside it.
3. **Get the helpers.** Open **Settings > Components** and press **Install recommended**. It shows the size and the license of everything before it downloads anything. These are the tools that listen to the speech engine and time it against your singer's phonemes:
   - Montreal Forced Aligner (the biggest part, about 2.5 GB after install),
   - the pitch tracker (RMVPE),
   - speech voices: Piper (Russian, English), Kokoro, Qwen3-TTS 0.6B,
   - the VOICEVOX engine for Japanese.

   You can tick other components too (more Piper voices, the bigger Qwen3-TTS models, Silero) and press **Install checked**. You can remove any of them from the same page.
4. **Write.** Type a line, press **Enter** for the next one, pick the speech source in the right panel, and press the play button.

That is all. The first render on a GPU can take about a minute while the graphics card compiles its kernels. The next ones are fast.

## Working with lines

Each line is a row in the script. The panel on the side sets, for the selected line:

| Setting | What it does |
|---|---|
| Voice, voice color | Which singer, and which of its colors (subbanks) |
| Rhythm and intonation source | Which speech engine and voice lead the line, or *DiffSinger only* |
| Language | Detected from the text; choose it by hand when it is ambiguous |
| Tempo, pitch, intonation, volume | Double click a slider to reset it |
| Pause after | Silence after the line when lines are played or exported together |
| Steps | Quality of the diffusion: more steps, slower and cleaner |

Press **New TTS take** to ask the speech engine again. Changing pitch, steps, voice colors or phonemes only renders DiffSinger again, so a good take is never lost.

Save the whole script with **Save script** (`.dttsx`). It keeps your timings and edits.

## Editing a line

Select a line and render it: the editor opens at the bottom.

- **Boundaries**: drag the edge between two phonemes. The pitch and colors move with them.
- **Phonemes and words**: double click a phoneme to replace it (with suggestions from the voice's own phoneme list), double click a word to retype its phonemes.
- **Pitch**: drag the handle on a phoneme up or down. Neighbours blend smoothly.
- **Zoom**: Ctrl + mouse wheel. The buttons on the editor bar zoom in, out and fit the line.
- **Voice color lane** (the panel at the bottom of the editor, as in OpenUtau's expression lane): every phoneme has a column of circles, one per color. Click or drag across phonemes to give them the color at the pointer's height. Hold **Shift** to paint every phoneme you cross with the color you started on. The right button puts phonemes back to the line's color. Drag the top edge of the lane to resize it, or close it with the cross or the **Voice color** button.

Edits render again by themselves a moment after you stop.

## Export

- **WAV**: renders every line and joins them with their pauses.
- **USTX**: an OpenUtau project. One track per singer, one part per line, one note per phoneme with the phoneme in the lyric (`[ru/a]`), the pitch as a PITD curve and the voice colors set. Open it in OpenUtau with the same singer installed. OpenUtau decides the exact placement of phonemes inside a note with its own duration model, so give it a listen and adjust.

## Speech sources

| Source | Languages | Notes |
|---|---|---|
| Piper | Russian, English, Chinese voices | Small and fast. Voice licenses differ, see the list in Components |
| Kokoro | English, Chinese | Apache-2.0 |
| Qwen3-TTS | Russian, English, Japanese, Chinese, Korean, German, French, Portuguese, Spanish, Italian | The 0.6B model needs about 4.5 GB of video memory on a GPU |
| VOICEVOX | Japanese | Start it in **Settings > Engines**. Credit the character you use in published audio |
| Silero v5 | Russian | Needs its Python environment (about 1.5 GB), installed from Components. MIT license |
| DiffSinger only | all | No speech engine: the duration and pitch models of the voice do everything |

Check the license of every voice you use before you publish audio. The Components page shows it next to each download.

## Settings

- **General**: theme, interface language (it changes at once), which side the panels sit on, portrait.
- **Render**: device (CPU, CUDA or DirectML) and the graphics card by name, default steps, depth.
- **Engines**: start and stop VOICEVOX.
- **Components**: install or remove the helpers.

## When something goes wrong

- **Out of video memory.** DiffTTS unloads unused voices and the Qwen3-TTS process and tries again. If it still fails, choose a smaller speech model, close other GPU programs, or switch the device to CPU in Settings.
- **The GPU is not used.** CUDA builds need CUDA 12.8 and cuDNN 9; the DirectML build needs Windows 10 or later with a recent driver. Otherwise the app keeps working on the CPU.
- **A phoneme is rejected.** The word has a sound your voicebank does not know. Double click the word and retype its phonemes, or pick the closest one from the suggestions.
- **No sound from VOICEVOX voices.** Open **Settings > Engines** and start the engine, or install it from Components first.

## Where things are

Everything lives next to the program, so you can move or delete the folder as one piece:

| What | Where |
|---|---|
| Settings of the app | `app.json` |
| Paths of the helpers | `settings.json` |
| Voices you added | `voices/` |
| Downloaded components | `deps/` |

Your singers are never written to.

## Credits and licenses

DiffTTS is built on the work of others:

- [DiffSinger](https://github.com/openvpi/DiffSinger) and [OpenUtau](https://github.com/stakira/OpenUtau) (MIT): the models' inference follows OpenUtau, and its G2P and phonemizer code is used here with its license kept in the source.
- [ONNX Runtime](https://onnxruntime.ai), [Avalonia](https://avaloniaui.net), [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx), [Montreal Forced Aligner](https://montreal-forced-aligner.readthedocs.io), [RMVPE](https://github.com/yxlllc/RMVPE) (by yxlllc), [VOICEVOX](https://voicevox.hiroshiba.jp), [Silero](https://github.com/snakers4/silero-models), [Qwen3-TTS](https://github.com/QwenLM/Qwen3-TTS), [Piper](https://github.com/rhasspy/piper) and [Kokoro](https://github.com/hexgrad/kokoro).
- The speech voices and models you download have their own licenses and terms; some are non-commercial.
