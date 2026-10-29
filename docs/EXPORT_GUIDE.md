# UnityRift — Export Guide

A plain-language guide to what the export functions produce and when to use them.
For full CLI flags see the [CLI ReadMe](../UnityRiftCLI/ReadMe.md); this doc is the
"what does this give me, and why" overview.

There are two things to pick: a **mode** (what kind of job) and, for exports, the
**asset types** you want. In the GUI these map to the Export / Model menus; in the CLI
they are `-m <mode>` and `-t <types>`.

---

## Modes (`-m`) — the kind of job

| Mode | What it does | When to use it |
|------|--------------|----------------|
| `info` | Loads the files and just **counts** assets by type. Exports nothing. | First thing to run — see what a game contains before extracting. |
| `export` *(default)* | **Converts** each asset to a normal, usable file (see the table below). | The everyday "give me the textures/audio/models" job. |
| `exportRaw` | Writes each asset's **raw serialized bytes** (`.dat`), no conversion. | You want the untouched original data, or a type that doesn't convert. |
| `dump` | Writes each asset's **fields as text/JSON** — the structure and values. | Datamining: read an asset's actual data (stats, config, layout). Best paired with the type tree DB and, for scripts, an assembly folder. |
| `extract` | **Decompresses asset bundles** (`.bundle`, `.unity3d`) into plain assets files. | Unpack packed bundles first, then load the result. |
| `live2d` | Exports **Live2D Cubism** models (model, textures, motions, physics). | 2D "VTuber"-style animated characters. |
| `splitObjects` | Exports **each 3D model object separately** (FBX/glTF/GLB). | Pull individual props/characters out of a scene. |
| `animator` | Exports **Animator assets as rigged models** with their AnimationClips. | Characters/objects **with their animations**. |
| `spine` | Detects **Spine (esotericsoftware)** models and writes the raw Spine files — skeleton (`.json`/`.skel`) + atlas (`.atlas`) + texture pages (`.png`) — into a per-model folder. | 2D skeletal characters made in Spine; re-import the folder into the Spine editor. |

---

## Asset types (`-t`) and what `export` produces

| Type (`-t`) | Output file | What it is / why you'd want it |
|-------------|-------------|--------------------------------|
| `tex2d` (Texture2D, Texture2DArray) | image: **png** (default), or jpg/bmp/tga/webp — or raw `.tex` if conversion is off | Game art: textures, UI, icons, character skins. |
| `sprite` | image (png/…), **cropped** out of its atlas (alpha-mask aware) | Individual 2D sprites already cut from sprite sheets. |
| `audio` | **wav** (from FMOD/FSB), or the original (mp3/ogg/m4a) / `.fsb` | Music, sound effects, voice lines. |
| `video` (VideoClip) | the original video container (e.g. **mp4/webm**) | Cutscenes / in-game video. |
| `movieTexture` | **.ogv** | Legacy (old-Unity) movie textures. |
| `font` | **.ttf** / **.otf** | The game's fonts. |
| `text` (TextAsset) | original extension, else **.txt** / `.bytes` | Config, dialogue, JSON/CSV, arbitrary data blobs. |
| `shader` | **.shader** text (Unity < 2021 only) | Inspect shader source. |
| `monoBehaviour` | **.json** | **The data goldmine** — item/enemy/level/config data defined by the game's scripts. Needs a type tree (embedded, or via assemblies for custom fields). Each JSON starts with the asset's own `m_PathID`, so `m_FileID`/`m_PathID` references between files can be resolved. |
| `mesh` | **.obj** by default, or **.gltf/.glb** with `--model-format` (geometry only) | A single 3D mesh. For rigged/animated models use the model modes instead. |
| `animationClip` | **.json** (one per clip) | **Frame-by-frame 2D animations**: which sprites play, in which order, for how long. See [AnimationClip JSON](#animationclip-json-2d-sprite-animations). For 3D clips baked into models, use `-m animator` instead. |
| *(anything else)* | raw **.dat** | Fallback: the untouched serialized asset. |

Multiple types at once: `-t tex2d,sprite,audio`. Default is "all supported".

Image format: `--image-format png|jpg|bmp|tga|webp`. Audio: `--audio-format wav|none`.

### AnimationClip JSON (2D sprite animations)

`-t animationClip` writes one `<clip>.json` per `AnimationClip` (honours `-g`, `--name-suffix`, `--summary-json`):

```json
{
  "name": "JoybelHandjob_Handjob", "pathId": 8250852320791049747,
  "container": "Assets/Game/.../JoybelHandjob_CG.prefab",
  "sampleRate": 14.0, "stopTime": 0.5714286, "loop": true,
  "spriteCurves": [
    { "path": "Handjob", "attribute": "m_Sprite", "classId": 114,
      "keys": [ { "time": 0.0, "sprite": { "name": "JoybelHandjob_01", "pathId": 1349903282484926705,
                                          "file": "CAB-2177ea66b1aee5b8ae269a57b13f6f95", "pivot": [0.5, 0.5] } } ] }
  ],
  "floatCurves": [
    { "path": "Mouth", "attribute": "m_AnchoredPosition.y", "classId": 224, "keys": [ { "time": 0.0, "value": -7.94 } ] }
  ]
}
```

- `spriteCurves`: every PPtr curve that swaps `Sprite`s — `classId` 212 for a `SpriteRenderer`, 114 for a UI `Image`.
  Each key's sprite carries `name`, `pathId`, source `file` and normalized `pivot`, so it maps to the sprite exported with
  `-t sprite` (`<name>.png`, or `<name> #<pathId>.png` with `--name-suffix pathid`). `sprite` is `null` for a key that
  clears the sprite; `name`/`pivot` are `null` when the sprite's file wasn't loaded (load the whole game folder).
- `floatCurves`: positions, sizes, alpha, colors, active flags… one entry per animated component
  (`m_LocalPosition.x`, `m_Color.a`, `m_IsActive`…). Constant curves get a key at the start and one at `stopTime`.
- `path` is the binding path, resolved from its CRC against the loaded transforms; unresolved paths (and attribute
  names of custom script fields) are written as the CRC in decimal.
- `loop` is the clip's *Loop Time*; `stopTime` its length in seconds. Clips with no sprite curve are still written.
- Sprites must be loadable to be named: point the CLI at the folder holding both the clips and their sprites.

---

## 3D models: FBX vs glTF

The model-producing modes (`animator`, `splitObjects`, and model exports) build a full
model — **mesh + skeleton + skinning + materials/textures + animations**. Pick the
format with `--model-format`:

| `--model-format` | Output | Use |
|------------------|--------|-----|
| `fbx` *(default)* | `.fbx` (via the native FBX library) | Maya/Blender/Unity re-import; the traditional choice. |
| `gltf` | `.gltf` (textures embedded) | Modern, open format; web/Blender friendly. |
| `glb` | `.glb` (single self-contained file) | Same as glTF but one tidy file — easiest to hand around. |

> A plain `mesh` export is just geometry. It defaults to `.obj`, but `--model-format
> gltf|glb` now applies to single meshes too (no skeleton/animation, since a bare Mesh
> has none). Use `animator`/`splitObjects` (or the GUI Model menu) when you want the rig
> and animations too.

### Which animation clips get included

An `animator` export bakes a rigged model **plus animation tracks** into the file. Which
clips are included differs by front-end:

- **GUI — hand-pick clips.** Ctrl-click the Animator **and** the specific AnimationClip(s)
  in the Asset List, then **Export → "Export Animator with selected AnimationClip"** (or
  **Model → "Export selected objects with AnimationClip"**). Only the selected clips are
  bound in. This is the precise, surgical option.
- **CLI — choose a policy, not individual clips**, via `--fbx-animation`:

  | `--fbx-animation` | Clips baked in |
  |-------------------|----------------|
  | `auto` *(default)* | Only the clips **bound to that Animator's controller** (its own set). |
  | `all` | **Every** loaded AnimationClip, bound onto **each** model (can be large/messy). |
  | `skip` | None — model only. |

  Narrow **which animators** (not clips) with `--filter-by-name`. The `--model-format`
  choice (fbx/gltf/glb) carries the animation tracks either way.

---

## Filtering (works with export/dump/info)

- `--filter-by-name <text>` — asset name contains text
- `--filter-by-container <text>` — container/path contains text
- `--filter-by-text <text>` — name **or** container
- `--filter-by-pathid <ids>` — exact PathIDs (a list may start with a negative id: `--filter-by-pathid -243…,723…`, or `--filter-by-pathid=-243…`)
- `--filter-with-regex` — treat the text as a regular expression
- `--filter-exact` — name/container/text filters match whole values instead of substrings (`cs_Prune_L10` no longer also picks `cs_Prune_L100`)

---

## Reading "stripped" games (data that hides its structure)

Some games ship without embedded type trees (recipes). Then `dump` of engine assets and
generic inspection would normally fail. UnityRift now ships a **type tree database**
(`classdata.tpk`, loaded automatically) so those assets read correctly. For a game's
**custom** MonoBehaviour fields you also need the game's code: pass
`--assembly-folder <path-to-Managed>` (or `--il2cpp` for IL2CPP games).

---

## Quick recipes

```bash
# What's in here?
UnityRiftCLI <folder> -m info

# All textures + sprites as PNG
UnityRiftCLI <folder> -t tex2d,sprite --image-format png -o out

# 2D frame-by-frame animations (one JSON per clip) + the sprites they reference
UnityRiftCLI <folder> -t animationClip,sprite --image-format png -g container -o out

# Just the audio, as WAV
UnityRiftCLI <folder> -t audio -o out

# Datamine: dump every MonoBehaviour to JSON (with the game's scripts)
UnityRiftCLI <folder> -m dump -t monoBehaviour --assembly-folder <Managed> -o out

# Characters with animations, as GLB
UnityRiftCLI <folder> -m animator --model-format glb -o out
```
