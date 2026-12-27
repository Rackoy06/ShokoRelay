using System.Text.RegularExpressions;

namespace ShokoRelay.Helpers;

/// <summary>Classifies Plex-detectable local artwork names and decides when VFS may expose them.</summary>
public static partial class LocalArtworkPolicy
{
    /// <summary>Plex-detectable local artwork categories used by Relay's VFS.</summary>
    public enum ArtworkKind
    {
        /// <summary>Show poster names such as poster, folder, and show.</summary>
        Poster,

        /// <summary>Show backdrop names such as art, backdrop, background, and fanart.</summary>
        Backdrop,

        /// <summary>Show logo names such as clearlogo and logo.</summary>
        Logo,

        /// <summary>Season poster names such as Season01 or Season-Specials-Poster.</summary>
        SeasonPoster,

        /// <summary>Episode artwork that shares a video base name.</summary>
        EpisodeArtwork,

        /// <summary>A non-artwork sidecar such as NFO, subtitles, or an unrecognized image name.</summary>
        NotArtwork,
    }

    /// <summary>Show poster base names recognized by Plex.</summary>
    public static readonly string[] PosterNames = ["poster", "folder", "show"];

    /// <summary>Show backdrop base names recognized by Plex.</summary>
    public static readonly string[] BackdropNames = ["art", "backdrop", "background", "fanart"];

    /// <summary>Show logo base names recognized by Plex.</summary>
    public static readonly string[] LogoNames = ["clearlogo", "logo"];

    /// <summary>Regex matching numbered Plex artwork variants such as poster-1.</summary>
    [GeneratedRegex(@"^(poster|folder|show|art|backdrop|background|fanart|clearlogo|logo)(-\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedArtworkRegex();

    /// <summary>Regex matching Plex season poster names.</summary>
    [GeneratedRegex(@"^(Season\d+|Season-Specials-Poster)$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonPosterRegex();

    /// <summary>Classifies a file name as a Plex-detectable artwork type.</summary>
    /// <param name="fileName">The file name or base name to classify.</param>
    /// <param name="episodeBaseNames">Optional episode video base names used to detect episode artwork.</param>
    /// <returns>The artwork kind, or <see cref="ArtworkKind.NotArtwork"/>.</returns>
    public static ArtworkKind Classify(string? fileName, IReadOnlySet<string>? episodeBaseNames = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return ArtworkKind.NotArtwork;

        string baseName = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(baseName))
            return ArtworkKind.NotArtwork;

        if (SeasonPosterRegex().IsMatch(baseName) || baseName.Equals("Specials", StringComparison.OrdinalIgnoreCase))
            return ArtworkKind.SeasonPoster;

        var numbered = NumberedArtworkRegex().Match(baseName);
        if (numbered.Success)
        {
            string stem = numbered.Groups[1].Value;
            if (PosterNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
                return ArtworkKind.Poster;
            if (BackdropNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
                return ArtworkKind.Backdrop;
            if (LogoNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
                return ArtworkKind.Logo;
        }

        if (episodeBaseNames != null && episodeBaseNames.Contains(baseName) && PlexConstants.LocalMediaAssets.Artwork.ContainsKey(Path.GetExtension(fileName)))
            return ArtworkKind.EpisodeArtwork;

        return ArtworkKind.NotArtwork;
    }

    /// <summary>Returns whether a classified local artwork file may be linked into the Plex-scanned VFS.</summary>
    /// <param name="kind">The classified artwork kind.</param>
    /// <param name="hasUsableRemoteImage">Whether Shoko or an external provider already has a usable image of the corresponding type.</param>
    /// <returns><c>true</c> when the local file should be exposed.</returns>
    public static bool ShouldExpose(ArtworkKind kind, bool hasUsableRemoteImage) => kind == ArtworkKind.NotArtwork || !hasUsableRemoteImage;

    /// <summary>Returns whether a VFS file name is a generated artwork link rather than user-managed physical media.</summary>
    /// <param name="vfsPath">The path inside a Relay VFS folder.</param>
    /// <param name="vfsRoot">The managed VFS root that must contain <paramref name="vfsPath"/>.</param>
    /// <returns><c>true</c> when the path is a Plex-detectable artwork name under the VFS root.</returns>
    public static bool IsGeneratedVfsArtworkPath(string vfsPath, string vfsRoot)
    {
        if (string.IsNullOrWhiteSpace(vfsPath) || string.IsNullOrWhiteSpace(vfsRoot))
            return false;
        if (!VfsShared.IsPathUnderDirectory(Path.GetFullPath(vfsPath), Path.GetFullPath(vfsRoot)))
            return false;
        ArtworkKind kind = Classify(Path.GetFileName(vfsPath));
        return kind is not ArtworkKind.NotArtwork and not ArtworkKind.EpisodeArtwork;
    }

    /// <summary>Maps an artwork kind to the Shoko image type Plex would otherwise override.</summary>
    /// <param name="kind">The local artwork kind.</param>
    /// <returns>The matching Shoko image type, or <c>null</c> for non-artwork files.</returns>
    public static ImageEntityType? ToImageType(ArtworkKind kind) =>
        kind switch
        {
            ArtworkKind.Poster or ArtworkKind.SeasonPoster => ImageEntityType.Primary,
            ArtworkKind.Backdrop or ArtworkKind.EpisodeArtwork => ImageEntityType.Backdrop,
            ArtworkKind.Logo => ImageEntityType.Logo,
            _ => null,
        };
}
