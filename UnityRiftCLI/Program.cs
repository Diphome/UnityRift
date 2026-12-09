using UnityRift;
using UnityRiftCLI.Options;
using System;

namespace UnityRiftCLI
{
    class Program
    {
        public static void Main(string[] args)
        {
            CLIOptions.ParseArgs(args);
            if (CLIOptions.isParsed)
            {
                CLIRun();
            }
            else if (CLIOptions.f_displayHelp.Value)
            {
                CLIOptions.ShowHelp();
            }
            else
            {
                Console.WriteLine();
                CLIOptions.ShowHelp(showUsageOnly: true);
                Environment.ExitCode = ExportReport.ExitFatal;
            }
        }

        private static void CLIRun()
        {
            var cliLogger = new CLILogger();
            Logger.Default = cliLogger;
            if (CLIOptions.o_workMode.Value == WorkMode.Doctor)
            {
                Environment.ExitCode = Studio.RunDoctor();
                return;
            }
            Studio.ApplyLoaderOptions();
            CLIOptions.ShowCurrentOptions();
            // AssetsManager empties CLIOptions.inputPathList while loading; keep a copy for the summary.
            var inputs = new System.Collections.Generic.List<string>(CLIOptions.inputPathList);

            try
            {
                if (CLIOptions.o_workMode.Value == WorkMode.Extract)
                {
                    Studio.ExtractBundles();
                }
                else if (CLIOptions.o_workMode.Value == WorkMode.DotNet)
                {
                    Studio.ShowDotNetClasses();
                }
                else if (!CheckFbxNative())
                {
                    ExportReport.Fatal($"FBX export needs the native library '{FbxNative.LibraryName}', which could not be loaded");
                }
                else if (!Studio.LoadAssets())
                {
                    ExportReport.Fatal("No Unity file could be loaded from the input path");
                }
                else
                {
                    Studio.LoadIl2CppAssembliesIfRequested();
                    Studio.ParseAssets();
                    if (CLIOptions.filterBy != FilterBy.None)
                    {
                        Studio.Filter();
                    }
                    if (CLIOptions.o_exportAssetList.Value != ExportListType.None)
                    {
                        Studio.ExportAssetList();
                    }
                    switch (CLIOptions.o_workMode.Value)
                    {
                        case WorkMode.Info:
                            Studio.ShowExportableAssetsInfo();
                            break;
                        case WorkMode.Live2D:
                            Studio.ExportLive2D();
                            break;
                        case WorkMode.SplitObjects:
                            Studio.ExportSplitObjects();
                            break;
                        case WorkMode.Animator:
                            Studio.ExportAnimator();
                            break;
                        case WorkMode.Godot:
                            Studio.ExportGodotMaterials();
                            break;
                        case WorkMode.GodotScene:
                            Studio.ExportGodotScene();
                            break;
                        case WorkMode.GodotScripts:
                            Studio.ExportGodotScripts();
                            break;
                        case WorkMode.Spine:
                            Studio.ExportSpine();
                            break;
                        default:
                            Studio.ExportAssets();
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex.ToString());
                ExportReport.Fatal(ex.Message);
            }
            finally
            {
                // One line per kind of failure instead of having to scrape [Error] lines, plus the exit code policy:
                // 0 = no asset failed, 2 = some assets failed, 1 = fatal error.
                ExportReport.PrintSummary();
                if (!string.IsNullOrEmpty(CLIOptions.o_summaryJson.Value))
                {
                    try
                    {
                        ExportReport.WriteJson(CLIOptions.o_summaryJson.Value, CLIOptions.o_workMode.Value.ToString().ToLowerInvariant(),
                            inputs, CLIOptions.o_outputFolder.Value);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Could not write the summary to \"{CLIOptions.o_summaryJson.Value}\": {ex.Message}");
                    }
                }
                Environment.ExitCode = ExportReport.ExitCode;
                Studio.Clear();
                cliLogger.LogToFile(LoggerEvent.Verbose, "---Program ended---");
            }
        }

        // FBX output (animator / split-objects modes with --model-format fbx) needs the native FBX library. Check it once,
        // before loading any asset, instead of failing every model with its own DllNotFoundException stack trace.
        private static bool CheckFbxNative()
        {
            var mode = CLIOptions.o_workMode.Value;
            if (CLIOptions.o_modelFormat.Value != ModelFormat.Fbx || (mode != WorkMode.Animator && mode != WorkMode.SplitObjects))
                return true;
            if (FbxNative.TryLoad(out var error))
                return true;

            Logger.Error($"FBX export needs the native library '{FbxNative.LibraryName}', which could not be loaded: {error}");
            Logger.Info("Use \"--model-format glb\" or \"--model-format gltf\" (no native library needed), or build/restore the FBX native " +
                "(UnityRiftFBXNative.vcxproj, or the prebuilt copy in UnityRiftCLI/Libraries/<rid>). " +
                "\"-m doctor\" lists which native libraries load.");
            return false;
        }
    }
}
