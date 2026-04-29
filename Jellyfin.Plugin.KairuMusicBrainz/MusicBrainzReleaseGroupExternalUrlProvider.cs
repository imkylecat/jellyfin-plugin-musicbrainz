using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.KairuMusicBrainz;

/// <summary>
/// External release group URLs for MusicBrainz.
/// </summary>
public class MusicBrainzReleaseGroupExternalUrlProvider : IExternalUrlProvider
{
    /// <summary>
    /// Gets the provider name.
    /// </summary>
    public string Name => "MusicBrainz Release Group";

    /// <summary>
    /// Gets the external URLs for the given item.
    /// </summary>
    /// <param name="item">The media item.</param>
    /// <returns>External URL strings.</returns>
    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (item is MusicAlbum)
        {
            if (item.TryGetProviderId(MetadataProvider.MusicBrainzReleaseGroup, out var externalId))
            {
                yield return Plugin.Instance!.Configuration.Server + $"/release-group/{externalId}";
            }
        }
    }
}
