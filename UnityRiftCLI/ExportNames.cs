using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityRiftCLI.Options;

namespace UnityRiftCLI
{
    /// <summary>
    /// File names for assets that share a name in the same output folder (--name-suffix).
    /// The default suffix is the load index ("_#1234"): it changes whenever other assets are added or become exportable,
    /// so the same object can get another name in the next export. With "pathid", every asset of such a group carries
    /// " #&lt;PathID&gt;" - including the first one - so names no longer depend on enumeration order.
    /// </summary>
    internal static class ExportNames
    {
        private static bool UsePathId => CLIOptions.o_nameSuffix.Value == NameSuffix.PathID;

        /// <summary>Marks the assets whose (output folder, file name) is shared with another asset of the run.</summary>
        public static void MarkSharedNames(IEnumerable<(AssetItem Item, string Dir)> assets)
        {
            if (!UsePathId)
                return;
            var groups = assets.GroupBy(a => (Dir: (a.Dir ?? "").ToLowerInvariant(), Name: Exporter.FixFileName(a.Item.Text ?? "").ToLowerInvariant()));
            foreach (var group in groups)
            {
                if (group.Count() < 2)
                    continue;
                foreach (var a in group)
                    a.Item.SharesName = true;
            }
        }

        /// <summary>Name (no extension) to try first for an asset exported under the AssetName format.</summary>
        public static string BaseName(AssetItem item, string fileName)
        {
            return UsePathId && item.SharesName ? $"{fileName} #{item.m_PathID}" : fileName;
        }

        /// <summary>Name used when <see cref="BaseName"/> is already taken in this run.</summary>
        public static string CollisionName(AssetItem item, string fileName)
        {
            if (!UsePathId)
                return fileName + item.UniqueID;
            // Same name and PathID can only clash across source files: add the file name, still stable.
            var source = Path.GetFileNameWithoutExtension(item.SourceFile?.fileName ?? "");
            return $"{fileName} #{item.m_PathID} {Exporter.FixFileName(source)}".TrimEnd();
        }
    }
}
