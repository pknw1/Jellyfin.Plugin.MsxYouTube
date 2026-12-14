using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.MsxYouTube.Configuration;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>What moved over when the old single-user data was handed to a user.</summary>
public record LegacyAdoptionResult(int Channels, int Playlists);

/// <summary>
/// Keeps each Jellyfin user's data in its own JSON file:
///   &lt;plugin configurations folder&gt;/Jellyfin.Plugin.MsxYouTube/users/&lt;userId&gt;.json
/// Files are loaded on first use and kept in memory. Every change is written straight back, via a
/// temporary file, so a crash cannot leave a half-written file behind.
/// One lock covers all users: this plugin serves a household, not thousands of people.
/// </summary>
public class UserDataStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _usersDirectory;
    private readonly object _lock = new();
    private readonly Dictionary<Guid, UserData> _loadedUsers = new();
    private bool _allUsersLoaded;

    public UserDataStore(IApplicationPaths applicationPaths)
    {
        _usersDirectory = Path.Combine(applicationPaths.PluginConfigurationsPath, "Jellyfin.Plugin.MsxYouTube", "users");
        Directory.CreateDirectory(_usersDirectory);
    }

    /// <summary>
    /// The user's data, created with defaults on first use. The returned object is shared and live:
    /// read single values from it freely, but make changes only through <see cref="Update"/>.
    /// </summary>
    public UserData Get(Guid userId)
    {
        lock (_lock)
        {
            return GetUnlocked(userId);
        }
    }

    /// <summary>Runs a read while holding the lock, so lists cannot change halfway through.</summary>
    public T Read<T>(Guid userId, Func<UserData, T> read)
    {
        lock (_lock)
        {
            return read(GetUnlocked(userId));
        }
    }

    /// <summary>Applies a change to one user's data and saves it.</summary>
    public void Update(Guid userId, Action<UserData> change)
    {
        lock (_lock)
        {
            var data = GetUnlocked(userId);
            change(data);
            Save(userId, data);
        }
    }

    /// <summary>Finds which user an access key belongs to, or null if no user has it.</summary>
    public Guid? FindUserIdByAccessKey(string providedKey)
    {
        var providedBytes = Encoding.UTF8.GetBytes(providedKey);

        lock (_lock)
        {
            EnsureAllUsersLoaded();

            Guid? match = null;
            foreach (var (userId, data) in _loadedUsers)
            {
                var storedBytes = Encoding.UTF8.GetBytes(data.Settings.AccessKey);

                // Compared in constant time, and without stopping early, so timing reveals nothing.
                if (storedBytes.Length > 0 && CryptographicOperations.FixedTimeEquals(providedBytes, storedBytes))
                {
                    match = userId;
                }
            }

            return match;
        }
    }

    /// <summary>Gives the user a new access key (their old MSX addresses stop working).</summary>
    public string RegenerateAccessKey(Guid userId)
    {
        var newKey = CreateAccessKey();
        Update(userId, data => data.Settings.AccessKey = newKey);
        return newKey;
    }

    /// <summary>
    /// One-time migration: moves the data of the old single-user plugin (kept in the global configuration)
    /// into this user's file, then empties it there. The old access key is carried over so addresses already
    /// set up in Media Station X keep working. The caller saves the global configuration afterwards.
    /// </summary>
    public LegacyAdoptionResult AdoptLegacyData(Guid userId, PluginConfiguration legacy)
    {
        lock (_lock)
        {
            EnsureAllUsersLoaded();
            var data = GetUnlocked(userId);

            if (!string.IsNullOrWhiteSpace(legacy.YouTubeApiKey))
            {
                data.Settings.YouTubeApiKey = legacy.YouTubeApiKey;
            }

            // Keep the old key only if nobody else already uses it (it is unique by construction otherwise).
            var oldKeyIsFree = !_loadedUsers.Any(other =>
                other.Key != userId && other.Value.Settings.AccessKey == legacy.AccessKey);
            if (!string.IsNullOrWhiteSpace(legacy.AccessKey) && oldKeyIsFree)
            {
                data.Settings.AccessKey = legacy.AccessKey;
            }

            var channelsAdded = 0;
            foreach (var channel in legacy.SavedChannels)
            {
                if (data.SavedChannels.All(existing => existing.ChannelId != channel.ChannelId))
                {
                    data.SavedChannels.Add(channel);
                    channelsAdded++;
                }
            }

            var playlistsAdded = 0;
            foreach (var playlist in legacy.SavedPlaylists)
            {
                if (data.SavedPlaylists.All(existing => existing.Id != playlist.Id))
                {
                    data.SavedPlaylists.Add(playlist);
                    playlistsAdded++;
                }
            }

            Save(userId, data);

            // The data now lives with the user; clear the old copy so it cannot be adopted twice.
            legacy.YouTubeApiKey = string.Empty;
            legacy.AccessKey = string.Empty;
            legacy.SavedChannels = new List<SavedYouTubeChannel>();
            legacy.SavedPlaylists = new List<SavedYouTubePlaylist>();

            return new LegacyAdoptionResult(channelsAdded, playlistsAdded);
        }
    }

    // ---------------------------------------------------------------------
    // Loading and saving (callers hold the lock)
    // ---------------------------------------------------------------------

    private UserData GetUnlocked(Guid userId)
    {
        if (_loadedUsers.TryGetValue(userId, out var loaded))
        {
            return loaded;
        }

        var path = FilePath(userId);
        var data = File.Exists(path) ? TryLoad(path) : null;
        var isNew = data is null;
        data ??= new UserData();

        var filledDefaults = FillMissingSettings(data.Settings);
        _loadedUsers[userId] = data;

        if (isNew || filledDefaults)
        {
            Save(userId, data);
        }

        return data;
    }

    /// <summary>
    /// New users start from the administrator's defaults and get their own random access key.
    /// Returns true if anything had to be filled in.
    /// </summary>
    private static bool FillMissingSettings(UserSettings settings)
    {
        var defaults = Plugin.Instance!.Configuration;
        var changed = false;

        if (string.IsNullOrEmpty(settings.AccessKey))
        {
            settings.AccessKey = CreateAccessKey();
            changed = true;
        }

        if (string.IsNullOrEmpty(settings.PlayerPluginUrl))
        {
            settings.PlayerPluginUrl = defaults.PlayerPluginUrl;
            changed = true;
        }

        if (string.IsNullOrEmpty(settings.MsxWebAppUrl))
        {
            settings.MsxWebAppUrl = defaults.MsxWebAppUrl;
            changed = true;
        }

        return changed;
    }

    private UserData? TryLoad(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<UserData>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection rather than overwriting someone's data.
            File.Move(path, $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}");
            return null;
        }
    }

    private void Save(Guid userId, UserData data)
    {
        var path = FilePath(userId);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(data, JsonOptions));
        File.Move(temporaryPath, path, overwrite: true);
    }

    private void EnsureAllUsersLoaded()
    {
        if (_allUsersLoaded)
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(_usersDirectory, "*.json"))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var userId))
            {
                GetUnlocked(userId);
            }
        }

        _allUsersLoaded = true;
    }

    private string FilePath(Guid userId) => Path.Combine(_usersDirectory, $"{userId:N}.json");

    /// <summary>128 random bits as hex: unguessable, and safe to put in a URL.</summary>
    private static string CreateAccessKey() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
