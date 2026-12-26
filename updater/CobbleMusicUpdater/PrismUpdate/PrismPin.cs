using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CobbleMusicUpdater;

/// <summary>The two kinds of Windows build Prism publishes. MinGW brings everything it needs; MSVC needs Microsoft's runtime on the PC.</summary>
internal enum PrismFlavour
{
    MinGw,
    Msvc
}

/// <summary>One official file of a Prism release: its exact name, size and SHA-256.</summary>
internal sealed record PrismPinFile(string Name, long Size, string Sha256);

/// <summary>
/// 1.2.29: the one Prism version this updater may put in: a version the team has tried with the pack, never simply the newest.
/// The portable zip serves both kinds of Prism: the installer's kind holds the same files (compared for 12.0.0: only
/// portable.txt and the list in manifest.txt differ), and portable.txt is never taken from it.
/// </summary>
internal sealed partial record PrismPin(string VersionText, PrismPinFile MinGw, PrismPinFile Msvc)
{
    /// <summary>Sizes and hashes of the files as downloaded on 2026-12-25; the hashes equal the ones GitHub's API names.</summary>
    public static readonly PrismPin Compiled = new("12.0.0",
        new("PrismLauncher-Windows-MinGW-w64-Portable-12.0.0.zip", 24776780, "5bbcca31731ec5e267e8492899f51f983b4ee2ba79e220d1ba467c651073e593"),
        new("PrismLauncher-Windows-MSVC-Portable-12.0.0.zip", 20623717, "459d5165552873ad2a1cb07525b88a230fe317902fbcd0c8dc4b67e5321296eb"));

    public Version Version => ParseVersion(VersionText) ?? throw new InvalidDataException("The pinned Prism version is not a version.");

    public PrismPinFile FileFor(PrismFlavour flavour) => flavour == PrismFlavour.Msvc ? Msvc : MinGw;

    /// <summary>Only Prism's own release page; the signed list names files, never addresses.</summary>
    public Uri UriFor(PrismPinFile file) =>
        new($"https://github.com/PrismLauncher/PrismLauncher/releases/download/{VersionText}/{file.Name}");

    /// <summary>"9.4" and "12.0.0" as three numbers, so 12.0 and 12.0.0 are the same version. Null = not a version.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (text is null || !VersionPattern().IsMatch(text))
        {
            return null;
        }
        int[] parts = [.. text.Split('.').Select(int.Parse)];
        return new Version(parts[0], parts.Length > 1 ? parts[1] : 0, parts.Length > 2 ? parts[2] : 0);
    }

    [GeneratedRegex(@"\A[0-9]{1,4}(\.[0-9]{1,4}){0,2}\z")]
    private static partial Regex VersionPattern();
}

/// <summary>
/// The signed list that can name a later Prism without a new updater: updater/channel/prism.json with prism.sig, the same key and
/// signature form as stable.json. It is a document of its own because stable.json and next.json are read strictly by every older
/// updater and by the pinned bootstrap, so a new field there would stop them all. Missing, unsigned, unreadable or not newer than
/// the version in this executable = this executable's version counts.
/// </summary>
internal static partial class PrismPinChannel
{
    internal const int MaximumDocumentBytes = 16 * 1024;
    internal const int MaximumSignatureBytes = 4 * 1024;
    private const long SmallestFile = 1024 * 1024;
    private const long LargestFile = 512L * 1024 * 1024;

    internal static readonly Uri DocumentUri = new($"https://raw.githubusercontent.com/{BuildInfo.DefaultRepository}/main/updater/channel/prism.json");
    internal static readonly Uri SignatureUri = new($"https://raw.githubusercontent.com/{BuildInfo.DefaultRepository}/main/updater/channel/prism.sig");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    internal sealed class Document
    {
        [JsonRequired] public int SchemaVersion { get; set; }
        [JsonRequired] public string Version { get; set; } = "";
        [JsonRequired] public string MinimumUpdaterVersion { get; set; } = "";
        [JsonRequired] public PrismPinFile MinGw { get; set; } = null!;
        [JsonRequired] public PrismPinFile Msvc { get; set; } = null!;
    }

    /// <summary>Checks the signature first, then every field. Throws <see cref="InvalidDataException"/> for anything unexpected.</summary>
    internal static PrismPin VerifyAndParse(byte[] document, byte[] signature, Version ownVersion)
    {
        if (document.Length is 0 or > MaximumDocumentBytes || signature.Length is 0 or > MaximumSignatureBytes)
        {
            throw new InvalidDataException("The signed Prism list has an unexpected size.");
        }
        try
        {
            DetachedSignature? detached = JsonSerializer.Deserialize<DetachedSignature>(signature, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            if (detached is null || !ManifestSecurity.Verify(document, detached))
            {
                throw new InvalidDataException("The Prism list is not validly signed.");
            }
            Document parsed = JsonSerializer.Deserialize<Document>(document, JsonOptions) ?? throw new InvalidDataException("The Prism list is empty.");
            if (parsed.SchemaVersion != 1 || PrismPin.ParseVersion(parsed.Version) is null
                || !System.Version.TryParse(parsed.MinimumUpdaterVersion, out Version? minimum) || !IsFile(parsed.MinGw) || !IsFile(parsed.Msvc))
            {
                throw new InvalidDataException("The Prism list has a field this updater does not accept.");
            }
            if (minimum > ownVersion)
            {
                throw new InvalidDataException($"The Prism list needs updater {minimum} or later.");
            }
            return new PrismPin(parsed.Version, parsed.MinGw, parsed.Msvc);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The Prism list cannot be read: " + exception.Message, exception);
        }
    }

    private static bool IsFile(PrismPinFile? file) => file is not null && file.Name is not null && file.Sha256 is not null
        && NamePattern().IsMatch(file.Name) && file.Size is >= SmallestFile and <= LargestFile && HashPattern().IsMatch(file.Sha256);

    /// <summary>The version that counts on this PC: the one in this executable, or a newer one from the last signed list that was fetched.</summary>
    internal static PrismPin Best(string root, Version ownVersion, Action<string> log)
    {
        try
        {
            string document = Path.Combine(root, "prism.json");
            string signature = Path.Combine(root, "prism.sig");
            if (File.Exists(document) && File.Exists(signature))
            {
                PrismPin signed = VerifyAndParse(File.ReadAllBytes(document), File.ReadAllBytes(signature), ownVersion);
                if (signed.Version > PrismPin.Compiled.Version)
                {
                    return signed;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log($"the stored Prism list does not count ({exception.Message}); using {PrismPin.Compiled.VersionText}.");
        }
        return PrismPin.Compiled;
    }

    /// <summary>Fetches the signed list and keeps it for <see cref="Best"/>. A missing list is normal: nothing newer is pinned.</summary>
    internal static async Task RefreshAsync(HttpClient http, string root, Version ownVersion, CancellationToken cancellationToken)
    {
        byte[]? document = await UpdaterPrestagePreparer.FetchSmallAsync(http, DocumentUri, MaximumDocumentBytes, cancellationToken);
        byte[]? signature = document is null ? null : await UpdaterPrestagePreparer.FetchSmallAsync(http, SignatureUri, MaximumSignatureBytes, cancellationToken);
        if (document is null || signature is null)
        {
            return;
        }
        _ = VerifyAndParse(document, signature, ownVersion);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        // The signature first: a stop in between leaves a pair that does not verify, and then this executable's version counts.
        UpdaterPrestage.WriteAllBytesAtomically(Path.Combine(root, "prism.sig"), signature);
        UpdaterPrestage.WriteAllBytesAtomically(Path.Combine(root, "prism.json"), document);
    }

    [GeneratedRegex(@"\APrismLauncher-Windows-[A-Za-z0-9._-]{1,120}\.zip\z")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z")]
    private static partial Regex HashPattern();
}
