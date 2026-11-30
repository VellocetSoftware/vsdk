// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Net;
using System.Net.Http.Json;
using Steamworks;

namespace Vellocet.Central;

internal static class SteamPackageAccess
{
    private const string Identity = "vellocet-central";
    private static readonly Uri InstallUrl = new("https://central.vellocetsoftware.com/central/install");
    private static readonly HttpClient Downloads = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    internal static async Task<(LibraryPackage Package, Uri Url)> AuthorizeAsync(
        LibraryPackage[] packages, CancellationToken cancellation)
    {
        var name = packages[0].Name;
        if (!SteamAPI.Init())
            throw new InvalidOperationException($"Open Vellocet Central from Steam to install {name}.");
        try
        {
            var appId = SteamUtils.GetAppID();
            if (packages.Length > 1 && (appId.m_AppId == 4617740 ||
                SteamApps.BIsAppInstalled(new AppId_t(4617740)) && !SteamApps.BIsAppInstalled(new AppId_t(4219460))))
                packages = packages.OrderByDescending(package => package.Id == "grimwar-playtest").ToArray();

            GetTicketForWebApiResponse_t? reply = null;
            var handle = HAuthTicket.Invalid;
            using var callback = Callback<GetTicketForWebApiResponse_t>.Create(result =>
            {
                if (result.m_hAuthTicket == handle) reply = result;
            });
            handle = SteamUser.GetAuthTicketForWebApi(Identity);
            if (handle == HAuthTicket.Invalid)
                throw new InvalidOperationException("Steam could not confirm your sign-in.");

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    while (reply is null)
                    {
                        SteamAPI.RunCallbacks();
                        if (reply is null) await Task.Delay(60, timeout.Token);
                    }
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Steam did not respond. Check that Steam is online and try again.");
                }

                if (reply is not { m_eResult: EResult.k_EResultOK, m_cubTicket: > 0 } ticket ||
                    ticket.m_cubTicket > ticket.m_rgubTicket.Length)
                    throw new InvalidOperationException("Steam could not confirm your sign-in.");
                var names = packages.Select(package => Path.GetFileName(package.Download.AbsolutePath)).ToArray();
                using var response = await Downloads.PostAsJsonAsync(InstallUrl,
                    new InstallRequest(appId.m_AppId, Convert.ToHexString(ticket.m_rgubTicket, 0, ticket.m_cubTicket), names),
                    cancellation);
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    throw new InvalidOperationException($"Your Steam account does not have access to {name}.");
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new InvalidOperationException($"{name} is unavailable for download. Refresh the library and try again.");
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException("Steam could not confirm your sign-in. Reopen Central from Steam.");
                response.EnsureSuccessStatusCode();
                var download = await response.Content.ReadFromJsonAsync<PackageDownload>(cancellation);
                var index = Array.IndexOf(names, download?.FileName);
                if (index < 0 || download?.Url is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } url)
                    throw new InvalidDataException($"The download for {name} could not be verified.");
                return (packages[index], url);
            }
            finally
            {
                SteamUser.CancelAuthTicket(handle);
            }
        }
        finally
        {
            SteamAPI.Shutdown();
        }
    }

    private sealed record InstallRequest(uint AppId, string Ticket, string[] Archives);
}
