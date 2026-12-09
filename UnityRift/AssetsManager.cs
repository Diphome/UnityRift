using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityRift.CustomOptions;
using UnityRift.CustomOptions.Asmo;
using static UnityRift.ImportHelper;

namespace UnityRift
{
    public class AssetsManager
    {
        public bool LoadViaTypeTree = true;
        public bool MeshLazyLoad = true;
        // Upper bound on threads used to read assets. Files that share one underlying
        // stream (e.g. all serialized files inside a bundle) are always read on one
        // thread; independent files/bundles are read concurrently. 0 = processor count.
        public int MaxReadThreads = 0;
        // Optional external type-tree database (TPK). When set, objects from
        // type-tree-stripped files get a DB-provided tree so they can be read/dumped.
        public TypeTreeDatabase TypeTreeDb;
        public ImportOptions Options = new ImportOptions();
        public readonly List<Action<OptionsFile>> OptionLoaders = new List<Action<OptionsFile>>();
        public readonly List<SerializedFile> AssetsFileList = new List<SerializedFile>();

        internal Dictionary<string, int> assetsFileIndexCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal ConcurrentDictionary<string, BinaryReader> resourceFileReaders = new ConcurrentDictionary<string, BinaryReader>(StringComparer.OrdinalIgnoreCase);

        private readonly List<string> importFiles = new List<string>();
        private readonly HashSet<ClassIDType> filteredAssetTypesList = new HashSet<ClassIDType>();
        private readonly HashSet<string> importFilesHash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> noexistFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> assetsFileListHash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// When true, a file that can't be read (NotSupportedException: stripped Unity version, unsupported format...) is
        /// recorded in <see cref="UnreadableFiles"/> and loading goes on with the next file, instead of stopping there.
        /// </summary>
        public bool ContinueOnUnreadableFile;
        public readonly List<(string Path, string Reason)> UnreadableFiles = new List<(string Path, string Reason)>();

        public AssetsManager()
        {
            OptionLoaders.Add(LoadImportOptions);
        }

        public void LoadTypeTreeDatabase(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    Logger.Warning($"Type tree database not found: \"{path}\"");
                    return;
                }
                TypeTreeDb = TypeTreeDatabase.Load(path);
                Logger.Info($"Loaded type tree database \"{Path.GetFileName(path)}\"");
            }
            catch (Exception e)
            {
                Logger.Warning($"Failed to load type tree database \"{path}\": {e.Message}");
                TypeTreeDb = null;
            }
        }

        public void SetAssetFilter(params ClassIDType[] classIDTypes)
        {
            filteredAssetTypesList.UnionWith(new[]
            {
                ClassIDType.AssetBundle,
                ClassIDType.ResourceManager,
                ClassIDType.GameObject,
                ClassIDType.Transform,
                ClassIDType.RectTransform,
            });

            if (classIDTypes.Contains(ClassIDType.MonoBehaviour))
            {
                filteredAssetTypesList.Add(ClassIDType.MonoScript);
            }
            if (classIDTypes.Contains(ClassIDType.Sprite))
            {
                filteredAssetTypesList.Add(ClassIDType.Texture2D);
                filteredAssetTypesList.Add(ClassIDType.SpriteAtlas);
            }
            if (classIDTypes.Contains(ClassIDType.Animator))
            {
                filteredAssetTypesList.Add(ClassIDType.AnimatorController);
                filteredAssetTypesList.Add(ClassIDType.AnimatorOverrideController);
                filteredAssetTypesList.Add(ClassIDType.Animation);
                filteredAssetTypesList.Add(ClassIDType.AnimationClip);
                filteredAssetTypesList.Add(ClassIDType.Avatar);
                filteredAssetTypesList.Add(ClassIDType.Material);
                filteredAssetTypesList.Add(ClassIDType.MeshFilter);
                filteredAssetTypesList.Add(ClassIDType.MeshRenderer);
                filteredAssetTypesList.Add(ClassIDType.SkinnedMeshRenderer);
            }
            if (classIDTypes.Contains(ClassIDType.AnimationClip))
            {
                filteredAssetTypesList.Add(ClassIDType.Sprite); //sprite-swap curves resolve to their sprites
            }
            if (classIDTypes.Contains(ClassIDType.AnimatorController))
            {
                filteredAssetTypesList.Add(ClassIDType.Animator);
                filteredAssetTypesList.Add(ClassIDType.AnimatorOverrideController);
            }

            filteredAssetTypesList.UnionWith(classIDTypes);
        }

        public void SetAssetFilter(List<ClassIDType> classIDTypeList)
        {
            SetAssetFilter(classIDTypeList.ToArray());
        }

        public void LoadFilesAndFolders(params string[] paths)
        {
            LoadFilesAndFolders(out _, paths.ToList());
        }

        public void LoadFilesAndFolders(out string parentPath, params string[] paths)
        {
            LoadFilesAndFolders(out parentPath, paths.ToList());
        }

        public void LoadFilesAndFolders(out string parentPath, List<string> pathList)
        {
            var fileList = new List<string>();
            var filesInPath = false;
            parentPath = "";
            foreach (var path in pathList)
            {
                var fullPath = Path.GetFullPath(path);
                if (Directory.Exists(fullPath))
                {
                    var parent = Directory.GetParent(fullPath)?.FullName;
                    if (!filesInPath && (parentPath == "" || parentPath?.Length > parent?.Length))
                    {
                        parentPath = parent;
                    }
                    MergeSplitAssets(fullPath, true);
                    fileList.AddRange(Directory.GetFiles(fullPath, "*.*", SearchOption.AllDirectories));
                }
                else if (File.Exists(fullPath))
                {
                    parentPath = Path.GetDirectoryName(fullPath);
                    fileList.Add(fullPath);
                    filesInPath = true;
                }
            }
            if (filesInPath)
            {
                MergeSplitAssets(parentPath);
            }
            LoadOptionFiles(fileList);
            
            var toReadFile = ProcessingSplitFiles(fileList);
            fileList.Clear();
            pathList.Clear();

            Load(toReadFile);
        }

        private void Load(string[] files)
        {
            foreach (var file in files)
            {
                importFiles.Add(file);
                importFilesHash.Add(Path.GetFileName(file));
            }

            ChooseDecompressionMode(files);
            Progress.Reset();
            var swLoad = System.Diagnostics.Stopwatch.StartNew();
            //use a for loop because list size can change
            for (var i = 0; i < importFiles.Count; i++)
            {
                if (LoadFile(importFiles[i]))
                {
                    Progress.Report(i + 1, importFiles.Count);
                }
                else if (!ContinueOnUnreadableFile)
                {
                    break;
                }
            }

            importFiles.Clear();
            importFilesHash.Clear();
            noexistFiles.Clear();
            assetsFileListHash.Clear();
            if (AssetsFileList.Count == 0)
                return;
            Logger.Debug($"Loaded {AssetsFileList.Count} file(s) in {swLoad.ElapsedMilliseconds} ms");

            var swRead = System.Diagnostics.Stopwatch.StartNew();
            ReadAssets();
            Logger.Debug($"Read assets in {swRead.ElapsedMilliseconds} ms");
            var swProcess = System.Diagnostics.Stopwatch.StartNew();
            ProcessAssets();
            Logger.Debug($"Processed assets in {swProcess.ElapsedMilliseconds} ms");
        }

        private bool LoadFile(string fullName)
        {
            var reader = new FileReader(fullName);
            return LoadFile(reader);
        }

        // RAM-mode decompression is fastest but keeps every decompressed bundle resident for
        // the session: measured on a 6.4 GB game it held 23.6 GB, versus 6.9 GB with disk
        // mode for only ~8% more load time. So unless the user forced disk mode, estimate
        // the resident cost from the on-disk size and switch to disk mode for this load
        // when it would take a real share of physical memory. Bundles typically inflate
        // 3-4x when decompressed; use 4x and allow up to a quarter of physical RAM (RAM mode
        // only saves ~2 s on a 24 s load, so it is not worth tens of GB).
        private void ChooseDecompressionMode(string[] files)
        {
            var bundleOptions = Options.BundleOptions;
            bundleOptions.DecompressToDiskAuto = false;
            if (bundleOptions.DecompressToDisk)
                return;

            long totalBytes = 0;
            foreach (var file in files)
            {
                try { totalBytes += new FileInfo(file).Length; } catch { /* unreadable: ignore */ }
            }
            var physical = TotalPhysicalMemory();
            if (physical <= 0 || totalBytes <= 0)
                return;

            const long inflation = 4;
            var estimated = totalBytes * inflation;
            if (estimated > physical / 4)
            {
                bundleOptions.DecompressToDiskAuto = true;
                Logger.Info($"Large project ({totalBytes / (1024 * 1024)} MB on disk, ~{estimated / (1024 * 1024 * 1024)} GB if decompressed in RAM, {physical / (1024 * 1024 * 1024)} GB physical): decompressing bundles to disk for this load.");
            }
        }

        private static long TotalPhysicalMemory()
        {
#if NETCOREAPP3_0_OR_GREATER || NET5_0_OR_GREATER
            try { return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch { return 0; }
#else
            return 0; // policy disabled on .NET Framework; the manual option still works
#endif
        }

        private bool LoadFile(FileReader reader, bool fromZip = false)
        {
            if (reader == null)
                return false;

            switch (reader.FileType)
            {
                case FileType.AssetsFile:
                    return LoadAssetsFile(reader, fromZip);
                case FileType.BundleFile:
                    return LoadBundleFile(reader);
                case FileType.WebFile:
                    LoadWebFile(reader);
                    break;
                case FileType.GZipFile:
                    LoadFile(DecompressGZip(reader));
                    break;
                case FileType.BrotliFile:
                    LoadFile(DecompressBrotli(reader));
                    break;
                case FileType.ZipFile:
                    LoadZipFile(reader);
                    break;
                case FileType.ResourceFile when !fromZip:
                    reader.Dispose();
                    break;
            }
            return true;
        }

        private bool LoadAssetsFile(FileReader reader, bool fromZip)
        {
            if (!assetsFileListHash.Contains(reader.FileName))
            {
                Logger.Info($"Loading \"{reader.FullPath}\"");
                try
                {
                    var assetsFile = new SerializedFile(reader, this);
                    var dirName = Path.GetDirectoryName(reader.FullPath);
                    CheckStrippedVersion(assetsFile);
                    AssetsFileList.Add(assetsFile);
                    assetsFileListHash.Add(assetsFile.fileName);
                    if (fromZip)
                        return true;

                    foreach (var sharedFile in assetsFile.m_Externals)
                    {
                        var sharedFileName = sharedFile.fileName;

                        if (!importFilesHash.Contains(sharedFileName))
                        {
                            var sharedFilePath = Path.Combine(dirName, sharedFileName);
                            if (!noexistFiles.Contains(sharedFilePath))
                            {
                                if (!File.Exists(sharedFilePath))
                                {
                                    var findFiles = Directory.GetFiles(dirName, sharedFileName, SearchOption.AllDirectories);
                                    if (findFiles.Length > 0)
                                    {
                                        sharedFilePath = findFiles[0];
                                    }
                                }
                                if (File.Exists(sharedFilePath))
                                {
                                    importFiles.Add(sharedFilePath);
                                    importFilesHash.Add(sharedFileName);
                                }
                                else
                                {
                                    noexistFiles.Add(sharedFilePath);
                                    Logger.Warning($"Dependency wasn't found: {sharedFilePath}");
                                }
                            }
                        }
                    }
                }
                catch (NotSupportedException e)
                {
                    ReportUnreadable(reader.FullPath, e);
                    reader.Dispose();
                    return false;
                }
                catch (Exception e)
                {
                    Logger.Warning($"Failed to read assets file \"{reader.FullPath}\"\n{e}");
                    reader.Dispose();
                }
            }
            else
            {
                Logger.Info($"Skipping \"{reader.FullPath}\"");
                reader.Dispose();
            }
            return true;
        }

        private bool LoadAssetsFromMemory(FileReader reader, string originalPath, UnityVersion assetBundleUnityVer = null)
        {
            if (!assetsFileListHash.Contains(reader.FileName))
            {
                try
                {
                    var assetsFile = new SerializedFile(reader, this);
                    assetsFile.originalPath = originalPath;
                    if (assetBundleUnityVer != null && assetsFile.header.m_Version < SerializedFileFormatVersion.Unknown_7)
                    {
                        assetsFile.version = assetBundleUnityVer;
                    }
                    CheckStrippedVersion(assetsFile, assetBundleUnityVer);
                    AssetsFileList.Add(assetsFile);
                    assetsFileListHash.Add(assetsFile.fileName);
                }
                catch (NotSupportedException e)
                {
                    ReportUnreadable(originalPath ?? reader.FullPath, e);
                    reader.Dispose();
                    return false;
                }
                catch (Exception e)
                {
                    Logger.Warning($"Failed to read assets file \"{reader.FullPath}\" from {Path.GetFileName(originalPath)}\n{e}");
                    resourceFileReaders.TryAdd(reader.FileName, reader);
                }
            }
            else
            {
                Logger.Info($"Skipping \"{originalPath}\" ({reader.FileName})");
            }
            return true;
        }

        private bool LoadBundleFile(FileReader reader, string originalPath = null)
        {
            Logger.Info($"Loading \"{reader.FullPath}\"");
            Logger.Debug($"Bundle offset: {reader.Position}");
            var bundleStream = new OffsetStream(reader);
            var bundleReader = new FileReader(reader.FullPath, bundleStream);
            var isLoaded = false;
            
            try
            {
                var bundleFile = new BundleFile(bundleReader, Options.BundleOptions);
                isLoaded = LoadBundleFiles(bundleReader, bundleFile, originalPath);
                if (!isLoaded)
                    return false;

                while (bundleFile.IsDataAfterBundle && isLoaded)
                {
                    isLoaded = false;
                    bundleStream.Offset = reader.Position;
                    bundleReader = new FileReader($"{reader.FullPath}_0x{bundleStream.Offset:X}", bundleStream);
                    if (bundleReader.FileType != FileType.BundleFile)
                    {
                        Logger.Debug("Unknown data was detected after the end of the bundle.");
                        break;
                    }
                    if (bundleReader.Position > 0)
                    {
                        bundleStream.Offset += bundleReader.Position;
                        bundleReader.FullPath = $"{reader.FullPath}_0x{bundleStream.Offset:X}";
                        bundleReader.FileName = $"{reader.FileName}_0x{bundleStream.Offset:X}";
                    }
                    Logger.Info($"[MultiBundle] Loading \"{reader.FileName}\" from offset: 0x{bundleStream.Offset:X}");
                    bundleFile = new BundleFile(bundleReader, Options.BundleOptions, isMultiBundle: true);
                    isLoaded = LoadBundleFiles(bundleReader, bundleFile, originalPath ?? reader.FullPath);
                }
                return isLoaded;
            }
            catch (EncryptedBundleException e)
            {
                // A bundle protected by a custom (non-UnityCN) encryption scheme. Report the
                // clear reason without the decompression stack trace (full detail is at Debug).
                Logger.Warning(e.Message);
                return false;
            }
            catch (NotSupportedException e)
            {
                ReportUnreadable(originalPath ?? reader.FullPath, e);
                return false;
            }
            catch (Exception e)
            {
                var str = $"Error while reading bundle file \"{bundleReader.FullPath}\"";
                if (originalPath != null)
                {
                    str += $" from {Path.GetFileName(originalPath)}";
                }
                Logger.Warning($"{str}\n{e}");
                return true;
            }
            finally
            {
                if (!isLoaded)
                    bundleReader.Dispose();
            }
        }

        private bool LoadBundleFiles(FileReader reader, BundleFile bundleFile, string originalPath = null)
        {
            foreach (var file in bundleFile.fileList)
            {
                if (file.stream == null)
                    continue;
                file.stream.Position = 0; //go to file offset
                var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), file.fileName);
                var subReader = new FileReader(dummyPath, file.stream);
                if (subReader.FileType == FileType.AssetsFile)
                {
                    if (!LoadAssetsFromMemory(subReader, originalPath ?? reader.FullPath, bundleFile.m_Header.unityRevision))
                        return false;
                }
                else
                {
                    resourceFileReaders.TryAdd(file.fileName, subReader);
                }
            }
            return true;
        }

        private void LoadWebFile(FileReader reader)
        {
            Logger.Info($"Loading \"{reader.FullPath}\"");
            try
            {
                var webFile = new WebFile(reader);
                foreach (var file in webFile.fileList)
                {
                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), file.fileName);
                    var subReader = new FileReader(dummyPath, file.stream);
                    switch (subReader.FileType)
                    {
                        case FileType.AssetsFile:
                            LoadAssetsFromMemory(subReader, reader.FullPath);
                            break;
                        case FileType.BundleFile:
                            LoadBundleFile(subReader, reader.FullPath);
                            break;
                        case FileType.WebFile:
                            LoadWebFile(subReader);
                            break;
                        case FileType.ResourceFile:
                            resourceFileReaders.TryAdd(file.fileName, subReader);
                            break;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading web file \"{reader.FullPath}\"", e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void LoadZipFile(FileReader reader)
        {
            Logger.Info("Reading " + reader.FileName);
            try
            {
                using (ZipArchive archive = new ZipArchive(reader.BaseStream, ZipArchiveMode.Read))
                {
                    List<string> splitFiles = new List<string>();
                    // register all files before parsing the assets so that the external references can be found
                    // and find split files
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (entry.Name.Contains(".split"))
                        {
                            string baseName = Path.GetFileNameWithoutExtension(entry.Name);
                            string basePath = Path.Combine(Path.GetDirectoryName(entry.FullName), baseName);
                            if (!splitFiles.Contains(basePath))
                            {
                                splitFiles.Add(basePath);
                                importFilesHash.Add(baseName);
                            }
                        }
                        else
                        {
                            importFilesHash.Add(entry.Name);
                        }
                    }

                    // merge split files and load the result
                    for (var i = 0; i < splitFiles.Count; i++)
                    {
                        var basePath = splitFiles[i].Replace("\\", "/");
                        try
                        {
                            Stream splitStream = new MemoryStream();
                            var j = 0;
                            while (true)
                            {
                                string path = $"{basePath}.split{j++}";
                                ZipArchiveEntry entry = archive.GetEntry(path);
                                if (entry == null)
                                    break;
                                using (Stream entryStream = entry.Open())
                                {
                                    entryStream.CopyTo(splitStream);
                                }
                            }
                            splitStream.Seek(0, SeekOrigin.Begin);
                            // Prefix the archive path like the normal entry loader below, so
                            // the merged split file gets a virtual path under the archive
                            // (e.g. "<apk>/assets/bin/Data/globalgamemanagers.assets") instead
                            // of a bare relative path that FileReader would expand against the
                            // current working directory — which made these loads log a
                            // misleading "<cwd>\assets\bin\Data\..." path.
                            string dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), reader.FileName, basePath);
                            FileReader entryReader = new FileReader(dummyPath, splitStream);
                            if (!LoadFile(entryReader, fromZip: true))
                                break;
                        }
                        catch (Exception e)
                        {
                            Logger.Warning($"Error while reading zip split file \"{basePath}\"\n{e}");
                        }
                    }

                    // load all entries
                    var progressCount = archive.Entries.Count;
                    int k = 0;
                    Progress.Reset();
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (entry.Length == 0)
                            continue;
                        try
                        {
                            string dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), reader.FileName, entry.FullName);
                            // create a new stream
                            // - to store the deflated stream in
                            // - to keep the data for later extraction
                            Stream streamReader = new MemoryStream();
                            using (Stream entryStream = entry.Open())
                            {
                                entryStream.CopyTo(streamReader);
                            }
                            streamReader.Position = 0;

                            FileReader entryReader = new FileReader(dummyPath, streamReader);
                            if (!LoadFile(entryReader, fromZip: true))
                                break;

                            if (entryReader.FileType == FileType.ResourceFile)
                            {
                                entryReader.Position = 0;
                                resourceFileReaders.TryAdd(entry.Name, entryReader);
                            }
                            Progress.Report(++k, progressCount);
                        }
                        catch (Exception e)
                        {
                            Logger.Warning($"Error while reading zip entry \"{entry.FullName}\"\n{e}");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading zip file {reader.FileName}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        public void LoadOptionFiles(List<string> pathList)
        {
            if (pathList.Count == 0)
                return;

            var optionFileIndexes = new List<int>();
            for (var i = 0; i < pathList.Count; i++)
            {
                var path = pathList[i];
                if (!path.EndsWith(OptionsFile.Extension, StringComparison.OrdinalIgnoreCase))
                    continue;

                optionFileIndexes.Add(i);
                var optionsFile = LoadOptionsFile(new FileReader(path));
                if (optionsFile == null)
                    continue;

                foreach (var optionsLoader in OptionLoaders)
                {
                    optionsLoader(optionsFile);
                }
            }

            for (var i = 0; i < optionFileIndexes.Count; i++)
            {
                pathList.RemoveAt(optionFileIndexes[i] - i);
            }
        }

        private static OptionsFile LoadOptionsFile(FileReader reader)
        {
            Logger.Info($"Loading options file \"{reader.FullPath}\"");
            try
            {
                return new OptionsFile(reader);
            }
            catch (Exception e)
            {
                Logger.Warning($"Error while loading options file \"{reader.FullPath}\"\n{e}");
                return null;
            }
            finally
            {
                reader.Dispose();
            }
        }

        // Each distinct reason is logged as an error once; the same reason for later files only at Debug level.
        private void ReportUnreadable(string path, NotSupportedException e)
        {
            var known = UnreadableFiles.Any(x => x.Reason == e.Message);
            UnreadableFiles.Add((path, e.Message));
            if (known && ContinueOnUnreadableFile)
                Logger.Debug($"Unreadable file \"{path}\": {e.Message}");
            else
                Logger.Error(ContinueOnUnreadableFile ? $"Could not load \"{path}\": {e.Message.Trim()} (loading goes on; later files with the same error are only counted)" : e.Message);
        }

        private void LoadImportOptions(OptionsFile optionsFile)
        {
            try
            {
                var importOptions = ImportOptions.FromOptionsFile(optionsFile);
                if (importOptions == null)
                    return;
                Options = importOptions;
                Logger.Info("Import options successfully loaded.");
            }
            catch (Exception e)
            {
                Logger.Warning($"Error while reading import options\n{e}");
            }
        }

        // Unity ships these built-in engine resource files with objects serialized in a
        // legacy format that does not match the file's header version, so they can only
        // be read when a type tree is present.
        private static bool IsBuiltInResourceFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;
            return fileName.Equals("unity default resources", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("unity_builtin_extra", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("unity default resources extra", StringComparison.OrdinalIgnoreCase);
        }

        public void CheckStrippedVersion(SerializedFile assetsFile, UnityVersion bundleUnityVer = null)
        {
            if (assetsFile.version.IsStripped && Options.CustomUnityVersion == null)
            {
                var msg = "The asset's Unity version has been stripped, please set the version in the options.";
                if (bundleUnityVer != null && !bundleUnityVer.IsStripped)
                    msg += $"\n\nAssumed Unity version based on asset bundle: {bundleUnityVer}";
                throw new NotSupportedException(msg);
            }
            if (Options.CustomUnityVersion != null)
            {
                assetsFile.version = Options.CustomUnityVersion;
            }
        }

        public void Clear()
        {
            foreach (var assetsFile in AssetsFileList)
            {
                assetsFile.Objects.Clear();
                assetsFile.reader.Close();
            }
            AssetsFileList.Clear();

            foreach (var resourceFileReader in resourceFileReaders)
            {
                resourceFileReader.Value.Close();
            }
            resourceFileReaders.Clear();

            assetsFileIndexCache.Clear();
        }

        // Shared across loads so System.Text.Json keeps its per-type metadata cache
        // (rebuilding it on every load costs tens of ms per type on first use).
        private static readonly JsonSerializerOptions LoadJsonOptions = new JsonSerializerOptions
        {
            Converters = { new JsonConverterHelper.ByteArrayConverter(), new JsonConverterHelper.PPtrConverter(), new JsonConverterHelper.KVPConverter() },
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            PropertyNameCaseInsensitive = true,
            IncludeFields = true,
        };

        private static Stream GetRootStream(Stream stream)
        {
            while (stream is OffsetStream offsetStream)
            {
                stream = offsetStream.BaseStream;
            }
            return stream;
        }

        private void ReadAssets()
        {
            Logger.Info("Read assets...");

            var progressCount = AssetsFileList.Sum(x => x.m_Objects.Count);
            var progress = 0;
            Progress.Reset();

            // Object readers share their file's stream position, so files that sit on the
            // same underlying stream (every serialized file of a bundle) must be read one
            // after another. Files on different streams are independent and are read in
            // parallel. Each file's object list is still built in its original order.
            var groups = new List<List<SerializedFile>>();
            var groupByStream = new Dictionary<Stream, List<SerializedFile>>();
            foreach (var assetsFile in AssetsFileList)
            {
                var rootStream = GetRootStream(assetsFile.reader.BaseStream);
                if (!groupByStream.TryGetValue(rootStream, out var group))
                {
                    group = new List<SerializedFile>();
                    groupByStream.Add(rootStream, group);
                    groups.Add(group);
                }
                group.Add(assetsFile);
            }

            var maxThreads = MaxReadThreads > 0 ? MaxReadThreads : Environment.ProcessorCount;
            maxThreads = Math.Max(1, Math.Min(maxThreads, groups.Count));
            if (maxThreads == 1)
            {
                foreach (var group in groups)
                {
                    foreach (var assetsFile in group)
                    {
                        ReadAssetsFile(assetsFile, ref progress, progressCount);
                    }
                }
            }
            else
            {
                Logger.Debug($"Reading {groups.Count} independent file group(s) on up to {maxThreads} threads");
                var options = new ParallelOptions { MaxDegreeOfParallelism = maxThreads };
                Parallel.ForEach(groups, options, group =>
                {
                    foreach (var assetsFile in group)
                    {
                        ReadAssetsFile(assetsFile, ref progress, progressCount);
                    }
                });
            }
        }

        private void ReadAssetsFile(SerializedFile assetsFile, ref int progress, int progressCount)
        {
            ReadObjects(assetsFile, assetsFile.m_Objects, allowLazy: true, assetsFile.AddObject, ref progress, progressCount);
        }

        // Parses the given objects of a file. With allowLazy, heavy types become LazyObject
        // placeholders (header only); hydration calls back in with allowLazy = false for a
        // single ObjectInfo. Parsed objects are handed to `sink`.
        private void ReadObjects(SerializedFile assetsFile, IEnumerable<ObjectInfo> objectInfos, bool allowLazy, Action<Object> sink, ref int progress, int progressCount)
        {
            JsonConverterHelper.AssetsFile = assetsFile;
            var jsonOptions = LoadJsonOptions;
            var useTypeTreeDb = TypeTreeDb != null && TypeTreeDb.IsLoaded && !IsBuiltInResourceFile(assetsFile.fileName);
            var isBuiltInFile = IsBuiltInResourceFile(assetsFile.fileName);
            foreach (var objectInfo in objectInfos)
            {
                var objectReader = new ObjectReader(assetsFile.reader, assetsFile, objectInfo);
                if (filteredAssetTypesList.Count > 0 && !filteredAssetTypesList.Contains(objectReader.type))
                {
                    continue;
                }
                // For type-tree-stripped files, supply a tree from the database so the
                // type-tree read paths (and Object.Dump/ToType) work for every class.
                // MonoBehaviour (114) is excluded: its script-defined body is
                // reconstructed from assemblies (MonoBehaviourConverter), which already
                // seeds the base layout; a DB base-only tree would short-circuit that.
                // Built-in engine resource files are skipped: their objects use a legacy
                // layout that doesn't match the version they declare, so a version-keyed
                // DB tree would mis-read them. Let them fall back to the graceful
                // built-in handling below instead of logging read mismatches.
                if (useTypeTreeDb
                    && objectReader.classID != (int)ClassIDType.MonoBehaviour
                    && (objectReader.serializedType == null || objectReader.serializedType.m_Type == null)
                    && TypeTreeDb.TryGetTypeTree(assetsFile.version, objectReader.classID, out var dbTypeTree))
                {
                    if (objectReader.serializedType == null)
                        objectReader.serializedType = new SerializedType { classID = objectReader.classID };
                    objectReader.serializedType.m_Type = dbTypeTree;
                }
                var readStart = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    Object obj = null;
                        switch (objectReader.type)
                        {
                            case ClassIDType.Animation:
                                obj = new Animation(objectReader);
                                break;
                            case ClassIDType.AnimationClip:
                                obj = allowLazy ? Lazy(objectReader, objectInfo)
                                    : objectReader.serializedType?.m_Type != null && LoadViaTypeTree
                                    ? new AnimationClip(objectReader, TypeTreeHelper.ReadTypeByteArray(objectReader.serializedType.m_Type, objectReader), jsonOptions, objectInfo)
                                    : new AnimationClip(objectReader);
                                break;
                            case ClassIDType.Animator:
                                obj = new Animator(objectReader);
                                break;
                            case ClassIDType.AnimatorController:
                                obj = allowLazy ? Lazy(objectReader, objectInfo) : new AnimatorController(objectReader);
                                break;
                            case ClassIDType.AnimatorOverrideController:
                                obj = new AnimatorOverrideController(objectReader);
                                break;
                            case ClassIDType.AssetBundle:
                                obj = new AssetBundle(objectReader);
                                break;
                            case ClassIDType.AudioClip:
                                obj = new AudioClip(objectReader);
                                break;
                            case ClassIDType.Avatar:
                                obj = allowLazy ? Lazy(objectReader, objectInfo) : new Avatar(objectReader);
                                break;
                            case ClassIDType.BuildSettings:
                                obj = new BuildSettings(objectReader);
                                break;
                            case ClassIDType.Font:
                                obj = allowLazy ? Lazy(objectReader, objectInfo) : new Font(objectReader);
                                break;
                            case ClassIDType.GameObject:
                                obj = new GameObject(objectReader);
                                break;
                            case ClassIDType.Material:
                                obj = objectReader.serializedType?.m_Type != null && LoadViaTypeTree
                                    ? new Material(objectReader, TypeTreeHelper.ReadTypeByteArray(objectReader.serializedType.m_Type, objectReader), jsonOptions)
                                    : new Material(objectReader);
                                break;
                            case ClassIDType.Mesh:
                                obj = allowLazy ? Lazy(objectReader, objectInfo) : new Mesh(objectReader);
                                break;
                            case ClassIDType.MeshFilter:
                                obj = new MeshFilter(objectReader);
                                break;
                            case ClassIDType.MeshRenderer:
                                obj = new MeshRenderer(objectReader);
                                break;
                            case ClassIDType.MonoBehaviour:
                                obj = new MonoBehaviour(objectReader);
                                break;
                            case ClassIDType.MonoScript:
                                obj = new MonoScript(objectReader);
                                break;
                            case ClassIDType.MovieTexture:
                                obj = allowLazy ? Lazy(objectReader, objectInfo) : new MovieTexture(objectReader);
                                break;
                            case ClassIDType.PlayerSettings:
                                obj = new PlayerSettings(objectReader);
                                break;
                            case ClassIDType.PreloadData:
                                obj = new PreloadData(objectReader);
                                break;
                            case ClassIDType.RectTransform:
                                obj = new RectTransform(objectReader);
                                break;
                            case ClassIDType.Shader:
                                if (objectReader.version < 2021)
                                    obj = allowLazy ? Lazy(objectReader, objectInfo) : new Shader(objectReader);
                                break;
                            case ClassIDType.SkinnedMeshRenderer:
                                obj = new SkinnedMeshRenderer(objectReader);
                                break;
                            case ClassIDType.Sprite:
                                obj = new Sprite(objectReader);
                                break;
                            case ClassIDType.SpriteAtlas:
                                obj = new SpriteAtlas(objectReader);
                                break;
                            case ClassIDType.TextAsset:
                                obj = allowLazy ? Lazy(objectReader, objectInfo) : new TextAsset(objectReader);
                                break;
                            case ClassIDType.Texture2D:
                                obj = objectReader.serializedType?.m_Type != null && LoadViaTypeTree
                                    ? new Texture2D(objectReader, TypeTreeHelper.ReadTypeByteArray(objectReader.serializedType.m_Type, objectReader), jsonOptions)
                                    : new Texture2D(objectReader);
                                break;
                            case ClassIDType.Texture2DArray:
                                obj = objectReader.serializedType?.m_Type != null && LoadViaTypeTree
                                    ? new Texture2DArray(objectReader, TypeTreeHelper.ReadTypeByteArray(objectReader.serializedType.m_Type, objectReader), jsonOptions)
                                    : new Texture2DArray(objectReader);
                                break;
                            case ClassIDType.Transform:
                                obj = new Transform(objectReader);
                                break;
                            case ClassIDType.VideoClip:
                                obj = new VideoClip(objectReader);
                                break;
                            case ClassIDType.ResourceManager:
                                obj = new ResourceManager(objectReader);
                                break;
                            default:
                                obj = new Object(objectReader);
                                break;
                        }
                    if (obj != null)
                    {
                        sink(obj);
                    }
                }
                catch (Exception e)
                {
                    // Unity's built-in resource files (unity default resources,
                    // unity_builtin_extra) hold engine defaults serialized in a
                    // legacy format that doesn't match their header version. Without
                    // a type tree they can't be parsed by the version-based reader.
                    // These aren't the user's content, so fail quietly (full detail
                    // at Debug level) instead of alarming with an exception stack.
                    if (isBuiltInFile)
                    {
                        Logger.Debug($"Skipped built-in engine object ({objectReader.type}, PathID {objectInfo.m_PathID}) in \"{assetsFile.fileName}\": {e.Message}");
                    }
                    else
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("Unable to load object")
                            .AppendLine($"Assets {assetsFile.fileName}")
                            .AppendLine($"Path {assetsFile.originalPath}")
                            .AppendLine($"Type {objectReader.type}")
                            .AppendLine($"PathID {objectInfo.m_PathID}")
                            .Append(e);
                        Logger.Warning(sb.ToString());
                    }
                }

                var readMs = (System.Diagnostics.Stopwatch.GetTimestamp() - readStart) * 1000 / System.Diagnostics.Stopwatch.Frequency;
                if (readMs >= SlowObjectReadMs)
                {
                    Logger.Debug($"Slow object read: {objectReader.type} PathID {objectInfo.m_PathID} ({objectInfo.byteSize} bytes) in \"{assetsFile.fileName}\" took {readMs} ms");
                }

                if (progressCount > 0)
                    Progress.Report(Interlocked.Increment(ref progress), progressCount);
            }
        }

        private Object Lazy(ObjectReader objectReader, ObjectInfo objectInfo)
            => new LazyObject(objectReader, objectInfo, Hydrate);

        // Full parse of one object for a LazyObject placeholder (same switch, allowLazy off).
        private Object Hydrate(SerializedFile assetsFile, ObjectInfo objectInfo)
        {
            Object result = null;
            var progress = 0;
            ReadObjects(assetsFile, new[] { objectInfo }, allowLazy: false, o => result = o, ref progress, 0);
            return result;
        }

        // The stream every object of a file (and every file of a bundle) ultimately reads
        // from; used as the lock for on-demand hydration.
        public static Stream SharedStreamOf(Stream stream) => GetRootStream(stream);

        // Objects that take at least this long to read are logged at Debug level.
        private const long SlowObjectReadMs = 100;

        private void ProcessAssets()
        {
            Logger.Info("Process assets...");

            foreach (var assetsFile in AssetsFileList)
            {
                foreach (var obj in assetsFile.Objects)
                {
                    if (obj is GameObject m_GameObject)
                    {
                        foreach (var pptr in m_GameObject.m_Components)
                        {
                            if (pptr.TryGet(out var m_Component))
                            {
                                switch (m_Component)
                                {
                                    case Transform m_Transform:
                                        m_GameObject.m_Transform = m_Transform;
                                        break;
                                    case MeshRenderer m_MeshRenderer:
                                        m_GameObject.m_MeshRenderer = m_MeshRenderer;
                                        break;
                                    case MeshFilter m_MeshFilter:
                                        m_GameObject.m_MeshFilter = m_MeshFilter;
                                        break;
                                    case SkinnedMeshRenderer m_SkinnedMeshRenderer:
                                        m_GameObject.m_SkinnedMeshRenderer = m_SkinnedMeshRenderer;
                                        break;
                                    case Animator m_Animator:
                                        m_GameObject.m_Animator = m_Animator;
                                        break;
                                    case Animation m_Animation:
                                        m_GameObject.m_Animation = m_Animation;
                                        break;
                                    case MonoBehaviour m_MonoBehaviour:
                                        if (m_MonoBehaviour.m_Script.TryGet(out var m_Script))
                                        {
                                            switch (m_Script.m_ClassName)
                                            {
                                                case "CubismModel":
                                                    if (m_GameObject.m_Transform == null)
                                                        break;
                                                    m_GameObject.CubismModel = new CubismModel(m_GameObject)
                                                    {
                                                        CubismModelMono = m_MonoBehaviour
                                                    };
                                                    break;
                                                case "CubismPhysicsController":
                                                    if (m_GameObject.CubismModel != null)
                                                        m_GameObject.CubismModel.PhysicsController = m_MonoBehaviour;
                                                    break;
                                                case "CubismFadeController":
                                                    if (m_GameObject.CubismModel != null)
                                                        m_GameObject.CubismModel.FadeController = m_MonoBehaviour;
                                                    break;
                                                case "CubismExpressionController":
                                                    if (m_GameObject.CubismModel != null)
                                                        m_GameObject.CubismModel.ExpressionController = m_MonoBehaviour;
                                                    break;
                                            }
                                        }
                                        break;
                                }
                            }
                        }
                    }
                    else if (obj is SpriteAtlas m_SpriteAtlas)
                    {
                        foreach (var m_PackedSprite in m_SpriteAtlas.m_PackedSprites)
                        {
                            if (m_PackedSprite.TryGet(out var m_Sprite))
                            {
                                if (m_Sprite.m_SpriteAtlas.IsNull)
                                {
                                    m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                                }
                                else if (m_Sprite.m_SpriteAtlas.TryGet(out var m_SpriteAtlasOld))
                                {
                                    if (m_SpriteAtlasOld.m_IsVariant)
                                    {
                                        m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                                    }
                                }
                                else
                                {
                                    Logger.Debug($"\"{m_Sprite.m_Name}\": The actual SpriteAtlas PathID \"{m_SpriteAtlas.m_PathID}\" does not match the specified one \"{m_Sprite.m_SpriteAtlas.m_PathID}\".");
                                    m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
