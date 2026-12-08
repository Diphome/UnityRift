## UnityRiftCLI
CLI version of UnityRift.
- Supported asset types for export: `Texture2D`, `Texture2DArray`, `Sprite`, `TextAsset`, `MonoBehaviour`, `Font`, `Shader`, `MovieTexture`, `AudioClip`, `VideoClip`, `Mesh`, `Animator`.

### Usage
```
Usage: UnityRiftCLI <input path to asset file(s)/folder> [-m, --mode <value>]
                      [-t, --asset-type <value(s)>] [-g, --group-option <value>]
                      [-f, --filename-format <value>] [--name-suffix <value>]
                      [-o, --output <path>] [-r, --overwrite-existing]
                      [-h, --help] [--log-level <value>]
                      [--log-output <value>] [--summary-json <path>]
                      [--image-format <value>] [--audio-format <value>]
                      [--sprite-canvas] [--l2d-group-option <value>]
                      [--l2d-motion-mode <value>] [--l2d-search-by-filename]
                      [--l2d-smooth-motions] [--model-format]
                      [--fbx-scale-factor <value>] [--fbx-bone-size <value>]
                      [--fbx-animation] [--fbx-uvs-as-diffuse]
                      [--fbx-ascii-format] [--skip-empty-animators]
                      [--filter-by-name <text>] [--filter-by-container <text>]
                      [--filter-by-pathid <text>] [--filter-by-text <text>]
                      [--filter-with-regex] [--filter-exclude-mode]
                      [--filter-exact] [--only-failed <path>]
                      [--blockinfo-comp <value>] [--block-comp <value>]
                      [--max-export-tasks <value>] [--export-asset-list <value>]
                      [--il2cpp] [--godot-attach-plugin]
                      [--assembly-folder <path>] [--strip-path-prefix <path>]
                      [--typetree-db <path>] [--unity-version <text>]
                      [--decompress-to-disk] [--not-restore-extension]
                      [--ignore-typetree] [--raw-array]
                      [--load-all] [--dotnet-type <text>]
                      [--dotnet-assembly <text>] [--dotnet-il]
                      [--dotnet-to-files] [--dotnet-export-dll]


General Options:
  -m, --mode <value>            Specify working mode
                                <Value: extract | export(default) | exportRaw | dump | info | live2d |
                                splitObjects | animator | dotnet | godot | spine>
                                Extract - Extract(Decompress) asset bundles
                                Export - Convert and export assets
                                ExportRaw - Export raw assets
                                Dump - Generate json dumps of loaded asset
                                Info - Load file(s) and show the number of available for export assets
                                Live2D - Export Live2D Cubism models
                                SplitObjects - Export all model objects (split) (fbx)
                                Animator - Export Animator assets (fbx)
                                DotNet - Browse the game's .NET assemblies (list types / dump C#-like class stubs)
                                Godot - Convert materials to Godot 4 scaffolds (.gdshader + .tres) with their textures
                                GodotScene - Export the scene as glTF model(s) + a Godot 4 scene (.tscn) that instances them
                                GodotScripts - Generate Godot GDScript stubs from MonoBehaviours (class + serialized fields; Mono & IL2CPP)
                                Spine - Detect and export Spine (esotericsoftware) models (skeleton + atlas + texture pages)
                                Doctor - Check which native libraries load and which export formats are available (no input path)
                                Example: "-m info"

  -t, --asset-type <value(s)>   Specify asset type(s) to export
                                <Value(s): tex2d, tex2dArray, sprite, textAsset, monoBehaviour, font, shader
                                movieTexture, audio, video, mesh, animationClip | all(default)>
                                All - Export all asset types listed in the values
                                AnimationClip - One JSON per clip: sprite-swap curves (frame-by-frame 2D) and float curves
                                *To specify multiple asset types, write them separated by ',' or ';' without spaces
                                Examples: "-t sprite" or "-t tex2d,sprite,audio" or "-t tex2d;sprite;font"

  -g, --group-option <value>    Specify the way in which exported assets should be grouped
                                <Value: none | type | container(default) | containerFull | fileName | sceneHierarchy>
                                None - Do not group exported assets
                                Type - Group exported assets by type name
                                Container - Group exported assets by container path
                                ContainerFull - Group exported assets by full container path (e.g. with prefab name)
                                SceneHierarchy - Group exported assets by their node path in scene hierarchy
                                FileName - Group exported assets by source file name
                                Example: "-g containerFull"

  -f, --filename-format <value> Specify the file name format for exported assets
                                <Value: assetName(default) | assetName_pathID | pathID>
                                AssetName - Asset file names will look like "assetName.extension"
                                AssetName_pathID - Asset file names will look like "assetName @pathID.extension"
                                PathID - Asset file names will look like "pathID.extension"
                                Example: "-f assetName_pathID"

  --name-suffix <value>         Specify how assets that share a name in the same output folder are told apart
                                <Value: index(default) | pathid>
                                Index - The first keeps its name, the others get "_#<load index>" (changes when other assets change)
                                PathID - All of them get " #<PathID>": the same object keeps the same file name across
                                re-extractions and versions of the game, so exports can be merged file by file
                                Example: "--name-suffix pathid"

  -o, --output <path>           Specify path to the output folder
                                If path isn't specified, 'ASExport' folder will be created in the program's work folder

  -r, --overwrite-existing      (Flag) If specified, Studio will overwrite existing files during asset export/dump

  -h, --help                    Display help and exit

Logger Options:
  --log-level <value>           Specify the log level
                                <Value: verbose | debug | info(default) | warning | error>
                                Example: "--log-level warning"

  --log-output <value>          Specify the log output
                                <Value: console(default) | file | both>
                                Example: "--log-output both"
  --summary-json <path>         Write a machine-readable run summary: exported/skipped/failed counts per asset type,
                                failures grouped by exception (with the failed assets), skip reasons and the exit code.
                                Exit codes: 0 = no asset failed, 2 = some assets failed or files could not be loaded, 1 = fatal error.
                                Example: "--summary-json out/summary.json"


Convert Options:
  --image-format <value>        Specify the format for converting image assets
                                <Value: none | jpg | png(default) | bmp | tga | webp>
                                None - Do not convert images and export them as texture data (.tex)
                                Example: "--image-format jpg"

  --audio-format <value>        Specify the format for converting FMOD audio assets
                                <Value: none | wav(default)>
                                None - Do not convert FMOD audios and export them in their own format
                                Example: "--audio-format wav"
  --sprite-canvas               (Flag) If specified, sprites are exported at their full authored
                                size (m_Rect) with transparent padding, instead of just the cropped region

Live2D Options:
  --l2d-group-option <value>    Specify the way in which exported models should be grouped
                                <Value: container(default) | fileName | modelName>
                                Container - Group exported models by container path
                                FileName - Group exported models by source file name
                                ModelName - Group exported models by model name
                                Example: "--l2d-group-option modelName"

  --l2d-motion-mode <value>     Specify Live2D motion export mode
                                <Value: monoBehaviour(default) | animationClip>
                                MonoBehaviour - Try to export motions from MonoBehaviour Fade motions
                                If no Fade motions are found, the AnimationClip method will be used
                                AnimationClip - Try to export motions using AnimationClip assets
                                Example: "--l2d-motion-mode animationClip"

  --l2d-search-by-filename      (Flag) If specified, Studio will search for model-related Live2D assets by file name
                                rather than by container
                                (Preferred option if all l2d assets of a single model are stored in a single file
                                or containers are obfuscated)

  --l2d-smooth-motions          (Flag) If specified, Linear motion segments will be calculated as Bezier segments
                                (May help if the exported motions look jerky/not smooth enough)

FBX Options:
  --model-format                Specify the export format for 3D models
                                (applies to Animator, SplitObjects, Mesh and model exports)
                                <Value: fbx(default) | gltf | glb>
                                Fbx - Export models as FBX (uses the native FBX library)
                                Gltf - Export models as glTF 2.0 (.gltf, textures embedded)
                                Glb - Export models as binary glTF 2.0 (.glb, single file)
                                Example: "--model-format glb"

  --fbx-scale-factor <value>    Specify the FBX Scale Factor
                                <Value: float number from 0 to 100 (default=1)>
                                Example: "--fbx-scale-factor 50"

  --fbx-bone-size <value>       Specify the FBX Bone Size
                                <Value: integer number from 0 to 100 (default=10)>
                                Example: "--fbx-bone-size 10"

  --fbx-animation               Specify the FBX animation export mode
                                <Value: auto(default) | skip | all>
                                Auto - Search for model-related animations and export model with them
                                Skip - Don't export animations
                                All - Try to bind all loaded animations to each loaded model
                                Example: "--fbx-animation skip"

  --fbx-uvs-as-diffuse          (Flag) If specified, Studio will export all UVs as Diffuse maps.
                                Can be useful if you cannot find some UVs after exporting (e.g. in Blender)
                                (But can also cause some bugs with UVs)
  --fbx-ascii-format            (Flag) If specified, Studio will export FBX in ASCII format.
                                If not specified, Binary format will be used
  --skip-empty-animators        (Flag) For "-m animator" with FBX: skip Animators that have no renderable mesh (UI elements,
                                2D sprite rigs) instead of writing a model file with just a node tree; they are counted as skipped.
                                With glTF/GLB such Animators are always skipped (the file would be empty)


Filter Options:
  --filter-by-name <text>       Specify the name or regexp by which assets should be filtered
                                *To specify multiple names write them separated by ',' or ';' without spaces
                                Example: "--filter-by-name char" or "--filter-by-name char,bg"

  --filter-by-container <text>  Specify the container or regexp by which assets should be filtered
                                *To specify multiple containers write them separated by ',' or ';' without spaces
                                Example: "--filter-by-container arts" or "--filter-by-container arts,icons"

  --filter-by-pathid <text>     Specify the PathID(s) by which assets should be filtered (exact match)
                                *To specify multiple PathIDs write them separated by ',' or ';' without spaces
                                *A list may start with a negative PathID; the '=' form also works
                                Example: "--filter-by-pathid -2430306240205277265,7238605633795851352" or "--filter-by-pathid=-2430306240205277265"

  --filter-by-text <text>       Specify the text or regexp by which assets should be filtered
                                Looks for assets that contain the specified text in their names or containers
                                *To specify multiple values write them separated by ',' or ';' without spaces
                                Example: "--filter-by-text portrait" or "--filter-by-text portrait,art"

  --filter-with-regex           (Flag) If specified, the filter options will handle the specified text
                                as a regular expression (doesn't apply to --filter-by-pathid)
  --filter-exclude-mode         (Flag) If specified, the filter options will work as an exclusion
                                (i.e. assets that match the filter conditions will be excluded)
  --filter-exact                (Flag) If specified, --filter-by-name/--filter-by-container/--filter-by-text match
                                whole values (case-insensitive) instead of values that contain the text
  --only-failed <path>          Export only the assets that failed in a previous run, read from its --summary-json file
                                (matched by source file and PathID), into the same layout. Use the same options as that run;
                                with "--name-suffix pathid" the file names are guaranteed to be the same.
                                Example: "-m animator --only-failed out/summary.json"


Advanced Options:
  --blockinfo-comp <value>      Specify the compression type of bundle's blockInfo data
                                <Value: auto(default) | zstd | oodle | lz4 | lzma>
                                Auto - Use compression type specified in an asset bundle
                                Zstd - Try to decompress as zstd archive
                                Oodle - Try to decompress as oodle archive
                                Lz4 - Try to decompress as lz4/lz4hc archive
                                Lzma - Try to decompress as lzma archive
                                Example: "--blockinfo-comp lz4"

  --block-comp <value>          Specify the compression type of bundle's block data
                                <Value: auto(default) | zstd | oodle | lz4 | lzma>
                                Auto - Use compression type specified in an asset bundle
                                Zstd - Try to decompress as zstd archive
                                Oodle - Try to decompress as oodle archive
                                Lz4 - Try to decompress as lz4/lz4hc archive
                                Lzma - Try to decompress as lzma archive
                                Example: "--block-comp zstd"

  --max-export-tasks <value>    Specify the number of parallel tasks for asset export
                                <Value: integer number from 1 to max number of cores (default=max)>
                                Max - Number of cores in your CPU
                                Example: "--max-export-tasks 8"

  --export-asset-list <value>   Specify the format in which you want to export asset list
                                <Value: none(default) | xml | json>
                                None - Do not export asset list
                                Example: "--export-asset-list xml" or "--export-asset-list json"

  --il2cpp                      (Flag) Generate .NET assemblies from the game's IL2CPP binary (GameAssembly.dll / libil2cpp.so +
                                global-metadata.dat, auto-detected near the input) with Cpp2IL and use them like --assembly-folder
                                (custom MonoBehaviour fields, .NET class browsing). Results are cached. Requires the .NET 8+ build.
                                Implied by "-m dotnet" when no Managed folder is found.
                                Example: "-m dump -t monoBehaviour --il2cpp"

  --godot-attach-plugin         (Flag) For "-m godotscene": also write a Godot editor plugin that attaches the
                                MonoBehaviour script stubs onto the imported glTF nodes automatically when scene.tscn is opened
                                (instead of running attach_scripts.gd by hand).
                                Example: "-m godotscene --godot-attach-plugin"

  --assembly-folder <path>      Specify the path to the assembly folder

  --strip-path-prefix <path>    Specify a path prefix to be stripped from exported asset container paths
                                (applies to the ContainerPath / ContainerPathFull group options)
                                Example: "--strip-path-prefix assets/models/char/"

  --typetree-db <path>          Specify the path to a type tree database (.tpk) file
                                Enables reading/dumping assets from type-tree-stripped files.
                                If not specified, a bundled 'classdata.tpk' next to the program is used when present.

  --unity-version <text>        Specify Unity version
                                Example: "--unity-version 2017.4.39f1"

  --decompress-to-disk          (Flag) If not specified, only bundles larger than 2GB will be decompressed to disk
                                instead of RAM

  --not-restore-extension       (Flag) If specified, Studio will not try to use/restore original TextAsset extension,
                                and will just export all TextAssets with the ".txt" extension

  --ignore-typetree             (Flag) If specified, Studio will not try to parse assets at load time
                                using their type tree

  --raw-array                   (Flag) If specified, Studio will try to extract raw byte array from MonoBehaviour assets
                                (Only for ExportRaw mode)

  --load-all                    (Flag) If specified, Studio will load assets of all types
                                (Only for Dump, Info and ExportRaw modes)

DotNet Options:
  --dotnet-type <text>          Specify the .NET type name(s) (or regexp with --filter-with-regex) to dump as C#-like stubs
                                Matched against the full type name (Namespace.Type), case-insensitive substring.
                                If omitted, only the list of assemblies and types is shown.
                                *To specify multiple names write them separated by ',' or ';' without spaces
                                Example: "-m dotnet --dotnet-type PlayerController"

  --dotnet-assembly <text>      Restrict the .NET listing/dump to the specified assembly file name(s)
                                *To specify multiple names write them separated by ',' or ';' without spaces
                                Example: "-m dotnet --dotnet-assembly Assembly-CSharp.dll"

  --dotnet-il                   (Flag) Include IL instruction listings of method bodies in .NET type dumps

  --dotnet-to-files             (Flag) Write .NET types as .cs stub files into <output>/DotNet/<Assembly>/<Namespace>/
                                With --dotnet-type: the matching types. Without it: every type of the selected assemblies
                                Example: "-m dotnet --dotnet-to-files --dotnet-assembly Assembly-CSharp"

  --dotnet-export-dll           (Flag) Copy the loaded assembly files (.dll) into <output>/DotNet/Assemblies
                                (e.g. to keep the dummy assemblies generated from an IL2CPP binary)
```

### Exit codes and run summary

Every run ends with a `Summary:` line (exported / skipped / failed) followed by one line per kind of failure, grouped by
exception type, instead of one stack trace per asset (full traces go to the log file, or to the console with
`--log-level debug`). Skips (file already exists, empty dynamic font textures, nothing to extract) are not failures.

| Exit code | Meaning |
|---|---|
| `0` | No asset failed (some may have been skipped) |
| `2` | Partial failure: some assets failed, or some input files could not be loaded; the rest was exported |
| `1` | Fatal error: invalid arguments, nothing could be loaded, missing native library for the requested format, crash |

`--summary-json <path>` writes the same information for scripts: totals and counts per asset type, failures grouped by
exception and message (with every failed asset's type, name and source file), skip reasons, input files that could not
be loaded (`unreadableFiles`, grouped by reason; e.g. a stripped Unity version without `--unity-version`), and the exit code.
An unreadable file no longer stops the load: the next files are still loaded.

### Checking the installation

```
UnityRiftCLI -m doctor [--summary-json doctor.json]
```

Lists which native libraries load on this machine (UnityRiftFBXNative, Texture2DDecoderNative, fmod, ooz),
whether `classdata.tpk` and Cpp2IL (`--il2cpp`) are available, and the export formats that follow. It needs no input path.
Exit code `0` when everything is available, `2` when something is missing. glTF/GLB model export needs no native library.
