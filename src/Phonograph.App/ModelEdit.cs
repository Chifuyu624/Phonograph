// SPDX-License-Identifier: GPL-3.0-only
namespace Phonograph.App;

internal sealed record ModelEdit(bool Enabled, string Endpoint, string Model, string ApiKey,
    bool ClearKey)
{
    // Keep the generated record formatter from exposing credentials in diagnostics.
    public override string ToString() => nameof(ModelEdit);
}
