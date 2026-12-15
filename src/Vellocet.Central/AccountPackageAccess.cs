// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Net;
using System.Net.Http.Json;

namespace Vellocet.Central;

internal sealed class AccountPackageAccess
{
    internal static readonly Uri AccountUrl = new("https://central.vellocetsoftware.com/central/account");
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri(AccountUrl + "/desktop/"),
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 64 * 1024,
    };

    private string? _token;
    internal bool Connected => _token != null;
    internal LicenseList? Profile { get; private set; }
    internal string? StorageWarning { get; private set; }

    internal async Task RestoreAsync()
    {
        try { _token = await Task.Run(DesktopCredential.Read); }
        catch (IOException error) { StorageWarning = error.Message; }
    }

    internal async Task SaveAsync(string? token)
    {
        _token = token;
        Profile = null;
        StorageWarning = null;
        try { await Task.Run(() => DesktopCredential.Save(token)); }
        catch (IOException)
        {
            StorageWarning = token == null ? "Could not clear the saved credential. Sign out all desktops on the website." :
                "Could not save to the system credential store. You’ll need to sign in again after closing Central.";
        }
    }

    internal async Task SignOutAsync(CancellationToken cancellation)
    {
        var token = _token;
        await SaveAsync(null);
        using var response = await PostAsync("disconnect", token, cancellation);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> PostAsync(string route, string? token, CancellationToken cancellation,
        HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = content };
        if (token != null) request.Headers.Authorization = new("Bearer", token);
        return await Client.SendAsync(request, cancellation);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("Wait a moment before trying again.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellation)
            ?? throw new InvalidDataException("Incomplete response from Vellocet Central.");
    }

    internal static async Task<DesktopRequest> BeginAsync(CancellationToken cancellation)
    {
        using var response = await PostAsync("connect", null, cancellation);
        return await ReadAsync<DesktopRequest>(response, cancellation);
    }

    internal static async Task<string> ExchangeAsync(DesktopRequest request, CancellationToken cancellation)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
            using var response = await PostAsync("exchange", request.Proof, cancellation);
            if (response.StatusCode == HttpStatusCode.Accepted) continue;
            var result = await ReadAsync<Session>(response, cancellation);
            if (result.Token is not { Length: 64 } || !result.Token.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid desktop session.");
            cancellation.ThrowIfCancellationRequested();
            return result.Token;
        }
    }

    internal async Task<LicenseList> LicensesAsync(string? key, string? product, CancellationToken cancellation)
    {
        using var response = await PostAsync("licenses", _token, cancellation, JsonContent.Create(new { key, product }));
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await SaveAsync(null);
            throw new InvalidOperationException("Your desktop session ended. Sign in again.");
        }
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new InvalidOperationException("Check the product and key. It may be expired, revoked or linked to another account.");
        var result = await ReadAsync<LicenseList>(response, cancellation);
        if (string.IsNullOrWhiteSpace(result.Email) || result.Products == null)
            throw new InvalidDataException("Missing account details.");
        return Profile = result;
    }

    internal async Task<Uri?> DownloadAsync(LibraryPackage package, CancellationToken cancellation)
    {
        if (_token == null) return null;
        if (!new Uri(AccountUrl, "/central/download/").IsBaseOf(package.Download))
            throw new InvalidDataException("Unexpected download location.");
        using var request = new HttpRequestMessage(HttpMethod.Get, package.Download);
        request.Headers.Authorization = new("Bearer", _token);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await Client.SendAsync(request, cancellation);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await SaveAsync(null);
            return null;
        }
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new LicenseRequiredException($"Activate a {package.Name} license to continue.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException($"{package.Name} is unavailable for download. Refresh the library and try again.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Could not check your access to {package.Name}. Try again in a moment.");
        var result = await response.Content.ReadFromJsonAsync<PackageDownload>(cancellation);
        return result?.FileName == Path.GetFileName(package.Download.AbsolutePath) && result.Url is
            { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } url ? url :
            throw new InvalidDataException($"The download for {package.Name} could not be verified.");
    }

    private sealed record Session(string Token);
}

internal sealed record DesktopRequest(Guid Id, string Proof);
internal sealed record PackageDownload(string FileName, Uri Url);
internal sealed record LicenseList(string Email, string? Activated, string[] Products);
internal sealed class LicenseRequiredException(string message) : InvalidOperationException(message);
