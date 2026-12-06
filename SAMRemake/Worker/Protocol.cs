using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SAMRemake.Worker
{
    // Line-delimited JSON between the UI process and the per-game helper process.
    // Steam binds one app id per process, so every game runs in its own helper.

    public sealed class AchievementData
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string IconNormal { get; set; }
        public string IconLocked { get; set; }
        public bool IsAchieved { get; set; }
        public long UnlockTime { get; set; }
        public int Permission { get; set; }
        public bool IsHidden { get; set; }
    }

    public sealed class StatData
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public bool IsFloat { get; set; }
        public double Value { get; set; }
        public bool IncrementOnly { get; set; }
        public int Permission { get; set; }
        public double MinValue { get; set; }
        public double MaxValue { get; set; }
    }

    public sealed class AchievementChange
    {
        public string Id { get; set; }
        public bool Unlocked { get; set; }
    }

    public sealed class StatChange
    {
        public string Id { get; set; }
        public bool IsFloat { get; set; }
        public double Value { get; set; }
    }

    /// <summary>UI → helper.</summary>
    public sealed class WorkerCommand
    {
        public string Cmd { get; set; } // "load" | "store" | "reset" | "quit"
        public List<AchievementChange> Achievements { get; set; }
        public List<StatChange> Stats { get; set; }
        public bool AchievementsToo { get; set; }
    }

    /// <summary>Helper → UI.</summary>
    public sealed class WorkerMessage
    {
        public string Type { get; set; } // "ready" | "loaded" | "stored" | "reset" | "error"
        public string Message { get; set; }
        public string GameName { get; set; }
        public List<AchievementData> Achievements { get; set; }
        public List<StatData> Stats { get; set; }
        public int AchievementCount { get; set; }
        public int StatCount { get; set; }
    }

    public static class ProtocolJson
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
    }
}
