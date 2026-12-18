// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Security.Cryptography;
using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Vellocet.Central;

internal static class StandaloneUpdate
{
    internal const string Product = "Vellocet.Central";

    internal static bool CheckInstallation()
    {
        var installed = new UpdateManager(new SignedSource());
        return installed.IsInstalled && installed.AppId == Product && installed.CurrentVersion != null;
    }

    private static string Pending => Path.Combine(VelopackLocator.Current.PackagesDir!, "central-pending.json");

    internal static async Task PrepareAsync()
    {
        try
        {
            var source = new SignedSource();
            var installed = new UpdateManager(source);
            if (!installed.IsInstalled || installed.AppId != Product) return;
            var update = await installed.CheckForUpdatesAsync().ConfigureAwait(false);
            if (update == null || update.IsDowngrade) return;
            await installed.DownloadUpdatesAsync(update).ConfigureAwait(false);
            // Persist the signed feed so an interrupted quit can recover on an offline startup.
            var staging = Pending + ".tmp";
            await File.WriteAllBytesAsync(staging, source.Envelope).ConfigureAwait(false);
            File.Move(staging, Pending, overwrite: true);
        }
        catch (Exception error)
        {
            // Offline starts and failed downloads must leave the installed launcher usable.
            Console.Error.WriteLine($"Central update deferred: {error.Message}");
        }
    }

    internal static bool MatchesRelease(string file, VelopackAsset asset)
    {
        using var input = File.OpenRead(file);
        return input.Length == asset.Size && SHA256.HashData(input).AsSpan().SequenceEqual(Convert.FromHexString(asset.SHA256));
    }

    internal static bool TryApply(string[]? restartArgs = null)
    {
        try
        {
            if (!File.Exists(Pending)) return false;
            var envelope = File.ReadAllBytes(Pending);
            if (restartArgs != null) File.Delete(Pending); // Allow only one restart attempt.
            var manager = new UpdateManager(new SignedSource());
            var release = SignedSource.Verify(envelope).Assets.Single();
            if (!manager.IsInstalled || manager.AppId != Product || release.Version <= manager.CurrentVersion)
                return false;
            // Velopack can reuse a cached file without checking its digest again.
            var file = Path.Combine(VelopackLocator.Current.PackagesDir!, release.FileName);
            if (!MatchesRelease(file, release))
            {
                File.Delete(file);
                throw new InvalidDataException("Cached Central package failed verification.");
            }
            manager.WaitExitThenApplyUpdates(release, silent: true, restart: restartArgs != null, restartArgs: restartArgs);
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Central update deferred: {error.Message}");
            return false;
        }
    }
}

internal sealed class SignedSource() : SimpleWebSource("https://vellocet.tor1.digitaloceanspaces.com/central/standalone/")
{
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE58BN849Qg2Fb9pDpvtQqkcTilkChacxDbAgJdZenqUHVUHdYSLBJn6Xx9GapOC4+4RB//GbKWnxdX2DgWpA15w==";
    private static readonly HttpClient Client = new()
    {
        MaxResponseContentBufferSize = 64 * 1024, Timeout = TimeSpan.FromSeconds(15)
    };

    internal byte[] Envelope { get; private set; } = [];

    public override async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        Envelope = await Client.GetByteArrayAsync(new Uri(BaseUri, "latest.json")).ConfigureAwait(false);
        return Verify(Envelope);
    }

    internal static VelopackAssetFeed Verify(byte[] envelope) =>
        Verify(envelope, PackageLibrary.Runtime, Convert.FromBase64String(PublicKey));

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
