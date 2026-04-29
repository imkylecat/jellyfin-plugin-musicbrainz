using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using Jellyfin.Plugin.KairuMusicBrainz.Configuration;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Providers;
using MetaBrainz.MusicBrainz;
using MetaBrainz.MusicBrainz.Interfaces.Entities;
using MetaBrainz.MusicBrainz.Interfaces.Searches;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KairuMusicBrainz;

/// <summary>
/// MusicBrainz audio track metadata provider.
/// </summary>
public class MusicBrainzAudioProvider : IRemoteMetadataProvider<Audio, SongInfo>, IHasOrder, IDisposable
{
    private readonly ILogger<MusicBrainzAudioProvider> _logger;
    private Query _musicBrainzQuery;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicBrainzAudioProvider"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public MusicBrainzAudioProvider(ILogger<MusicBrainzAudioProvider> logger)
    {
        _logger = logger;
        _musicBrainzQuery = new Query();
        ReloadConfig(null, Plugin.Instance!.Configuration);
        Plugin.Instance!.ConfigurationChanged += ReloadConfig;
    }

    /// <inheritdoc />
    public string Name => "KairuMusicBrainz";

    /// <inheritdoc />
    public int Order => 0;

    private void ReloadConfig(object? sender, BasePluginConfiguration e)
    {
        var configuration = (PluginConfiguration)e;
        if (Uri.TryCreate(configuration.Server, UriKind.Absolute, out var server))
        {
            Query.DefaultServer = server.DnsSafeHost;
            Query.DefaultPort = server.Port;
            Query.DefaultUrlScheme = server.Scheme;
        }
        else
        {
            _logger.LogWarning("Invalid MusicBrainz server specified, falling back to official server");
            var defaultServer = new Uri(PluginConfiguration.DefaultServer);
            Query.DefaultServer = defaultServer.Host;
            Query.DefaultPort = defaultServer.Port;
            Query.DefaultUrlScheme = defaultServer.Scheme;
        }

        Query.DelayBetweenRequests = configuration.RateLimit;
        _musicBrainzQuery = new Query();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SongInfo searchInfo, CancellationToken cancellationToken)
    {
        var recordingId = searchInfo.GetProviderId(MetadataProvider.MusicBrainzRecording)
                       ?? searchInfo.GetProviderId(MetadataProvider.MusicBrainzTrack);

        if (!string.IsNullOrEmpty(recordingId))
        {
            var recording = await _musicBrainzQuery.LookupRecordingAsync(
                new Guid(recordingId),
                Include.Artists,
                null,
                null,
                cancellationToken).ConfigureAwait(false);
            return GetRecordingResult(recording).SingleItemAsEnumerable();
        }

        var artistName = searchInfo.Artists.FirstOrDefault()
                      ?? searchInfo.AlbumArtists.FirstOrDefault()
                      ?? string.Empty;

        if (!string.IsNullOrEmpty(searchInfo.Name))
        {
            var query = string.IsNullOrEmpty(artistName)
                ? $"\"{searchInfo.Name}\""
                : $"\"{searchInfo.Name}\" AND artist:\"{artistName}\"";

            var searchResults = await _musicBrainzQuery.FindRecordingsAsync(query, null, null, false, cancellationToken)
                .ConfigureAwait(false);
            if (searchResults.Results.Count > 0)
            {
                return GetRecordingSearchResults(searchResults.Results);
            }
        }

        return Enumerable.Empty<RemoteSearchResult>();
    }

    private RemoteSearchResult GetRecordingResult(IRecording recording)
    {
        var result = new RemoteSearchResult
        {
            Name = recording.Title,
            ProductionYear = recording.FirstReleaseDate?.Year,
            PremiereDate = recording.FirstReleaseDate?.NearestDate,
            SearchProviderName = Name
        };

        result.SetProviderId(MetadataProvider.MusicBrainzRecording, recording.Id.ToString());

        var artistCredits = recording.ArtistCredit;
        if (artistCredits is not null && artistCredits.Count > 0)
        {
            result.Artists = artistCredits
                .Select(c => new RemoteSearchResult { Name = c.Name ?? c.Artist?.Name })
                .ToArray();
        }

        return result;
    }

    private IEnumerable<RemoteSearchResult> GetRecordingSearchResults(IEnumerable<ISearchResult<IRecording>>? results)
    {
        if (results is null)
        {
            yield break;
        }

        foreach (var r in results)
        {
            yield return GetRecordingResult(r.Item);
        }
    }

    /// <inheritdoc />
    public async Task<MetadataResult<Audio>> GetMetadata(SongInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<Audio> { Item = new Audio() };

        var recordingId = info.GetProviderId(MetadataProvider.MusicBrainzRecording)
                       ?? info.GetProviderId(MetadataProvider.MusicBrainzTrack);
        var albumId = info.GetProviderId(MetadataProvider.MusicBrainzAlbum);

        IRelease? fullRelease = null;

        if (string.IsNullOrWhiteSpace(recordingId) && !string.IsNullOrWhiteSpace(albumId))
        {
            // Album was identified — look up the release and match this track by position or name.
            fullRelease = await _musicBrainzQuery.LookupReleaseAsync(
                new Guid(albumId),
                Include.Artists | Include.Recordings,
                cancellationToken).ConfigureAwait(false);

            ITrack? matchedTrack = null;
            foreach (var medium in fullRelease.Media ?? Enumerable.Empty<IMedium>())
            {
                foreach (var track in medium.Tracks ?? Enumerable.Empty<ITrack>())
                {
                    if ((info.IndexNumber.HasValue && track.Position == info.IndexNumber)
                        || string.Equals(track.Title, info.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedTrack = track;
                        break;
                    }
                }

                if (matchedTrack is not null)
                {
                    break;
                }
            }

            recordingId = matchedTrack?.Recording?.Id.ToString();
        }

        if (string.IsNullOrWhiteSpace(recordingId))
        {
            // Last resort: search by name + artist.
            var artistName = info.Artists.FirstOrDefault()
                          ?? info.AlbumArtists.FirstOrDefault()
                          ?? string.Empty;

            if (!string.IsNullOrEmpty(info.Name) && !string.IsNullOrEmpty(artistName))
            {
                var searchResults = await _musicBrainzQuery.FindRecordingsAsync(
                    $"\"{info.Name}\" AND artist:\"{artistName}\"", null, null, false, cancellationToken)
                    .ConfigureAwait(false);
                if (searchResults.Results.Count > 0)
                {
                    recordingId = searchResults.Results[0].Item.Id.ToString();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(recordingId))
        {
            return result;
        }

        var recording = await _musicBrainzQuery.LookupRecordingAsync(
            new Guid(recordingId),
            Include.Artists | Include.Releases,
            null,
            null,
            cancellationToken).ConfigureAwait(false);

        result.HasMetadata = true;
        result.Item.Name = recording.Title ?? result.Item.Name;
        result.Item.PremiereDate = recording.FirstReleaseDate?.NearestDate;
        result.Item.ProductionYear = recording.FirstReleaseDate?.Year;
        result.Item.SetProviderId(MetadataProvider.MusicBrainzRecording, recordingId);

        var artistCredits = recording.ArtistCredit;
        if (artistCredits is not null && artistCredits.Count > 0)
        {
            result.Item.Artists = artistCredits
                .Select(c => c.Name ?? c.Artist?.Name)
                .OfType<string>()
                .ToArray();
        }

        // Reuse the release we already fetched, or find the right one from the recording's release list.
        if (fullRelease is null)
        {
            var releases = recording.Releases;
            if (releases is null || releases.Count == 0)
            {
                return result;
            }

            IRelease targetRelease = releases.FirstOrDefault(r => r.Id.ToString() == albumId) ?? releases[0];
            fullRelease = await _musicBrainzQuery.LookupReleaseAsync(
                targetRelease.Id,
                Include.Artists | Include.Recordings,
                cancellationToken).ConfigureAwait(false);
        }

        result.Item.Album = fullRelease.Title;
        result.Item.SetProviderId(MetadataProvider.MusicBrainzAlbum, fullRelease.Id.ToString());

        var albumArtistCredits = fullRelease.ArtistCredit;
        if (albumArtistCredits is not null && albumArtistCredits.Count > 0)
        {
            result.Item.AlbumArtists = albumArtistCredits
                .Select(c => c.Name ?? c.Artist?.Name)
                .OfType<string>()
                .ToArray();
        }

        if (fullRelease.Media is not null)
        {
            foreach (var medium in fullRelease.Media)
            {
                if (medium.Tracks is null)
                {
                    continue;
                }

                var track = medium.Tracks.FirstOrDefault(t => t.Recording?.Id == recording.Id);
                if (track is not null)
                {
                    result.Item.ParentIndexNumber = medium.Position;
                    result.Item.IndexNumber = track.Position;
                    break;
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => throw new NotImplementedException();

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Dispose all resources.
    /// </summary>
    /// <param name="disposing">Whether to dispose.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _musicBrainzQuery.Dispose();
        }
    }
}
