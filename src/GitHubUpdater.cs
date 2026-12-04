using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using static Paperline.Localization;

namespace Paperline;

internal sealed class GitHubUpdater(HttpClient client)
{
    internal sealed record ReleaseAsset(Version Version, Uri DownloadUrl, long Size, byte[] Digest);

    internal static Version CurrentVersion { get; } = typeof(App).Assembly.GetName().Version!;
    internal static string VersionText => FormatVersion(CurrentVersion);
    internal static PortableExecutable? RunningExecutable { get; } = PortableExecutable.CaptureRunning();
    internal static GitHubUpdater Shared { get; } = new(CreateClient());

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Paperline/{VersionText}");
        return client;
    }

    internal static string FormatVersion(Version version) => version.ToString(version.Revision > 0 ? 4 : 3);

    internal static bool TryNormalizeRepository(string? input, out string? repository)
    {
        repository = null;
        if (string.IsNullOrWhiteSpace(input)) return true;

        var path = input.Trim();
        if (path.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps
                || !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !url.IsDefaultPort
                || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
                return false;
            path = url.AbsolutePath.Trim('/');
        }

        var parts = path.TrimEnd('/').Split('/');
        if (parts.Length != 2) return false;
        var owner = parts[0];
        var name = parts[1];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (owner.Length is < 1 or > 39 || !char.IsAsciiLetterOrDigit(owner[0])
            || !owner.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
            || name.Length is < 1 or > 100 || name is "." or ".."
            || !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            return false;

        repository = $"{owner}/{name}";
        return true;
    }

    internal async Task<ReleaseAsset?> FindUpdateAsync(string repository, CancellationToken cancellation)
    {
        if (!TryNormalizeRepository(repository, out var normalized) || normalized is null)
            throw new ArgumentException(Translate("SelectRepository"), nameof(repository));
        var assetName = PortableExecutable.ReleaseAsset
            ?? throw new PlatformNotSupportedException(Translate("PlatformUnsupported"));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{normalized}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));

        using var response = await client.SendAsync(request, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException(Translate("NoPublicRelease", normalized));
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false),
            cancellationToken: deadline.Token).ConfigureAwait(false);
        var release = document.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return null;

        var tag = release.GetProperty("tag_name").GetString() ?? "";
        var number = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        if (!Version.TryParse(number, out var version) || version.Build < 0)
            throw new InvalidOperationException(Translate("InvalidReleaseTag"));
        version = new Version(version.Major, version.Minor, version.Build, Math.Max(0, version.Revision));
        if (version <= CurrentVersion) return null;

        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != assetName) continue;

            var size = asset.GetProperty("size").GetInt64();
            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (size < 64 || digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                || digest.Length != 71 || !digest.AsSpan(7).ToString().All(char.IsAsciiHexDigit))
                throw new InvalidDataException(Translate("InvalidReleaseDigest", assetName));

            var url = new Uri($"https://github.com/{normalized}/releases/download/{Uri.EscapeDataString(tag)}/{assetName}");
            return new ReleaseAsset(version, url, size, Convert.FromHexString(digest.AsSpan(7)));
        }

        throw new InvalidOperationException(Translate("ReleaseMissingAsset", FormatVersion(version), assetName));
    }

    internal async Task InstallAsync(PortableExecutable executable, ReleaseAsset release, CancellationToken cancellation,
        IProgress<double>? progress = null)
    {
        if (!executable.IsCurrent())
            throw new IOException(Translate("ExecutableChanged"));

        if (executable.Size == release.Size)
        {
            await using var current = File.OpenRead(executable.Path);
            var digest = await SHA256.HashDataAsync(current, cancellation).ConfigureAwait(false);
            if (CryptographicOperations.FixedTimeEquals(digest, release.Digest))
                throw new InvalidDataException(Translate("SameExecutable"));
        }

        var destination = executable.CreateDownloadPath();
        try
        {
            await DownloadAsync(release, destination, cancellation, progress).ConfigureAwait(false);
            ValidateExecutable(destination);
            executable.Install(destination, cancellation);
        }
        finally { PortableExecutable.TryDelete(destination); }
    }

    private async Task DownloadAsync(ReleaseAsset release, string destination, CancellationToken cancellation,
        IProgress<double>? progress)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        var token = deadline.Token;
        using var response = await client.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException(Translate("DownloadSizeMismatch"));

        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous);
        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long written = 0;
        var lastReported = Environment.TickCount64;
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            written += read;
            if (written > release.Size) throw new InvalidDataException(Translate("DownloadSizeExceeded"));
            checksum.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            var now = Environment.TickCount64;
            if (now - lastReported >= 80 || written == release.Size)
            {
                progress?.Report(written * 100d / release.Size);
                lastReported = now;
            }
        }
        if (written != release.Size || !CryptographicOperations.FixedTimeEquals(checksum.GetHashAndReset(), release.Digest))
            throw new InvalidDataException(Translate("DownloadChecksumMismatch"));
        await output.FlushAsync(token).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private static void ValidateExecutable(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        stream.ReadExactly(header);
        if (OperatingSystem.IsWindows() && header[..2].SequenceEqual("MZ"u8))
        {
            var offset = BinaryPrimitives.ReadInt32LittleEndian(header[60..]);
            if (offset >= 64 && offset <= stream.Length - 6)
            {
                stream.Position = offset;
                stream.ReadExactly(header[..6]);
                if (header[..4].SequenceEqual("PE\0\0"u8) && BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) == 0x8664)
                    return;
            }
        }
        else if (OperatingSystem.IsLinux() && header[..4].SequenceEqual("\u007FELF"u8)
            && header[4] == 2 && header[5] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == 62)
        {
            return;
        }
        throw new InvalidDataException(Translate("InvalidExecutable"));
    }
}
