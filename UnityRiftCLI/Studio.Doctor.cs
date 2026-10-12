using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using UnityRift;
using UnityRiftCLI.Options;
#if NETFRAMEWORK
using UnityRift.PInvoke;
#endif

namespace UnityRiftCLI
{
    internal static partial class Studio
    {
        private sealed class DoctorCheck
        {
            public string Name;
            public bool Ok;
            public string Enables;
            public string Error;
        }

        /// <summary>
        /// "-m doctor": reports which native libraries load on this machine and which export formats are therefore
        /// available, so a pipeline can run one pre-flight check instead of probing file paths. Exit code 0 when
        /// everything is available, 2 when something is missing.
        /// </summary>
        public static int RunDoctor()
        {
            var checks = new List<DoctorCheck>
            {
                Native(FbxNative.LibraryName, "FBX export (--model-format fbx; glTF/GLB do not need it)"),
                Native("Texture2DDecoderNative", "decoding of compressed textures (ETC, ASTC, PVRTC, ATC, Crunch, ...)"),
                Native("fmod", "FMOD audio conversion to wav"),
                Native("ooz", "Oodle-compressed bundles"),
            };

            var tpk = Path.Combine(AppContext.BaseDirectory, "classdata.tpk");
            checks.Add(new DoctorCheck
            {
                Name = "classdata.tpk",
                Ok = File.Exists(tpk),
                Enables = "reading type-tree-stripped files (default --typetree-db)",
                Error = File.Exists(tpk) ? null : $"not found next to the program ({tpk})",
            });
#if NET8_0_OR_GREATER
            checks.Add(new DoctorCheck { Name = "Cpp2IL", Ok = true, Enables = "IL2CPP games (--il2cpp)" });
#else
            checks.Add(new DoctorCheck { Name = "Cpp2IL", Ok = false, Enables = "IL2CPP games (--il2cpp)", Error = "needs the .NET 8+ build of UnityRiftCLI" });
#endif

            bool Has(string name) => checks.First(c => c.Name == name).Ok;
            var formats = new Dictionary<string, string[]>
            {
                ["model"] = Has(FbxNative.LibraryName) ? new[] { "fbx", "gltf", "glb", "obj" } : new[] { "gltf", "glb", "obj" },
                ["image"] = new[] { "png", "jpg", "bmp", "tga", "webp" },
                ["audio"] = Has("fmod") ? new[] { "wav", "native" } : new[] { "native" },
            };

            var version = typeof(Studio).Assembly.GetName().Version?.ToString();
            var rid = $"{RuntimeInformation.OSDescription.Trim()} {RuntimeInformation.ProcessArchitecture}".ToLowerInvariant();
            Console.WriteLine($"UnityRiftCLI {version} | {rid} | {RuntimeInformation.FrameworkDescription}");
            Console.WriteLine($"Program folder: {AppContext.BaseDirectory}");
            Console.WriteLine();
            var width = checks.Max(c => c.Name.Length);
            foreach (var c in checks)
            {
                var status = c.Ok ? "[ok]     ".Color(ColorConsole.BrightGreen) : "[missing]".Color(ColorConsole.BrightRed);
                Console.WriteLine($"  {status} {c.Name.PadRight(width)}  {c.Enables}");
                if (!c.Ok)
                    Console.WriteLine($"            {new string(' ', width)}  {c.Error}");
            }
            Console.WriteLine();
            foreach (var f in formats)
                Console.WriteLine($"  {f.Key,-6} formats: {string.Join(", ", f.Value)}");

            var exitCode = checks.All(c => c.Ok) ? ExportReport.ExitOk : ExportReport.ExitPartial;
            if (!string.IsNullOrEmpty(CLIOptions.o_summaryJson.Value))
            {
                var report = new
                {
                    tool = "UnityRiftCLI",
                    version,
                    os = RuntimeInformation.OSDescription.Trim(),
                    arch = RuntimeInformation.ProcessArchitecture.ToString(),
                    runtime = RuntimeInformation.FrameworkDescription,
                    programFolder = AppContext.BaseDirectory,
                    checks = checks.Select(c => new { name = c.Name, ok = c.Ok, enables = c.Enables, error = c.Error }),
                    formats,
                    exitCode,
                };
                var path = CLIOptions.o_summaryJson.Value;
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(path, JsonConvert.SerializeObject(report, Formatting.Indented));
            }
            return exitCode;
        }

        private static DoctorCheck Native(string name, string enables)
        {
            var check = new DoctorCheck { Name = name, Enables = enables };
            if (name == FbxNative.LibraryName)
            {
                check.Ok = FbxNative.TryLoad(out check.Error);
                return check;
            }
            try
            {
#if NETFRAMEWORK
                DllLoader.PreloadDll(name);
#else
                // Same resolution as the [DllImport]s: app folder, then runtimes/<rid>/native via the deps.json.
                NativeLibrary.Load(name, typeof(Studio).Assembly, null);
#endif
                check.Ok = true;
            }
            catch (Exception ex)
            {
                check.Error = ex.Message;
            }
            return check;
        }
    }
}
