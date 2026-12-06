using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using SAMRemake.Schema;

namespace SAMRemake.Worker
{
    /// <summary>
    /// Headless helper process: binds Steam to one app id and does the per-game work
    /// the original SAM.Game.exe did, driven over stdin/stdout.
    /// </summary>
    internal sealed class WorkerHost
    {
        private readonly long _appId;
        private readonly StreamWriter _out;
        private readonly BlockingCollection<WorkerCommand> _commands = new();
        private SAM.API.Client _client;
        private bool _awaitingStats;
        private DateTime _statsRequestedAt;

        private WorkerHost(long appId)
        {
            _appId = appId;
            _out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        }

        public static int Run(long appId)
        {
            return new WorkerHost(appId).Main();
        }

        private int Main()
        {
            using var client = new SAM.API.Client();
            _client = client;
            try
            {
                client.Initialize(_appId);
            }
            catch (SAM.API.ClientInitializeException e)
            {
                Send(new WorkerMessage
                {
                    Type = "fatal",
                    Message = e.Failure == SAM.API.ClientInitializeFailure.ConnectToGlobalUser
                        ? "Steam isn't running, or this game is locked because a Family Sharing account is playing it."
                        : e.Failure == SAM.API.ClientInitializeFailure.AppIdMismatch
                            ? "Steam couldn't switch to this game. Make sure you own it."
                            : $"Couldn't connect to Steam ({e.Message}).",
                });
                return 1;
            }
            catch (Exception e)
            {
                Send(new WorkerMessage { Type = "fatal", Message = $"Couldn't connect to Steam ({e.Message})." });
                return 1;
            }

            var statsCallback = client.CreateAndRegisterCallback<SAM.API.Callbacks.UserStatsReceived>();
            statsCallback.OnRun += OnUserStatsReceived;

            var reader = new Thread(ReadCommands) { IsBackground = true, Name = "stdin" };
            reader.Start();

            Send(new WorkerMessage
            {
                Type = "ready",
                GameName = client.SteamApps001.GetAppData((uint)_appId, "name"),
            });

            while (true)
            {
                client.RunCallbacks(false);

                if (_awaitingStats && DateTime.UtcNow - _statsRequestedAt > TimeSpan.FromSeconds(20))
                {
                    _awaitingStats = false;
                    Send(new WorkerMessage { Type = "error", Message = "Steam didn't send this game's stats in time. Try reloading." });
                }

                if (_commands.TryTake(out var command, 50))
                {
                    if (command == null || command.Cmd == "quit")
                    {
                        return 0;
                    }
                    Handle(command);
                }
            }
        }

        private void ReadCommands()
        {
            using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                try
                {
                    var command = JsonSerializer.Deserialize<WorkerCommand>(line, ProtocolJson.Options);
                    if (command != null)
                    {
                        _commands.Add(command);
                    }
                }
                catch (JsonException)
                {
                }
            }
            // The UI went away: shut down.
            _commands.Add(null);
        }

        private void Send(WorkerMessage message)
        {
            lock (_out)
            {
                _out.WriteLine(JsonSerializer.Serialize(message, ProtocolJson.Options));
            }
        }

        private void Handle(WorkerCommand command)
        {
            try
            {
                switch (command.Cmd)
                {
                    case "load":
                        RequestStats();
                        break;
                    case "store":
                        Store(command);
                        break;
                    case "reset":
                        if (_client.SteamUserStats.ResetAllStats(command.AchievementsToo) == false)
                        {
                            Send(new WorkerMessage { Type = "error", Message = "Steam refused to reset this game's stats." });
                            return;
                        }
                        Send(new WorkerMessage { Type = "reset" });
                        break;
                }
            }
            catch (Exception e)
            {
                Send(new WorkerMessage { Type = "error", Message = e.Message });
            }
        }

        private void RequestStats()
        {
            var steamId = _client.SteamUser.GetSteamId();
            var handle = _client.SteamUserStats.RequestUserStats(steamId);
            if (handle == SAM.API.CallHandle.Invalid)
            {
                Send(new WorkerMessage { Type = "error", Message = "Steam didn't accept the request for this game's stats." });
                return;
            }
            _awaitingStats = true;
            _statsRequestedAt = DateTime.UtcNow;
        }

        private void OnUserStatsReceived(SAM.API.Types.UserStatsReceived param)
        {
            if (_awaitingStats == false)
            {
                return;
            }
            _awaitingStats = false;

            if (param.Result != 1)
            {
                Send(new WorkerMessage
                {
                    Type = "error",
                    Message = param.Result == 2
                        ? "Steam returned a generic error. This usually means you don't own this game."
                        : $"Steam returned error {param.Result} while loading stats.",
                });
                return;
            }

            var language = _client.SteamApps008.GetCurrentGameLanguage();
            if (SchemaLoader.TryLoad(_appId, language, out var achievementDefs, out var statDefs) == false)
            {
                Send(new WorkerMessage
                {
                    Type = "error",
                    Message = "This game's achievement list isn't on your PC yet. Launch the game once from Steam, then reload.",
                });
                return;
            }

            var achievements = new List<AchievementData>();
            foreach (var def in achievementDefs)
            {
                if (string.IsNullOrEmpty(def.Id))
                {
                    continue;
                }
                if (_client.SteamUserStats.GetAchievementAndUnlockTime(def.Id, out bool achieved, out uint unlockTime) == false)
                {
                    continue;
                }
                achievements.Add(new AchievementData
                {
                    Id = def.Id,
                    Name = def.Name != null && def.Name.StartsWith("#", StringComparison.InvariantCulture) ? def.Id : def.Name,
                    Description = def.Name != null && def.Name.StartsWith("#", StringComparison.InvariantCulture) ? "" : def.Description,
                    IconNormal = string.IsNullOrEmpty(def.IconNormal) ? null : def.IconNormal,
                    IconLocked = string.IsNullOrEmpty(def.IconLocked) ? def.IconNormal : def.IconLocked,
                    IsAchieved = achieved,
                    UnlockTime = achieved ? unlockTime : 0,
                    Permission = def.Permission,
                    IsHidden = def.IsHidden,
                });
            }

            var stats = new List<StatData>();
            foreach (var def in statDefs)
            {
                if (string.IsNullOrEmpty(def.Id))
                {
                    continue;
                }
                double value;
                if (def.IsFloat)
                {
                    if (_client.SteamUserStats.GetStatValue(def.Id, out float f) == false)
                    {
                        continue;
                    }
                    value = f;
                }
                else
                {
                    if (_client.SteamUserStats.GetStatValue(def.Id, out int i) == false)
                    {
                        continue;
                    }
                    value = i;
                }
                stats.Add(new StatData
                {
                    Id = def.Id,
                    DisplayName = def.DisplayName,
                    IsFloat = def.IsFloat,
                    Value = value,
                    IncrementOnly = def.IncrementOnly,
                    Permission = def.Permission,
                    MinValue = def.MinValue,
                    MaxValue = def.MaxValue,
                });
            }

            Send(new WorkerMessage { Type = "loaded", Achievements = achievements, Stats = stats });
        }

        private void Store(WorkerCommand command)
        {
            int achievementCount = 0, statCount = 0;

            foreach (var change in command.Achievements ?? new List<AchievementChange>())
            {
                if (_client.SteamUserStats.SetAchievement(change.Id, change.Unlocked) == false)
                {
                    Send(new WorkerMessage { Type = "error", Message = $"Steam wouldn't change \"{change.Id}\". Nothing was saved." });
                    return;
                }
                achievementCount++;
            }

            foreach (var change in command.Stats ?? new List<StatChange>())
            {
                bool ok = change.IsFloat
                    ? _client.SteamUserStats.SetStatValue(change.Id, (float)change.Value)
                    : _client.SteamUserStats.SetStatValue(change.Id, (int)Math.Round(change.Value));
                if (ok == false)
                {
                    Send(new WorkerMessage { Type = "error", Message = $"Steam wouldn't change the stat \"{change.Id}\". Nothing was saved." });
                    return;
                }
                statCount++;
            }

            if (_client.SteamUserStats.StoreStats() == false)
            {
                Send(new WorkerMessage { Type = "error", Message = "Steam couldn't save the changes. Reload and try again." });
                return;
            }

            Send(new WorkerMessage { Type = "stored", AchievementCount = achievementCount, StatCount = statCount });
        }
    }
}
