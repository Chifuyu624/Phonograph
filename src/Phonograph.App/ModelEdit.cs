// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
namespace Phonograph.App;

internal sealed record ModelEdit(bool Enabled, string Endpoint, string Model, string ApiKey,
    bool ClearKey)
{
    // Keep the generated record formatter from exposing credentials in diagnostics.
    public override string ToString() => nameof(ModelEdit);
}
