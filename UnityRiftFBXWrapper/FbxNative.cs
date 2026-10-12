using System;
using UnityRift.FbxInterop;

#if NETFRAMEWORK
using UnityRift.PInvoke;
#else
using System.Runtime.InteropServices;
#endif

namespace UnityRift
{
    /// <summary>
    /// Checks whether the native FBX library (UnityRiftFBXNative) can be loaded, without touching <see cref="Fbx"/>
    /// (whose net472 static constructor throws when the DLL is missing). Used to fail fast before an FBX export.
    /// </summary>
    public static class FbxNative
    {
        public const string LibraryName = FbxDll.DllName;

        public static bool TryLoad(out string error)
        {
            try
            {
#if NETFRAMEWORK
                DllLoader.PreloadDll(FbxDll.DllName);
#else
                // Resolves the same way the [DllImport]s do (app dir, then runtimes/<rid>/native via deps.json).
                NativeLibrary.Load(FbxDll.DllName, typeof(FbxNative).Assembly, null);
#endif
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
