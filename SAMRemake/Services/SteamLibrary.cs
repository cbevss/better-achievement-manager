// Game list + ownership logic ported from SAM.Picker/GamePicker.cs by gibbed — zlib license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Xml.XPath;

namespace SAMRemake.Services
{
    public sealed class GameEntry
    {
        public uint Id { get; init; }
        public string Type { get; init; }
        public string Name { get; set; }
        public string CapsuleUrl { get; set; }
    }

    /// <summary>The UI process's own Steam connection (app id 0), used for the library only.</summary>
    public sealed class SteamLibrary : IDisposable
    {
        private const string GameListUrl = "https://gib.me/sam/games.xml";

        private readonly object _lock = new();
        private SAM.API.Client _client;
        private SAM.API.Callbacks.AppDataChanged _appDataChanged;

        public event Action<uint, string> AppNameChanged;

        public static string DataFolder
        {
            get
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AchievementManager");
                Directory.CreateDirectory(path);
                return path;
            }
        }

        /// <summary>Throws <see cref="SAM.API.ClientInitializeException"/> when Steam isn't available.</summary>
        public void Connect()
        {
            lock (_lock)
            {
                if (_client != null)
                {
                    return;
                }
                var client = new SAM.API.Client();
                try
                {
                    client.Initialize(0);
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
                _client = client;
                _appDataChanged = client.CreateAndRegisterCallback<SAM.API.Callbacks.AppDataChanged>();
                _appDataChanged.OnRun += OnAppDataChanged;
            }
        }

        public void RunCallbacks()
        {
            lock (_lock)
            {
                _client?.RunCallbacks(false);
            }
        }

        private void OnAppDataChanged(SAM.API.Types.AppDataChanged param)
        {
            if (param.Result == false)
            {
                return;
            }
            var name = _client.SteamApps001.GetAppData(param.Id, "name");
            if (string.IsNullOrEmpty(name) == false)
            {
                AppNameChanged?.Invoke(param.Id, name);
            }
        }

        public bool Owns(uint id)
        {
            lock (_lock)
            {
                return _client.SteamApps008.IsSubscribedApp(id);
            }
        }

        public GameEntry CreateEntry(uint id, string type)
        {
            lock (_lock)
            {
                var name = _client.SteamApps001.GetAppData(id, "name");
                return new GameEntry
                {
                    Id = id,
                    Type = type,
                    Name = string.IsNullOrWhiteSpace(name) ? $"App {id}" : name,
                    CapsuleUrl = GetCapsuleUrl(id),
                };
            }
        }

        private string GetCapsuleUrl(uint id)
        {
            var language = _client.SteamApps008.GetCurrentGameLanguage();
            var candidate = _client.SteamApps001.GetAppData(id, $"small_capsule/{language}");
            if (string.IsNullOrEmpty(candidate) == false)
            {
                return $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/{candidate}";
            }
            if (language != "english")
            {
                candidate = _client.SteamApps001.GetAppData(id, "small_capsule/english");
                if (string.IsNullOrEmpty(candidate) == false)
                {
                    return $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/{candidate}";
                }
            }
            candidate = _client.SteamApps001.GetAppData(id, "logo");
            if (string.IsNullOrEmpty(candidate) == false)
            {
                return $"https://cdn.steamstatic.com/steamcommunity/public/images/apps/{id}/{candidate}.jpg";
            }
            return null;
        }

        public static string GetHeroUrl(uint id) =>
            $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/library_hero.jpg";

        public static string GetHeaderUrl(uint id) =>
            $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/header.jpg";

        /// <summary>Downloads SAM's list of games with achievements and keeps the ones you own.</summary>
        public async Task<(List<GameEntry> Games, string Warning)> LoadOwnedGamesAsync(IProgress<string> progress)
        {
            string warning = null;
            var cachePath = Path.Combine(DataFolder, "games.xml");
            byte[] bytes = null;

            progress.Report("Downloading the game list…");
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                bytes = await http.GetByteArrayAsync(GameListUrl).ConfigureAwait(false);
                await File.WriteAllBytesAsync(cachePath, bytes).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (File.Exists(cachePath))
                {
                    bytes = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                    warning = "Couldn't reach the game list server, so this is the list from your last visit.";
                }
                else
                {
                    warning = "Couldn't download the game list. Add games by app ID below, or refresh when you're online.";
                }
            }

            var candidates = new List<KeyValuePair<uint, string>>();
            if (bytes != null)
            {
                try
                {
                    using var stream = new MemoryStream(bytes, false);
                    var navigator = new XPathDocument(stream).CreateNavigator();
                    var nodes = navigator.Select("/games/game");
                    while (nodes.MoveNext())
                    {
                        var type = nodes.Current.GetAttribute("type", "");
                        candidates.Add(new((uint)nodes.Current.ValueAsLong, string.IsNullOrEmpty(type) ? "normal" : type));
                    }
                }
                catch (Exception)
                {
                    warning = "The game list was damaged. Refresh to download it again.";
                }
            }

            if (candidates.Count == 0)
            {
                candidates.Add(new(480, "normal")); // Spacewar, as in the original.
            }

            progress.Report("Checking which games you own…");
            var games = await Task.Run(() =>
            {
                var result = new Dictionary<uint, GameEntry>();
                foreach (var (id, type) in candidates)
                {
                    if (result.ContainsKey(id) || Owns(id) == false)
                    {
                        continue;
                    }
                    result[id] = CreateEntry(id, type);
                }
                return result.Values.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }).ConfigureAwait(false);

            return (games, warning);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _client?.Dispose();
                _client = null;
            }
        }
    }
}
