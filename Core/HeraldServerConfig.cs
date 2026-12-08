#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SailwindHeraldChat.Core
{
    /// <summary>
    /// Configuration model persisted at &lt;plugin_data_dir&gt;/herald_chat.config.json (or used in-memory for P2P/PeerMesh).
    /// </summary>
    public sealed class HeraldServerConfig
    {
        public const string ChatPolicyRelaxed = "relaxed";
        public const string ChatPolicyStrictItems = "strict_items";

        public const string CrewModeAuto = "auto";
        public const string CrewModeSingleCrew = "single_crew";
        public const string CrewModeMultiCrew = "multi_crew";

        public const string ConfigFileName = "herald_chat.config.json";

        public bool ChatEnabled = true;
        public string ChatPolicy = ChatPolicyRelaxed;
        public bool ChatShowSenderRegion = true;
        public int ChatHistorySize = 60;
        public int ChatMaxLength = 240;
        public int ChatRateLimitPer10s = 5;
        public string CrewMode = CrewModeAuto;

        public string NormalizedChatPolicy
            => string.Equals((ChatPolicy ?? "").Trim(), ChatPolicyStrictItems, StringComparison.OrdinalIgnoreCase)
                ? ChatPolicyStrictItems
                : ChatPolicyRelaxed;

        public string NormalizedCrewMode
        {
            get
            {
                string raw = (CrewMode ?? "").Trim();
                if (string.Equals(raw, CrewModeSingleCrew, StringComparison.OrdinalIgnoreCase))
                    return CrewModeSingleCrew;
                if (string.Equals(raw, CrewModeMultiCrew, StringComparison.OrdinalIgnoreCase))
                    return CrewModeMultiCrew;
                return CrewModeAuto;
            }
        }

        public HeraldServerConfig Clone()
        {
            return new HeraldServerConfig
            {
                ChatEnabled = ChatEnabled,
                ChatPolicy = NormalizedChatPolicy,
                ChatShowSenderRegion = ChatShowSenderRegion,
                ChatHistorySize = ChatHistorySize,
                ChatMaxLength = ChatMaxLength,
                ChatRateLimitPer10s = ChatRateLimitPer10s,
                CrewMode = NormalizedCrewMode,
            };
        }

        public void NormalizeInPlace()
        {
            ChatPolicy = NormalizedChatPolicy;
            CrewMode = NormalizedCrewMode;
            ChatHistorySize = ClampInt(ChatHistorySize, 0, 200);
            ChatMaxLength = ClampInt(ChatMaxLength, 40, ChatEntryDto.MaxTextChars);
            ChatRateLimitPer10s = ClampInt(ChatRateLimitPer10s, 1, 60);
        }

        public static HeraldServerConfig LoadOrCreate(string configPath)
        {
            var cfg = new HeraldServerConfig();
            if (string.IsNullOrWhiteSpace(configPath))
                return cfg;

            if (!File.Exists(configPath))
            {
                try { cfg.Save(configPath); } catch { }
                return cfg;
            }

            try
            {
                string raw = File.ReadAllText(configPath, Encoding.UTF8);
                Dictionary<string, object> map = MiniJson.ParseObject(raw);
                cfg.ChatEnabled = MiniJson.GetBool(map, "chatEnabled", cfg.ChatEnabled);
                cfg.ChatPolicy = MiniJson.GetString(map, "chatPolicy", cfg.ChatPolicy);
                cfg.ChatShowSenderRegion = MiniJson.GetBool(map, "chatShowSenderRegion", cfg.ChatShowSenderRegion);
                cfg.ChatHistorySize = MiniJson.GetInt(map, "chatHistorySize", cfg.ChatHistorySize);
                cfg.ChatMaxLength = MiniJson.GetInt(map, "chatMaxLength", cfg.ChatMaxLength);
                cfg.ChatRateLimitPer10s = MiniJson.GetInt(map, "chatRateLimitPer10s", cfg.ChatRateLimitPer10s);
                cfg.CrewMode = MiniJson.GetString(map, "crewMode", cfg.CrewMode);
                cfg.NormalizeInPlace();
                return cfg;
            }
            catch
            {
                cfg.NormalizeInPlace();
                return cfg;
            }
        }

        public void Save(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath))
                return;

            NormalizeInPlace();
            var map = new Dictionary<string, object>(8, StringComparer.Ordinal)
            {
                { "chatEnabled", ChatEnabled },
                { "chatPolicy", ChatPolicy },
                { "chatShowSenderRegion", ChatShowSenderRegion },
                { "chatHistorySize", ChatHistorySize },
                { "chatMaxLength", ChatMaxLength },
                { "chatRateLimitPer10s", ChatRateLimitPer10s },
                { "crewMode", CrewMode },
            };
            string json = MiniJson.SerializeObject(map, pretty: true);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            AtomicFile.WriteAllBytes(configPath, bytes, preserveBackup: false);
        }

        private static int ClampInt(int v, int min, int max)
            => v < min ? min : (v > max ? max : v);
    }
}
