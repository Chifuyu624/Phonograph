// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
#nullable enable
namespace Phonograph.Analysis;

internal static class RuntimeProbe
{
    // Direct imports of the Windows x64 ONNX 1.22.1 binary used by this build.
    internal static string? FirstMissing(Func<string, bool> load) =>
        new[] { "VCRUNTIME140.dll", "VCRUNTIME140_1.dll", "MSVCP140.dll", "MSVCP140_1.dll" }
            .FirstOrDefault(name => !load(name));
}
