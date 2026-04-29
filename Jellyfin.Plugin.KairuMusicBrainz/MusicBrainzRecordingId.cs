using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.KairuMusicBrainz;

/// <summary>
/// MusicBrainz recording id.
/// </summary>
public class MusicBrainzRecordingId : IExternalId
{
    /// <inheritdoc />
    public string ProviderName => "KairuMusicBrainz";

    /// <inheritdoc />
    public string Key => MetadataProvider.MusicBrainzRecording.ToString();

    /// <inheritdoc />
    public ExternalIdMediaType? Type => ExternalIdMediaType.Recording;

    /// <inheritdoc />
    public bool Supports(IHasProviderIds item) => item is Audio;
}
