// Ported from SAM.Game/Manager.cs (LoadUserGameStatsSchema) by gibbed — zlib license, see LICENSE-original-SAM.txt.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SAM.Game;
using APITypes = SAM.API.Types;

namespace SAMRemake.Schema
{
    public sealed class AchievementDefinition
    {
        public string Id;
        public string Name;
        public string Description;
        public string IconNormal;
        public string IconLocked;
        public bool IsHidden;
        public int Permission;
    }

    public sealed class StatDefinition
    {
        public string Id;
        public string DisplayName;
        public bool IsFloat;
        public bool IncrementOnly;
        public int Permission;
        public double MinValue;
        public double MaxValue;
    }

    public static class SchemaLoader
    {
        public static bool TryLoad(
            long gameId,
            string language,
            out List<AchievementDefinition> achievements,
            out List<StatDefinition> stats)
        {
            achievements = new();
            stats = new();

            string path;
            try
            {
                path = Path.Combine(
                    SAM.API.Steam.GetInstallPath(),
                    "appcache",
                    "stats",
                    $"UserGameStatsSchema_{gameId.ToString(CultureInfo.InvariantCulture)}.bin");
                if (File.Exists(path) == false)
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }

            var kv = KeyValue.LoadAsBinary(path);
            if (kv == null)
            {
                return false;
            }

            var statsNode = kv[gameId.ToString(CultureInfo.InvariantCulture)]["stats"];
            if (statsNode.Valid == false || statsNode.Children == null)
            {
                return false;
            }

            foreach (var stat in statsNode.Children)
            {
                if (stat.Valid == false)
                {
                    continue;
                }

                APITypes.UserStatType type;
                var typeNode = stat["type"];
                if (typeNode.Valid == true && typeNode.Type == KeyValueType.String)
                {
                    if (Enum.TryParse((string)typeNode.Value, true, out type) == false)
                    {
                        type = APITypes.UserStatType.Invalid;
                    }
                }
                else
                {
                    type = APITypes.UserStatType.Invalid;
                }

                if (type == APITypes.UserStatType.Invalid)
                {
                    var typeIntNode = stat["type_int"];
                    var rawType = typeIntNode.Valid == true ? typeIntNode.AsInteger(0) : typeNode.AsInteger(0);
                    type = (APITypes.UserStatType)rawType;
                }

                switch (type)
                {
                    case APITypes.UserStatType.Integer:
                    {
                        var id = stat["name"].AsString("");
                        stats.Add(new StatDefinition
                        {
                            Id = id,
                            DisplayName = GetLocalizedString(stat["display"]["name"], language, id),
                            IsFloat = false,
                            MinValue = stat["min"].AsInteger(int.MinValue),
                            MaxValue = stat["max"].AsInteger(int.MaxValue),
                            IncrementOnly = stat["incrementonly"].AsBoolean(false),
                            Permission = stat["permission"].AsInteger(0),
                        });
                        break;
                    }

                    case APITypes.UserStatType.Float:
                    case APITypes.UserStatType.AverageRate:
                    {
                        var id = stat["name"].AsString("");
                        stats.Add(new StatDefinition
                        {
                            Id = id,
                            DisplayName = GetLocalizedString(stat["display"]["name"], language, id),
                            IsFloat = true,
                            MinValue = stat["min"].AsFloat(float.MinValue),
                            MaxValue = stat["max"].AsFloat(float.MaxValue),
                            IncrementOnly = stat["incrementonly"].AsBoolean(false),
                            Permission = stat["permission"].AsInteger(0),
                        });
                        break;
                    }

                    case APITypes.UserStatType.Achievements:
                    case APITypes.UserStatType.GroupAchievements:
                    {
                        if (stat.Children == null)
                        {
                            break;
                        }
                        foreach (var bits in stat.Children.Where(
                            b => string.Compare(b.Name, "bits", StringComparison.InvariantCultureIgnoreCase) == 0))
                        {
                            if (bits.Valid == false || bits.Children == null)
                            {
                                continue;
                            }
                            foreach (var bit in bits.Children)
                            {
                                var id = bit["name"].AsString("");
                                achievements.Add(new AchievementDefinition
                                {
                                    Id = id,
                                    Name = GetLocalizedString(bit["display"]["name"], language, id),
                                    Description = GetLocalizedString(bit["display"]["desc"], language, ""),
                                    IconNormal = bit["display"]["icon"].AsString(""),
                                    IconLocked = bit["display"]["icon_gray"].AsString(""),
                                    IsHidden = bit["display"]["hidden"].AsBoolean(false),
                                    Permission = bit["permission"].AsInteger(0),
                                });
                            }
                        }
                        break;
                    }
                }
            }

            return true;
        }

        private static string GetLocalizedString(KeyValue kv, string language, string defaultValue)
        {
            var name = kv[language].AsString("");
            if (string.IsNullOrEmpty(name) == false)
            {
                return name;
            }
            if (language != "english")
            {
                name = kv["english"].AsString("");
                if (string.IsNullOrEmpty(name) == false)
                {
                    return name;
                }
            }
            name = kv.AsString("");
            return string.IsNullOrEmpty(name) == false ? name : defaultValue;
        }
    }
}
