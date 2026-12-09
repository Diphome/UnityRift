#!/usr/bin/env node
// UnityRiftCLI MCP server (zero-dependency, stdio transport).
//
// Exposes UnityRiftCLI as MCP tools so an agent can run exports, inspect
// asset listings, and read the CLI's own log output. Communicates over
// newline-delimited JSON-RPC 2.0 on stdin/stdout (MCP stdio transport).
//
// Config via environment variables:
//   UNITYRIFT_CLI       Path to UnityRiftCLI.exe or .dll. If it ends in
//                         .dll it is launched via `dotnet`. If unset, the first
//                         existing build output under UnityRiftCLI/bin is used.
//   UNITYRIFT_OUT       Default output folder for exports. If unset, a folder
//                         under the OS temp dir is used.
//   UNITYRIFT_TIMEOUT   Default per-command timeout in seconds (default 300).
//
// Nothing but protocol JSON is ever written to stdout; diagnostics go to stderr.

import { spawn } from "node:child_process";
import { existsSync, readdirSync, statSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, resolve, join, relative, sep } from "node:path";
import { tmpdir } from "node:os";

const __dirname = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(__dirname, "..", "..");

const DEFAULT_TIMEOUT = Number(process.env.UNITYRIFT_TIMEOUT) || 300;
const MAX_OUTPUT_CHARS = 60000;

// ---------------------------------------------------------------------------
// CLI resolution
// ---------------------------------------------------------------------------

function resolveCli() {
  if (process.env.UNITYRIFT_CLI) return process.env.UNITYRIFT_CLI;
  const candidates = [
    "UnityRiftCLI/bin/Release/net9.0/UnityRiftCLI.exe",
    "UnityRiftCLI/bin/Release/net8.0/UnityRiftCLI.exe",
    "UnityRiftCLI/bin/Release/net472/UnityRiftCLI.exe",
    "UnityRiftCLI/bin/Release/net9.0/UnityRiftCLI.dll",
    "UnityRiftCLI/bin/Release/net8.0/UnityRiftCLI.dll",
  ];
  for (const c of candidates) {
    const p = join(repoRoot, ...c.split("/"));
    if (existsSync(p)) return p;
  }
  return null;
}

function defaultOutDir() {
  return process.env.UNITYRIFT_OUT || join(tmpdir(), "unityrift-mcp-exports");
}

// Build the [command, args] pair, handling the .dll (run via dotnet) case.
function cliCommand(cliArgs) {
  const cli = resolveCli();
  if (!cli) {
    throw new Error(
      "UnityRiftCLI not found. Build the CLI first (e.g. dotnet build " +
        "UnityRiftCLI -c Release -f net9.0) or set UNITYRIFT_CLI to its path."
    );
  }
  if (cli.toLowerCase().endsWith(".dll")) return ["dotnet", [cli, ...cliArgs]];
  return [cli, cliArgs];
}

const ANSI = /\x1b\[[0-9;]*m/g;

function clip(text) {
  if (text.length <= MAX_OUTPUT_CHARS) return text;
  return (
    text.slice(0, MAX_OUTPUT_CHARS) +
    `\n\n[...output truncated, ${text.length - MAX_OUTPUT_CHARS} more chars]`
  );
}

// Run the CLI, capturing combined stdout+stderr (that IS the CLI's log stream).
function runCli(cliArgs, timeoutSec) {
  return new Promise((resolvePromise) => {
    let cmd, args;
    try {
      [cmd, args] = cliCommand(cliArgs);
    } catch (e) {
      resolvePromise({ ok: false, error: e.message });
      return;
    }
    const started = Date.now();
    let child;
    try {
      child = spawn(cmd, args, { cwd: repoRoot, windowsHide: true });
    } catch (e) {
      resolvePromise({ ok: false, error: `Failed to launch CLI: ${e.message}` });
      return;
    }

    let out = "";
    const append = (buf) => {
      out += buf.toString();
      if (out.length > MAX_OUTPUT_CHARS * 4) out = out.slice(-MAX_OUTPUT_CHARS * 4);
    };
    child.stdout.on("data", append);
    child.stderr.on("data", append);

    const timer = setTimeout(() => {
      timedOut = true;
      child.kill("SIGKILL");
    }, timeoutSec * 1000);
    let timedOut = false;

    child.on("error", (e) => {
      clearTimeout(timer);
      resolvePromise({ ok: false, error: `CLI process error: ${e.message}` });
    });
    child.on("close", (code) => {
      clearTimeout(timer);
      resolvePromise({
        ok: true,
        exitCode: code,
        timedOut,
        elapsedMs: Date.now() - started,
        output: clip(out.replace(ANSI, "")),
        invocation: [cmd, ...args].join(" "),
      });
    });
  });
}

// ---------------------------------------------------------------------------
// Shared argument builders
// ---------------------------------------------------------------------------

function pushFilters(args, a) {
  if (a.filter_by_name) args.push("--filter-by-name", a.filter_by_name);
  if (a.filter_by_container) args.push("--filter-by-container", a.filter_by_container);
  // "=" form: a list that starts with a negative PathID can't be mistaken for an option.
  if (a.filter_by_pathid) args.push(`--filter-by-pathid=${a.filter_by_pathid}`);
  if (a.filter_by_text) args.push("--filter-by-text", a.filter_by_text);
  if (a.filter_with_regex) args.push("--filter-with-regex");
  if (a.filter_exact) args.push("--filter-exact");
}

function pushCommon(args, a) {
  if (a.asset_types) args.push("-t", a.asset_types);
  if (a.unity_version) args.push("--unity-version", a.unity_version);
  if (a.assembly_folder) args.push("--assembly-folder", a.assembly_folder);
  if (a.typetree_db) args.push("--typetree-db", a.typetree_db);
  if (a.il2cpp) args.push("--il2cpp");
  if (a.log_level) args.push("--log-level", a.log_level);
  if (a.load_all) args.push("--load-all");
  pushFilters(args, a);
}

const il2cppProp = {
  il2cpp: {
    type: "boolean",
    description:
      "IL2CPP game: generate .NET assemblies from GameAssembly.dll/libil2cpp.so + global-metadata.dat " +
      "(auto-detected near the input) with Cpp2IL and use them for custom MonoBehaviour fields. " +
      "Cached after the first run (which takes ~10-60 s and a few GB of RAM).",
  },
};

const typeTreeDbProp = {
  typetree_db: {
    type: "string",
    description:
      "Path to a type tree database (.tpk). Enables reading/dumping assets from " +
      "type-tree-stripped builds. Omit to use the bundled classdata.tpk next to the CLI.",
  },
};

// CLI exit codes: 0 = no asset failed, 2 = some assets failed (the rest was exported; see the "Summary:" lines),
// 1 = fatal error. A partial export is still a usable result, so only 1 (and timeouts) are reported as tool errors.
const EXIT_PARTIAL = 2;

function resultText(r) {
  if (!r.ok) return { content: [{ type: "text", text: `ERROR: ${r.error}` }], isError: true };
  const partial = r.exitCode === EXIT_PARTIAL ? " (partial: some assets failed, see Summary)" : "";
  const header =
    `$ ${r.invocation}\n` +
    `exit=${r.exitCode}${partial}${r.timedOut ? " (TIMED OUT, killed)" : ""} ` +
    `elapsed=${(r.elapsedMs / 1000).toFixed(1)}s\n` +
    "----- output -----\n";
  return {
    content: [{ type: "text", text: header + (r.output || "(no output)") }],
    isError: r.timedOut || (r.exitCode !== 0 && r.exitCode !== EXIT_PARTIAL),
  };
}

// ---------------------------------------------------------------------------
// Tool definitions
// ---------------------------------------------------------------------------

const filterProps = {
  filter_by_name: { type: "string", description: "Filter by asset name (comma/semicolon separated for multiple)." },
  filter_by_container: { type: "string", description: "Filter by container path." },
  filter_by_pathid: { type: "string", description: "Filter by PathID (comma separated)." },
  filter_by_text: { type: "string", description: "Filter by text in name or container." },
  filter_with_regex: { type: "boolean", description: "Treat filter text as a regular expression." },
  filter_exact: { type: "boolean", description: "Name/container/text filters match whole values instead of substrings." },
};

const tools = [
  {
    name: "asset_help",
    description: "Show the full UnityRiftCLI help / option reference.",
    inputSchema: { type: "object", properties: {} },
    handler: async () => resultText(await runCli(["--help"], 30)),
  },
  {
    name: "asset_info",
    description:
      "Load asset file(s)/folder and list how many exportable assets of each type are present " +
      "(CLI '-m info'). Use this to inspect a bundle before exporting.",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Path to an asset file or folder." },
        asset_types: { type: "string", description: "Asset type filter, e.g. 'tex2d,sprite,audio' or 'all'." },
        load_all: { type: "boolean", description: "Load assets of all types (like 'Display all assets')." },
        unity_version: { type: "string", description: "Override Unity version, e.g. '2017.4.39f1'." },
        assembly_folder: { type: "string", description: "Path to the assembly (Managed) folder." },
        ...typeTreeDbProp,
        ...il2cppProp,
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        ...filterProps,
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const args = [a.input_path, "-m", "info"];
      pushCommon(args, a);
      return resultText(await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT));
    },
  },
  {
    name: "asset_export",
    description:
      "Convert and export assets with UnityRiftCLI. Covers export/exportRaw/dump/live2d/" +
      "splitObjects/animator modes. Returns the CLI log; use list_output afterwards to see files.",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Path to an asset file or folder." },
        output_path: { type: "string", description: `Output folder. Default: ${defaultOutDir()}` },
        mode: {
          type: "string",
          enum: ["export", "exportRaw", "dump", "extract", "live2d", "splitObjects", "animator"],
          description: "Working mode (default 'export').",
        },
        asset_types: {
          type: "string",
          description: "Asset type(s), e.g. 'mesh' or 'tex2d,sprite'. 'animationClip' writes one JSON per clip " +
            "(frame-by-frame sprite curves resolved to sprite name/pathId/pivot, plus float curves).",
        },
        group_option: {
          type: "string",
          enum: ["none", "type", "container", "containerFull", "fileName", "sceneHierarchy"],
        },
        filename_format: { type: "string", enum: ["assetName", "assetName_pathID", "pathID"] },
        image_format: { type: "string", enum: ["none", "jpg", "png", "bmp", "tga", "webp"] },
        audio_format: { type: "string", enum: ["none", "wav"] },
        overwrite: { type: "boolean", description: "Overwrite existing files." },
        unity_version: { type: "string" },
        assembly_folder: { type: "string" },
        ...typeTreeDbProp,
        ...il2cppProp,
        max_export_tasks: { type: "integer", description: "Number of parallel export tasks." },
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        load_all: { type: "boolean" },
        extra_args: {
          type: "array",
          items: { type: "string" },
          description: "Extra raw CLI args appended verbatim (escape hatch for uncovered options).",
        },
        ...filterProps,
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-o", out];
      if (a.mode) args.push("-m", a.mode);
      if (a.group_option) args.push("-g", a.group_option);
      if (a.filename_format) args.push("-f", a.filename_format);
      if (a.image_format) args.push("--image-format", a.image_format);
      if (a.audio_format) args.push("--audio-format", a.audio_format);
      if (a.overwrite) args.push("-r");
      if (a.max_export_tasks) args.push("--max-export-tasks", String(a.max_export_tasks));
      pushCommon(args, a);
      if (Array.isArray(a.extra_args)) args.push(...a.extra_args);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok) r.output += `\n\n[output folder: ${out}]`;
      return resultText(r);
    },
  },
  {
    name: "asset_dump",
    description:
      "Dump assets to text (CLI '-m dump'). Best for inspecting object fields, including on " +
      "type-tree-stripped builds when a type tree DB is supplied. For custom MonoBehaviour " +
      "fields also pass assembly_folder (Mono games) or il2cpp: true (IL2CPP games).",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Path to an asset file or folder." },
        output_path: { type: "string", description: `Output folder. Default: ${defaultOutDir()}` },
        asset_types: { type: "string", description: "Asset type(s) to dump, e.g. 'sprite' or 'monoBehaviour'." },
        ...typeTreeDbProp,
        assembly_folder: { type: "string", description: "Path to the assembly (Managed) folder (custom MonoBehaviour fields)." },
        ...il2cppProp,
        unity_version: { type: "string" },
        load_all: { type: "boolean" },
        overwrite: { type: "boolean" },
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        ...filterProps,
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-m", "dump", "-o", out];
      if (a.overwrite) args.push("-r");
      pushCommon(args, a);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok) r.output += `\n\n[output folder: ${out}]`;
      return resultText(r);
    },
  },
  {
    name: "dotnet_list",
    description:
      "List the game's .NET assemblies and their types (CLI '-m dotnet'). Point input_path at the " +
      "game folder, its <Game>_Data folder, the Managed folder, or any asset file inside; the Managed " +
      "folder is auto-detected. Without assembly_filter only game-code assemblies are expanded " +
      "(Unity/System ones are summarised). IL2CPP games are supported: when no Managed folder exists, " +
      "GameAssembly.dll/libil2cpp.so + global-metadata.dat are processed with Cpp2IL into metadata-only " +
      "stub assemblies (cached; first run takes ~10-60 s).",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Game folder, *_Data folder, Managed folder, or an asset file inside the game." },
        assembly_filter: {
          type: "string",
          description: "Restrict to assembly file name(s), e.g. 'Assembly-CSharp.dll' or 'UnityEngine.CoreModule' (comma separated).",
        },
        assembly_folder: { type: "string", description: "Explicit path to the Managed folder (overrides auto-detection)." },
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const args = [a.input_path, "-m", "dotnet"];
      if (a.assembly_filter) args.push("--dotnet-assembly", a.assembly_filter);
      if (a.assembly_folder) args.push("--assembly-folder", a.assembly_folder);
      if (a.log_level) args.push("--log-level", a.log_level);
      return resultText(await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT));
    },
  },
  {
    name: "dotnet_type",
    description:
      "Dump .NET type(s) from the game's assemblies as C#-like class stubs (fields, properties, " +
      "events, methods, nested types; optionally IL of method bodies) (CLI '-m dotnet --dotnet-type'). " +
      "type_name matches the full type name case-insensitively (substring, or regex with use_regex); " +
      "an exact name wins over substring matches. At most 50 types are dumped per call. For IL2CPP games " +
      "the stubs carry [Address(RVA=...)] / [FieldOffset] attributes but no IL (include_il is ignored).",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Game folder, *_Data folder, Managed folder, or an asset file inside the game." },
        type_name: { type: "string", description: "Type name(s) to dump, e.g. 'PlayerController' or 'NSMB.Sound.SoundEffectPlayer' (comma separated)." },
        use_regex: { type: "boolean", description: "Treat type_name as a regular expression." },
        include_il: { type: "boolean", description: "Include IL instruction listings for method bodies." },
        assembly_filter: { type: "string", description: "Restrict the search to assembly file name(s) (comma separated)." },
        assembly_folder: { type: "string", description: "Explicit path to the Managed folder (overrides auto-detection)." },
        to_files: { type: "boolean", description: "Also write each dumped type as a .cs stub under <output_path>/DotNet/<Assembly>/." },
        output_path: { type: "string", description: `Output folder for to_files. Default: ${defaultOutDir()}` },
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path", "type_name"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-m", "dotnet", "--dotnet-type", a.type_name, "-o", out];
      if (a.use_regex) args.push("--filter-with-regex");
      if (a.include_il) args.push("--dotnet-il");
      if (a.to_files) args.push("--dotnet-to-files");
      if (a.assembly_filter) args.push("--dotnet-assembly", a.assembly_filter);
      if (a.assembly_folder) args.push("--assembly-folder", a.assembly_folder);
      if (a.log_level) args.push("--log-level", a.log_level);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok && a.to_files) r.output += `\n\n[output folder: ${out}]`;
      return resultText(r);
    },
  },
  {
    name: "asset_run",
    description:
      "Run UnityRiftCLI with a verbatim argument list. Escape hatch for anything the typed " +
      "tools don't cover. Args are passed directly to the CLI (no shell).",
    inputSchema: {
      type: "object",
      properties: {
        args: { type: "array", items: { type: "string" }, description: "CLI arguments, in order." },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["args"],
    },
    handler: async (a) => resultText(await runCli(a.args, a.timeout_sec || DEFAULT_TIMEOUT)),
  },
  {
    name: "godot_export",
    description:
      "Convert a game's Unity materials to Godot 4 scaffolds (CLI '-m godot'): for each Material it " +
      "writes a .gdshader (shader_type spatial, with render_mode + uniforms + defaults mapped from the " +
      "Unity render states and properties, a best-effort fragment() body, and the original shader as a " +
      "reference block) plus a .tres ShaderMaterial binding the saved values, and exports referenced " +
      "textures to a 'textures' subfolder. Drop the output folder into a Godot project.",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Path to an asset file or folder that contains materials." },
        output_path: { type: "string", description: `Output folder. Default: ${defaultOutDir()}` },
        overwrite: { type: "boolean", description: "Overwrite existing files." },
        unity_version: { type: "string" },
        ...typeTreeDbProp,
        ...il2cppProp,
        ...filterProps,
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-m", "godot", "-o", out];
      if (a.overwrite) args.push("-r");
      if (a.unity_version) args.push("--unity-version", a.unity_version);
      if (a.typetree_db) args.push("--typetree-db", a.typetree_db);
      if (a.il2cpp) args.push("--il2cpp");
      if (a.log_level) args.push("--log-level", a.log_level);
      pushFilters(args, a);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok) r.output += `\n\n[output folder: ${out}]`;
      return resultText(r);
    },
  },
  {
    name: "godot_scripts_export",
    description:
      "Generate Godot 4 GDScript stubs from a game's MonoBehaviours (CLI '-m godotscripts'): one .gd per " +
      "script class with its serialized fields as @export vars (defaults captured from an instance) and " +
      "_ready()/_process() TODOs. Works for Mono (managed assemblies auto-detected, or assembly_folder) and " +
      "IL2CPP (il2cpp: true generates Cpp2IL dummy assemblies). The Unity logic is NOT translated.",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Game folder, *_Data folder, a bundle, or an asset file with MonoBehaviours." },
        output_path: { type: "string", description: `Output folder (stubs go to <output>/scripts). Default: ${defaultOutDir()}` },
        assembly_folder: { type: "string", description: "Path to the Managed folder (Mono). Auto-detected if omitted." },
        ...il2cppProp,
        overwrite: { type: "boolean", description: "Overwrite existing .gd stubs." },
        unity_version: { type: "string" },
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-m", "godotscripts", "-o", out];
      if (a.assembly_folder) args.push("--assembly-folder", a.assembly_folder);
      if (a.il2cpp) args.push("--il2cpp");
      if (a.overwrite) args.push("-r");
      if (a.unity_version) args.push("--unity-version", a.unity_version);
      if (a.log_level) args.push("--log-level", a.log_level);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok) r.output += `\n\n[stubs: ${out}/scripts]`;
      return resultText(r);
    },
  },
  {
    name: "godot_scene_export",
    description:
      "Export a Unity scene/prefab as a Godot 4 project (CLI '-m godotscene'): each mesh root is exported " +
      "as glTF (correct orientation, materials, skinning, animations) and a scene.tscn instances them all " +
      "under a Node3D, with a project.godot so the output folder opens directly in Godot 4. Point input_path " +
      "at a scene file (levelN), a prefab bundle, or the game's *_Data folder.",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Scene/level file, prefab bundle, *_Data folder, or asset file." },
        output_path: { type: "string", description: `Output Godot project folder. Default: ${defaultOutDir()}` },
        attach_plugin: {
          type: "boolean",
          description:
            "Also write a Godot editor plugin that attaches the MonoBehaviour script stubs onto the imported " +
            "glTF nodes automatically when scene.tscn is opened (instead of running attach_scripts.gd by hand).",
        },
        overwrite: { type: "boolean", description: "Re-export existing .glb files." },
        unity_version: { type: "string" },
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-m", "godotscene", "-o", out];
      if (a.attach_plugin) args.push("--godot-attach-plugin");
      if (a.overwrite) args.push("-r");
      if (a.unity_version) args.push("--unity-version", a.unity_version);
      if (a.log_level) args.push("--log-level", a.log_level);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok) r.output += `\n\n[Godot project: ${out} (open in Godot 4, run scene.tscn)]`;
      return resultText(r);
    },
  },
  {
    name: "spine_export",
    description:
      "Detect and export Spine (esotericsoftware) 2D skeletal models (CLI '-m spine'): for each detected " +
      "model it writes the raw Spine files into a per-model subfolder — the skeleton (.json or .skel), the " +
      "atlas (.atlas), and one .png per atlas page named exactly as the atlas references it — ready to " +
      "re-import into the Spine editor. The skeleton and atlas are stored as Unity TextAssets and the pages " +
      "as Texture2Ds; point input_path at the file/bundle (or a folder) that contains them. When the pages " +
      "live in a different bundle than the skeleton/atlas, put both in one folder and pass that folder.",
    inputSchema: {
      type: "object",
      properties: {
        input_path: { type: "string", description: "Path to an asset file or folder that contains the Spine TextAssets and their atlas-page textures." },
        output_path: { type: "string", description: `Output folder (each model goes to <output>/<model>). Default: ${defaultOutDir()}` },
        overwrite: { type: "boolean", description: "Overwrite existing files." },
        unity_version: { type: "string" },
        ...typeTreeDbProp,
        log_level: { type: "string", enum: ["verbose", "debug", "info", "warning", "error"] },
        timeout_sec: { type: "number", description: `Timeout in seconds (default ${DEFAULT_TIMEOUT}).` },
      },
      required: ["input_path"],
    },
    handler: async (a) => {
      const out = a.output_path || defaultOutDir();
      const args = [a.input_path, "-m", "spine", "-o", out];
      if (a.overwrite) args.push("-r");
      if (a.unity_version) args.push("--unity-version", a.unity_version);
      if (a.typetree_db) args.push("--typetree-db", a.typetree_db);
      if (a.log_level) args.push("--log-level", a.log_level);
      const r = await runCli(args, a.timeout_sec || DEFAULT_TIMEOUT);
      if (r.ok) r.output += `\n\n[output folder: ${out}]`;
      return resultText(r);
    },
  },
  {
    name: "list_output",
    description:
      "List files under an export/output folder (recursive) with sizes, so you can verify what an " +
      "export produced. Defaults to the MCP default output folder.",
    inputSchema: {
      type: "object",
      properties: {
        path: { type: "string", description: `Folder to list. Default: ${defaultOutDir()}` },
        max_entries: { type: "integer", description: "Max files to list (default 200)." },
      },
    },
    handler: async (a) => {
      const root = a.path || defaultOutDir();
      const limit = a.max_entries || 200;
      if (!existsSync(root)) {
        return { content: [{ type: "text", text: `Folder does not exist: ${root}` }] };
      }
      const rows = [];
      let total = 0;
      let truncated = false;
      const walk = (dir) => {
        if (rows.length >= limit) {
          truncated = true;
          return;
        }
        let entries;
        try {
          entries = readdirSync(dir, { withFileTypes: true });
        } catch {
          return;
        }
        for (const e of entries) {
          const full = join(dir, e.name);
          if (e.isDirectory()) {
            walk(full);
          } else {
            total++;
            if (rows.length < limit) {
              let size = 0;
              try {
                size = statSync(full).size;
              } catch {}
              rows.push(`${String(size).padStart(10)}  ${relative(root, full).split(sep).join("/")}`);
            } else {
              truncated = true;
            }
          }
        }
      };
      walk(root);
      const head = `${root}\n${total} file(s)${truncated ? ` (showing first ${limit})` : ""}\n`;
      return { content: [{ type: "text", text: head + (rows.join("\n") || "(empty)") }] };
    },
  },
];

const toolMap = new Map(tools.map((t) => [t.name, t]));

const JSON_TYPES = {
  string: (v) => typeof v === "string",
  boolean: (v) => typeof v === "boolean",
  number: (v) => typeof v === "number" && Number.isFinite(v),
  integer: (v) => Number.isInteger(v),
  array: (v) => Array.isArray(v),
  object: (v) => v !== null && typeof v === "object" && !Array.isArray(v),
};

// Checks call arguments against the tool's inputSchema before anything is launched: a missing required argument
// used to reach the CLI as the literal string "undefined" (e.g. `-m info` on <repo>/undefined). Returns an error
// message, or null when the arguments are valid.
function validateArgs(tool, a) {
  const schema = tool.inputSchema || {};
  const props = schema.properties || {};
  const known = Object.keys(props);
  const problems = [];

  const unknown = Object.keys(a).filter((k) => !(k in props));
  for (const k of unknown) {
    const hint = known.find((p) => p.endsWith(`_${k}`) || p.startsWith(`${k}_`));
    problems.push(`unknown argument ${k}${hint ? ` (did you mean ${hint}?)` : ""}`);
  }
  for (const k of schema.required || []) {
    const v = a[k];
    if (v === undefined || v === null || (typeof v === "string" && v.trim() === ""))
      problems.push(`missing required argument ${k}`);
  }
  for (const [k, v] of Object.entries(a)) {
    const p = props[k];
    if (!p || v === undefined || v === null) continue;
    const check = JSON_TYPES[p.type];
    if (check && !check(v)) problems.push(`argument ${k} must be ${p.type === "integer" ? "an" : "a"} ${p.type}`);
    else if (p.enum && !p.enum.includes(v)) problems.push(`argument ${k} must be one of: ${p.enum.join(", ")}`);
    else if (p.type === "array" && p.items?.type && !v.every(JSON_TYPES[p.items.type] || (() => true)))
      problems.push(`argument ${k} must be an array of ${p.items.type}s`);
  }
  if (problems.length === 0) return null;
  return `${tool.name}: ${problems.join("; ")}` + (known.length ? `. Accepted arguments: ${known.join(", ")}` : "");
}

// ---------------------------------------------------------------------------
// JSON-RPC / MCP stdio plumbing
// ---------------------------------------------------------------------------

function send(msg) {
  process.stdout.write(JSON.stringify(msg) + "\n");
}

function reply(id, result) {
  send({ jsonrpc: "2.0", id, result });
}

function replyError(id, code, message) {
  send({ jsonrpc: "2.0", id, error: { code, message } });
}

async function handle(msg) {
  const { id, method, params } = msg;
  switch (method) {
    case "initialize":
      reply(id, {
        protocolVersion: params?.protocolVersion || "2025-06-18",
        capabilities: { tools: {} },
        serverInfo: { name: "unityrift-cli", version: "0.8.0" },
      });
      return;
    case "notifications/initialized":
      return; // notification, no response
    case "ping":
      reply(id, {});
      return;
    case "tools/list":
      reply(id, {
        tools: tools.map((t) => ({
          name: t.name,
          description: t.description,
          inputSchema: t.inputSchema,
        })),
      });
      return;
    case "tools/call": {
      const tool = toolMap.get(params?.name);
      if (!tool) {
        replyError(id, -32602, `Unknown tool: ${params?.name}`);
        return;
      }
      const args = params.arguments || {};
      const invalid = validateArgs(tool, args);
      if (invalid) {
        reply(id, { content: [{ type: "text", text: `ERROR: ${invalid}` }], isError: true });
        return;
      }
      try {
        const result = await tool.handler(args);
        reply(id, result);
      } catch (e) {
        reply(id, { content: [{ type: "text", text: `ERROR: ${e.message}` }], isError: true });
      }
      return;
    }
    default:
      if (id !== undefined) replyError(id, -32601, `Method not found: ${method}`);
  }
}

let buffer = "";
process.stdin.on("data", (chunk) => {
  buffer += chunk.toString();
  let nl;
  while ((nl = buffer.indexOf("\n")) >= 0) {
    const line = buffer.slice(0, nl).trim();
    buffer = buffer.slice(nl + 1);
    if (!line) continue;
    let msg;
    try {
      msg = JSON.parse(line);
    } catch {
      continue;
    }
    handle(msg).catch((e) => process.stderr.write(`handler error: ${e.stack}\n`));
  }
});
process.stdin.on("end", () => process.exit(0));

process.stderr.write(
  `unityrift MCP server ready. CLI=${resolveCli() || "NOT FOUND"} out=${defaultOutDir()}\n`
);
