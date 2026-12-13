using System.IO;
using System.Net.Http;

namespace Faemyr;

// Reads a response body with a hard size limit. The declared Content-Length is
// only a hint: a server can omit it or send more than it promised, so the limit
// is enforced on the bytes actually read.
internal static class HttpLimits
{
    internal static async Task<byte[]> ReadBytesAsync(HttpContent content, int maximum, string tooLarge, CancellationToken ct)
    {
        if (content.Headers.ContentLength > maximum)
            throw new InvalidDataException(tooLarge);
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16384];
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > maximum)
                throw new InvalidDataException(tooLarge);
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
