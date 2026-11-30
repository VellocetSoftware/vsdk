// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Net;
using System.Net.Http.Json;

namespace Vellocet.Central;

internal static class AccountPackageAccess
{
    internal static readonly Uri AccountUrl = new("https://central.vellocetsoftware.com/central/account");
    private static readonly CookieContainer Cookies = new();
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = Cookies })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };
    private static string? _email;
    internal static string? Email => Cookies.GetCookies(AccountUrl).Count > 0 ? _email : null;

    internal static void SignOut()
    {
        foreach (Cookie cookie in Cookies.GetCookies(AccountUrl)) cookie.Expired = true;
        _email = null;
    }

    internal static async Task SignInAsync(string email, string? code, CancellationToken cancellation)
    {
        var route = new Uri(AccountUrl.AbsoluteUri + (code == null ? "/desktop/email" : "/desktop/verify"));
        using var response = await Client.PostAsJsonAsync(route, new { email, code }, cancellation);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "Wait a moment before requesting another code.",
                HttpStatusCode.BadRequest when code == null => "Enter a valid email address.",
                HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest => "That code is invalid or expired.",
                _ => "Account sign-in is temporarily unavailable.",
            });
        if (code != null) _email = email;
    }

    internal static async Task<Uri?> DownloadAsync(LibraryPackage package, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, package.Download);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await Client.SendAsync(request, cancellation);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            SignOut();
            return null;
        }
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"Redeem a {package.Name} key in Manage account, then try again.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException($"{package.Name} is unavailable for download. Refresh the library and try again.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Could not check your access to {package.Name}. Try again in a moment.");
        var result = await response.Content.ReadFromJsonAsync<PackageDownload>(cancellation);
        return result?.FileName == Path.GetFileName(package.Download.AbsolutePath) && result.Url is
            { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } url ? url :
            throw new InvalidDataException($"The download for {package.Name} could not be verified.");
    }
}

internal sealed record PackageDownload(string FileName, Uri Url);
