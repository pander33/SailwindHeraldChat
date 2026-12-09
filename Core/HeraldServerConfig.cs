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
        public bool StrictVerifyServerItems = true;
        public int[] InkPrefabIndices = Array.Empty<int>();
        public int[] TotemPrefabIndices = Array.Empty<int>();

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
                StrictVerifyServerItems = StrictVerifyServerItems,
                InkPrefabIndices = ClonePrefabArray(InkPrefabIndices),
                TotemPrefabIndices = ClonePrefabArray(TotemPrefabIndices),
            };
        }

        public void NormalizeInPlace()
        {
            ChatPolicy = NormalizedChatPolicy;
            CrewMode = NormalizedCrewMode;
            ChatHistorySize = ClampInt(ChatHistorySize, 0, 200);
            ChatMaxLength = ClampInt(ChatMaxLength, 40, ChatEntryDto.MaxTextChars);
            ChatRateLimitPer10s = ClampInt(ChatRateLimitPer10s, 1, 60);
            InkPrefabIndices = NormalizePrefabArray(InkPrefabIndices);
            TotemPrefabIndices = NormalizePrefabArray(TotemPrefabIndices);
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

            if (TryLoad(configPath, out HeraldServerConfig loaded, out _))
                return loaded;

            cfg.NormalizeInPlace();
            return cfg;
        }

        public static bool TryLoad(string configPath, out HeraldServerConfig cfg, out string error)
        {
            cfg = new HeraldServerConfig();
            error = "";
            if (string.IsNullOrWhiteSpace(configPath))
            {
                error = "Config path is empty.";
                return false;
            }
            if (!File.Exists(configPath))
            {
                error = "Config file not found.";
                return false;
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
                cfg.StrictVerifyServerItems = MiniJson.GetBool(map, "strictVerifyServerItems", cfg.StrictVerifyServerItems);
                cfg.InkPrefabIndices = ReadIntArray(map, "inkPrefabIndices");
                cfg.TotemPrefabIndices = ReadIntArray(map, "totemPrefabIndices");
                cfg.NormalizeInPlace();
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                cfg = null;
                return false;
            }
        }

        public void Save(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath))
                return;

            NormalizeInPlace();
            var map = new Dictionary<string, object>(10, StringComparer.Ordinal)
            {
                { "chatEnabled", ChatEnabled },
                { "chatPolicy", ChatPolicy },
                { "chatShowSenderRegion", ChatShowSenderRegion },
                { "chatHistorySize", ChatHistorySize },
                { "chatMaxLength", ChatMaxLength },
                { "chatRateLimitPer10s", ChatRateLimitPer10s },
                { "crewMode", CrewMode },
                { "strictVerifyServerItems", StrictVerifyServerItems },
                { "inkPrefabIndices", ToObjectList(InkPrefabIndices) },
                { "totemPrefabIndices", ToObjectList(TotemPrefabIndices) },
            };
            string json = MiniJson.SerializeObject(map, pretty: true);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            AtomicFile.WriteAllBytes(configPath, bytes, preserveBackup: false);
        }

        private static int ClampInt(int v, int min, int max)
            => v < min ? min : (v > max ? max : v);

        private static int[] ClonePrefabArray(int[] src)
        {
            if (src == null || src.Length == 0) return Array.Empty<int>();
            var copy = new int[src.Length];
            Array.Copy(src, copy, src.Length);
            return copy;
        }

        private static int[] NormalizePrefabArray(int[] src)
        {
            if (src == null || src.Length == 0) return Array.Empty<int>();
            var list = new List<int>(Math.Min(src.Length, 32));
            for (int i = 0; i < src.Length && list.Count < 32; i++)
            {
                int v = src[i];
                if (v >= 0 && !list.Contains(v))
                    list.Add(v);
            }
            return list.Count == 0 ? Array.Empty<int>() : list.ToArray();
        }

        private static int[] ReadIntArray(Dictionary<string, object> map, string key)
        {
            if (map == null || !map.TryGetValue(key, out object raw) || !(raw is List<object> items) || items.Count == 0)
                return Array.Empty<int>();
            var list = new List<int>(Math.Min(items.Count, 32));
            for (int i = 0; i < items.Count && list.Count < 32; i++)
            {
                object item = items[i];
                int parsed = -1;
                if (item is long l && l >= 0 && l <= int.MaxValue) parsed = (int)l;
                else if (item is int iv && iv >= 0) parsed = iv;
                else if (item is double d && !double.IsNaN(d) && !double.IsInfinity(d) && d >= 0 && d <= int.MaxValue) parsed = (int)d;
                if (parsed >= 0 && !list.Contains(parsed))
                    list.Add(parsed);
            }
            return list.Count == 0 ? Array.Empty<int>() : list.ToArray();
        }

        private static List<object> ToObjectList(int[] src)
        {
            var list = new List<object>(src != null ? src.Length : 0);
            if (src != null)
            {
                for (int i = 0; i < src.Length; i++)
                    list.Add((long)src[i]);
            }
            return list;
        }
    }
}
