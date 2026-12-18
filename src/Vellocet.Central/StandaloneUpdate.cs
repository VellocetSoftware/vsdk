// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Security.Cryptography;
using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Vellocet.Central;

internal sealed class StandaloneUpdate(UpdateManager manager, VelopackAsset release)
{
    internal const string Product = "Vellocet.Central";

    internal static bool CheckInstallation()
    {
        var installed = new UpdateManager(new SignedSource());
        return installed.IsInstalled && installed.AppId == Product && installed.CurrentVersion != null;
    }

    internal static async Task<StandaloneUpdate?> PrepareAsync()
    {
        try
        {
            var installed = new UpdateManager(new SignedSource());
            if (!installed.IsInstalled || installed.AppId != Product) return null;
            var update = await installed.CheckForUpdatesAsync().ConfigureAwait(false);
            if (update == null || update.IsDowngrade) return null;
            await installed.DownloadUpdatesAsync(update).ConfigureAwait(false);
            return new StandaloneUpdate(installed, update.TargetFullRelease);
        }
        catch (Exception error)
        {
            // Offline starts and failed downloads must leave the installed launcher usable.
            Console.Error.WriteLine($"Central update deferred: {error.Message}");
            return null;
        }
    }

    internal static bool MatchesRelease(string file, VelopackAsset asset)
    {
        using var input = File.OpenRead(file);
        return input.Length == asset.Size && SHA256.HashData(input).AsSpan().SequenceEqual(Convert.FromHexString(asset.SHA256));
    }

    internal void ApplyOnExit()
    {
        try
        {
            // Velopack can reuse a cached file without checking its digest again.
            var file = Path.Combine(VelopackLocator.Current.PackagesDir!, release.FileName);
            if (!MatchesRelease(file, release))
            {
                File.Delete(file);
                throw new InvalidDataException("Cached Central package failed verification.");
            }
            manager.WaitExitThenApplyUpdates(release, silent: true, restart: false);
        }
        catch (Exception error) { Console.Error.WriteLine($"Central update deferred: {error.Message}"); }
    }
}

internal sealed class SignedSource() : SimpleWebSource("https://vellocet.tor1.digitaloceanspaces.com/central/standalone/")
{
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE58BN849Qg2Fb9pDpvtQqkcTilkChacxDbAgJdZenqUHVUHdYSLBJn6Xx9GapOC4+4RB//GbKWnxdX2DgWpA15w==";
    private static readonly HttpClient Client = new()
    {
        MaxResponseContentBufferSize = 64 * 1024, Timeout = TimeSpan.FromSeconds(15)
    };

    public override async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        var envelope = await Client.GetByteArrayAsync(new Uri(BaseUri, "latest.json")).ConfigureAwait(false);
        return Verify(envelope, PackageLibrary.Runtime, Convert.FromBase64String(PublicKey));
    }

    internal static VelopackAssetFeed Verify(byte[] envelope, string runtime, byte[] publicKey)
    {
        using var document = JsonDocument.Parse(envelope);
        var payload = document.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature = document.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out _);
        if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("Invalid Central release signature.");
        using var signed = JsonDocument.Parse(payload);
        var feed = VelopackAssetFeed.FromJson(signed.RootElement.GetProperty(runtime).GetRawText());
        var asset = feed.Assets.Single();
        if (asset.Type != VelopackAssetType.Full || asset.PackageId != StandaloneUpdate.Product ||
            asset.Size <= 0 || asset.SHA256 is not { Length: 64 } || !asset.SHA256.All(char.IsAsciiHexDigit) ||
            !asset.FileName.EndsWith("-full.nupkg", StringComparison.Ordinal) ||
            asset.FileName.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_')))
            throw new InvalidDataException("Unexpected Central release.");
        return feed;
    }
}
