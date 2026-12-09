using System;
using UnityRift.FbxInterop;
using Xunit;

namespace UnityRift.Tests
{
    // The test output has no UnityRiftFBXNative, which is exactly the situation these guard.
    public class FbxNativeTests
    {
        [Fact]
        public void TryLoad_ReportsInsteadOfThrowing()
        {
            var ok = FbxNative.TryLoad(out var error);
            Assert.Equal(ok, error == null);
        }

        [Fact]
        public void FailedContextConstruction_DoesNotCrashInFinalizer()
        {
            if (FbxNative.TryLoad(out _))
                return; // native present: the constructor succeeds, nothing to check

            // The constructor throws before its fields are set; its finalizer used to throw NullReferenceException,
            // which terminates the process (the test host would die here).
            Assert.Throws<DllNotFoundException>(() => new FbxExporterContext());
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }
}
