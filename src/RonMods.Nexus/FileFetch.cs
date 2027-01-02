using System.Net.Http.Headers;

namespace RonMods.Nexus;

/// <summary>Saves what an address sends. Every caller decides itself whether the result is the right file.</summary>
internal static class FileFetch
{
    /// <summary>Names the program and nothing else.</summary>
    public static ProductInfoHeaderValue UserAgent { get; } = new("Mirrorgun", typeof(FileFetch).Assembly.GetName().Version?.ToString(3) ?? "0");

    /// <param name="silence">How long the server may send nothing. There is no limit for the whole file: slow is better than never.</param>
    /// <param name="report">Bytes so far, and the size the server announced or 0.</param>
    /// <returns>False when it is bigger than <paramref name="maxBytes"/>; it is not read to the end then.</returns>
    public static async Task<bool> SaveAsync(HttpClient http, Uri address, string target, long maxBytes, TimeSpan silence, Action<long, long>? report, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(silence);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.Add(UserAgent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        // Never accept an HTTPS-to-HTTP downgrade redirect from a mirror or upstream host.
        if (string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && response.RequestMessage?.RequestUri is { } finalUri
            && !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("Redirected to non-HTTPS URL.");
        var total = response.Content.Headers.ContentLength ?? 0;
        if (total > maxBytes) return false;
        Stream input;
        try { input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false); }
        catch (IOException e) when (e is not HttpIOException) { throw new HttpIOException(HttpRequestError.ResponseEnded, e.Message, e); }
        await using (input)
        {
            await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[1 << 16];
            for (long done = 0; ;)
            {
                limit.CancelAfter(silence);
                int read;
                try { read = await input.ReadAsync(buffer, limit.Token).ConfigureAwait(false); }
                catch (IOException e) when (e is not HttpIOException) { throw new HttpIOException(HttpRequestError.ResponseEnded, e.Message, e); }
                if (read == 0) return true;
                if ((done += read) > maxBytes) return false;
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                report?.Invoke(done, total);
            }
        }
    }
}
