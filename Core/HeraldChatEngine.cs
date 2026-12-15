#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SailwindHeraldChat.Core
{
    /// <summary>
    /// Server/Host-authoritative pure-.NET engine for diegetic Herald chat:
    /// validates channels/policies, stamps sender identity/region/world-clock, applies
    /// per-player rate limits, scopes crew and 25 km regional history privacy, and
    /// persists ring history atomically to JSONL with .bak recovery.
    /// Zero Unity, BepInEx, or SailwindCoop dependencies.
    /// </summary>
    public sealed class HeraldChatEngine
    {
        public const float RegionRadiusMeters = 24000f;
        public const float RegionRadiusSq = RegionRadiusMeters * RegionRadiusMeters;
        public const float OpenSeaRegionRadiusMeters = 25000f;
        public const float OpenSeaRegionRadiusSq = OpenSeaRegionRadiusMeters * OpenSeaRegionRadiusMeters;
        public const int MaxSafeUtf8Bytes = 1500;
        private const long RateWindowMs = 10000L;

        // Region centers matching Sailwind archipelago layout (km-scale world coordinates).
        private const float AlAnkhX = -44500f, AlAnkhZ = -39000f;
        private const float EmeraldX = 43000f, EmeraldZ = -40500f;
        private const float AestrinX = 6000f, AestrinZ = 39500f;

        private struct StoredEntry
        {
            public ChatEntryDto Dto;
            public Guid CrewId;
            public bool HasSenderPos;
            public float SenderX;
            public float SenderZ;
        }

        private readonly object _lock = new object();
        private readonly string _historyPath;
        private readonly List<StoredEntry> _entries = new List<StoredEntry>();
        private readonly Dictionary<Guid, Queue<long>> _rateWindows = new Dictionary<Guid, Queue<long>>();
        private HeraldServerConfig _config;
        private ulong _nextMessageId = 1UL;
        private bool _dynamicCrewEnabled;

        public HeraldChatEngine(HeraldServerConfig config, string dataDir = null)
        {
            _config = (config ?? new HeraldServerConfig()).Clone();
            _config.NormalizeInPlace();
            _historyPath = !string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(dataDir, "chat_history.jsonl")
                : null;
            if (!string.IsNullOrEmpty(_historyPath))
                LoadHistory();
        }

        public ulong LatestMessageId
        {
            get { lock (_lock) return _nextMessageId > 1UL ? _nextMessageId - 1UL : 0UL; }
        }

        public int EntryCount
        {
            get { lock (_lock) return _entries.Count; }
        }

        public HeraldServerConfig ConfigSnapshot
        {
            get { lock (_lock) return _config.Clone(); }
        }

        public void UpdateConfig(HeraldServerConfig newConfig)
        {
            if (newConfig == null) return;
            HeraldServerConfig clone = newConfig.Clone();
            clone.NormalizeInPlace();
            lock (_lock)
            {
                _config = clone;
                int maxHistory = Math.Max(0, Math.Min(200, _config.ChatHistorySize));
                bool trimmed = false;
                while (_entries.Count > maxHistory)
                {
                    _entries.RemoveAt(0);
                    trimmed = true;
                }
                if (maxHistory <= 0)
                {
                    SaveHistoryAtomicLocked(preserveBackup: false);
                    DeleteBackupHistoryLocked();
                }
                else if (trimmed)
                {
                    SaveHistoryAtomicLocked(preserveBackup: true);
                }
            }
        }

        public void SetDynamicCrewChannelEnabled(bool enabled)
        {
            lock (_lock)
                _dynamicCrewEnabled = enabled;
        }

        public ChatPolicyFlags GetPolicyFlags()
        {
            lock (_lock)
                return GetPolicyFlagsLocked();
        }

        private bool IsCrewChannelAllowedLocked()
        {
            string mode = _config.NormalizedCrewMode;
            if (string.Equals(mode, HeraldServerConfig.CrewModeSingleCrew, StringComparison.Ordinal))
                return false;
            if (string.Equals(mode, HeraldServerConfig.CrewModeMultiCrew, StringComparison.Ordinal))
                return true;
            return _dynamicCrewEnabled;
        }

        private ChatPolicyFlags GetPolicyFlagsLocked()
        {
            ChatPolicyFlags flags = ChatPolicyFlags.None;
            if (string.Equals(_config.NormalizedChatPolicy, HeraldServerConfig.ChatPolicyStrictItems, StringComparison.Ordinal))
                flags |= ChatPolicyFlags.RequireInkSet | ChatPolicyFlags.RegionRangeWithoutTotem;
            if (_config.ChatShowSenderRegion)
                flags |= ChatPolicyFlags.ShowSenderRegion;
            if (IsCrewChannelAllowedLocked())
                flags |= ChatPolicyFlags.AllowCrewChannel;
            return flags;
        }

        public static ChatRegionKind ClassifyRegion(Pos3D realPos)
        {
            if (!realPos.IsFiniteXZ)
                return ChatRegionKind.Unknown;

            if (DistSqXZ(realPos.X, realPos.Z, AlAnkhX, AlAnkhZ) <= RegionRadiusSq)
                return ChatRegionKind.AlAnkh;
            if (DistSqXZ(realPos.X, realPos.Z, EmeraldX, EmeraldZ) <= RegionRadiusSq)
                return ChatRegionKind.Emerald;
            if (DistSqXZ(realPos.X, realPos.Z, AestrinX, AestrinZ) <= RegionRadiusSq)
                return ChatRegionKind.Aestrin;
            return ChatRegionKind.OpenSea;
        }

        public static float PlanarDistSq(Pos3D a, Pos3D b)
        {
            if (!a.IsFiniteXZ || !b.IsFiniteXZ)
                return float.PositiveInfinity;
            return DistSqXZ(a.X, a.Z, b.X, b.Z);
        }

        public static bool IsRegionMessageVisibleTo(
            Pos3D senderRealPos,
            bool hasSenderPos,
            ChatRegionKind storedSenderRegion,
            Pos3D viewerRealPos)
        {
            if (!viewerRealPos.IsFiniteXZ)
                return false;

            ChatRegionKind senderRegion = hasSenderPos
                ? ClassifyRegion(senderRealPos)
                : storedSenderRegion;
            ChatRegionKind viewerRegion = ClassifyRegion(viewerRealPos);
            bool sameRegion = senderRegion != ChatRegionKind.OpenSea &&
                              senderRegion != ChatRegionKind.Unknown &&
                              viewerRegion == senderRegion;
            bool withinOpenSeaRadius = hasSenderPos &&
                                       PlanarDistSq(senderRealPos, viewerRealPos) <= OpenSeaRegionRadiusSq;
            return sameRegion || withinOpenSeaRadius;
        }

        private static float DistSqXZ(float ax, float az, float bx, float bz)
        {
            float dx = ax - bx;
            float dz = az - bz;
            return dx * dx + dz * dz;
        }

        public static string SanitizeText(string raw, int maxChars)
        {
            if (string.IsNullOrEmpty(raw) || maxChars <= 0)
                return "";

            int cap = Math.Min(maxChars, ChatEntryDto.MaxTextChars);
            var sb = new StringBuilder(Math.Min(raw.Length, cap));
            bool prevSpace = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsControl(c) || c == '\r' || c == '\n' || c == '\t')
                {
                    if (sb.Length > 0 && !prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1]))
                    {
                        prevSpace = false;
                        sb.Append(c);
                        sb.Append(raw[i + 1]);
                        i++;
                    }
                    continue;
                }
                if (char.IsLowSurrogate(c))
                    continue;
                if (c == ' ')
                {
                    if (sb.Length > 0 && !prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                prevSpace = false;
                sb.Append(c);
            }

            string cleaned = sb.ToString().Trim();
            if (cleaned.Length == 0)
                return "";

            cleaned = TruncateSafe(cleaned, cap, MaxSafeUtf8Bytes);
            return cleaned.Trim();
        }

        public static string SanitizeSenderName(string raw)
        {
            string cleaned = SanitizeText(raw, ChatEntryDto.MaxSenderNameChars);
            return cleaned.Length > 0 ? cleaned : "Sailor";
        }

        private static string TruncateSafe(string s, int maxChars, int maxUtf8Bytes)
        {
            int len = Math.Min(s.Length, maxChars);
            if (len < s.Length && len > 0 && char.IsHighSurrogate(s[len - 1]))
                len--;

            while (len > 0 && Encoding.UTF8.GetByteCount(len == s.Length ? s : s.Substring(0, len)) > maxUtf8Bytes)
            {
                len--;
                if (len > 0 && char.IsHighSurrogate(s[len - 1]))
                    len--;
            }

            return len == s.Length ? s : s.Substring(0, len);
        }

        public static float NormalizeTimeOfDay(float tod)
        {
            if (float.IsNaN(tod) || float.IsInfinity(tod))
                return 0f;
            float r = tod % 24f;
            if (r < 0f) r += 24f;
            if (r >= 24f) r = 0f;
            return r;
        }

        public bool CanSubmitRateLimitPeek(Guid playerId, long nowUtcMs)
        {
            lock (_lock)
            {
                if (!_config.ChatEnabled) return false;
                int limit = Math.Max(1, _config.ChatRateLimitPer10s);
                if (!_rateWindows.TryGetValue(playerId, out Queue<long> q))
                    return true;
                while (q.Count > 0)
                {
                    long oldest = q.Peek();
                    if (oldest > nowUtcMs || nowUtcMs - oldest >= RateWindowMs)
                        q.Dequeue();
                    else
                        break;
                }
                return q.Count < limit;
            }
        }

        public bool TrySubmitPlayerMessage(
            Guid senderPlayerId,
            uint senderNetId,
            string senderName,
            Guid senderCrewId,
            Pos3D senderRealPos,
            int gameDay,
            float gameTimeOfDay,
            ChatSendMsg req,
            long nowUtcMs,
            out ChatEntryDto entry,
            out Guid scopedCrewId,
            out string rejectNotice)
        {
            entry = default(ChatEntryDto);
            scopedCrewId = Guid.Empty;
            rejectNotice = "";

            if (req == null)
            {
                rejectNotice = "Message is empty.";
                return false;
            }

            lock (_lock)
            {
                if (!_config.ChatEnabled)
                {
                    rejectNotice = "Herald chat is disabled on this server.";
                    return false;
                }

                int maxLen = Math.Max(40, Math.Min(ChatEntryDto.MaxTextChars, _config.ChatMaxLength));
                string cleanText = SanitizeText(req.Text, maxLen);
                if (cleanText.Length == 0)
                {
                    rejectNotice = "Message is empty.";
                    return false;
                }

                bool strict = string.Equals(_config.NormalizedChatPolicy, HeraldServerConfig.ChatPolicyStrictItems, StringComparison.Ordinal);
                ChatMediumKind medium = (ChatMediumKind)req.MediumKind;
                if (medium != ChatMediumKind.Scroll &&
                    medium != ChatMediumKind.ScrollWithInk &&
                    medium != ChatMediumKind.ScrollWithTotem &&
                    medium != ChatMediumKind.ScrollWithInkAndTotem)
                {
                    medium = ChatMediumKind.Scroll;
                }

                bool hasInk = medium == ChatMediumKind.ScrollWithInk || medium == ChatMediumKind.ScrollWithInkAndTotem;
                bool hasTotem = medium == ChatMediumKind.ScrollWithTotem || medium == ChatMediumKind.ScrollWithInkAndTotem;

                if (strict && !hasInk)
                {
                    rejectNotice = "Strict mode: keep an Ink Set nearby to write.";
                    return false;
                }

                ChatChannel channel = (ChatChannel)req.Channel;
                if (channel != ChatChannel.Global && channel != ChatChannel.Region && channel != ChatChannel.Crew)
                    channel = ChatChannel.Global;

                if (channel == ChatChannel.Crew && (!IsCrewChannelAllowedLocked() || senderCrewId == Guid.Empty))
                {
                    rejectNotice = "Crew channel is unavailable. Choose a different channel to send publicly.";
                    return false;
                }

                if (strict && channel == ChatChannel.Global && !hasTotem)
                    channel = ChatChannel.Region;

                ChatRegionKind region = _config.ChatShowSenderRegion
                    ? ClassifyRegion(senderRealPos)
                    : ChatRegionKind.Unknown;

                bool hasPos = senderRealPos.IsFiniteXZ;
                float sx = hasPos ? senderRealPos.X : 0f;
                float sz = hasPos ? senderRealPos.Z : 0f;

                if (!CheckAndRecordRateLimitLocked(senderPlayerId, nowUtcMs))
                {
                    rejectNotice = "Wait a moment before sending another dispatch.";
                    return false;
                }

                entry = new ChatEntryDto
                {
                    MessageId = _nextMessageId++,
                    ServerUtcMs = nowUtcMs,
                    GameDay = Math.Max(0, gameDay),
                    GameTimeOfDay = NormalizeTimeOfDay(gameTimeOfDay),
                    SenderNetId = senderNetId,
                    SenderName = SanitizeSenderName(senderName),
                    SenderRegion = (byte)region,
                    Channel = (byte)channel,
                    MediumKind = (byte)medium,
                    Text = cleanText,
                };
                scopedCrewId = channel == ChatChannel.Crew ? senderCrewId : Guid.Empty;
                AppendLocked(entry, scopedCrewId, hasPos, sx, sz);
                return true;
            }
        }

        public ChatEntryDto PostSystemMessage(string rawText, int gameDay, float gameTimeOfDay, long nowUtcMs, string senderName = "Harbormaster")
        {
            string cleanText = SanitizeText(rawText, ChatEntryDto.MaxTextChars);
            if (cleanText.Length == 0)
                return default(ChatEntryDto);

            lock (_lock)
            {
                var entry = new ChatEntryDto
                {
                    MessageId = _nextMessageId++,
                    ServerUtcMs = nowUtcMs,
                    GameDay = Math.Max(0, gameDay),
                    GameTimeOfDay = NormalizeTimeOfDay(gameTimeOfDay),
                    SenderNetId = 0u,
                    SenderName = SanitizeSenderName(senderName),
                    SenderRegion = (byte)ChatRegionKind.Unknown,
                    Channel = (byte)ChatChannel.System,
                    MediumKind = (byte)ChatMediumKind.ServerConsole,
                    Text = cleanText,
                };
                AppendLocked(entry, Guid.Empty, hasSenderPos: false, senderX: 0f, senderZ: 0f);
                return entry;
            }
        }

        public ChatHistoryMsg BuildHistoryForViewer(Guid viewerCrewId, int limit = ChatHistoryMsg.MaxEntries, ulong minCrewMessageId = 0UL)
            => BuildHistoryForViewer(viewerCrewId, Pos3D.Zero, hasViewerPos: false, limit: limit, minCrewMessageId: minCrewMessageId);

        public ChatHistoryMsg BuildHistoryForViewer(
            Guid viewerCrewId,
            Pos3D viewerRealPos,
            bool hasViewerPos = true,
            int limit = ChatHistoryMsg.MaxEntries,
            ulong minCrewMessageId = 0UL)
        {
            int cap = Math.Max(0, Math.Min(ChatHistoryMsg.MaxEntries, limit));
            bool finiteViewerPos = hasViewerPos && viewerRealPos.IsFiniteXZ;
            lock (_lock)
            {
                bool crewAllowed = IsCrewChannelAllowedLocked();
                var visible = new List<ChatEntryDto>(Math.Min(cap, _entries.Count));
                for (int i = 0; i < _entries.Count; i++)
                {
                    StoredEntry se = _entries[i];
                    if (se.Dto.Channel == (byte)ChatChannel.Crew)
                    {
                        if (!crewAllowed || viewerCrewId == Guid.Empty || se.CrewId != viewerCrewId)
                            continue;
                        if (minCrewMessageId != 0UL && se.Dto.MessageId <= minCrewMessageId)
                            continue;
                    }
                    else if (se.Dto.Channel == (byte)ChatChannel.Region)
                    {
                        if (!finiteViewerPos)
                            continue;
                        if (!IsRegionMessageVisibleTo(
                                new Pos3D(se.SenderX, 0f, se.SenderZ),
                                se.HasSenderPos,
                                (ChatRegionKind)se.Dto.SenderRegion,
                                viewerRealPos))
                        {
                            continue;
                        }
                    }
                    visible.Add(se.Dto);
                }

                int skip = visible.Count > cap ? visible.Count - cap : 0;
                int count = visible.Count - skip;
                ChatEntryDto[] arr = count == 0 ? Array.Empty<ChatEntryDto>() : new ChatEntryDto[count];
                for (int i = 0; i < count; i++)
                    arr[i] = visible[skip + i];

                int maxLen = Math.Max(40, Math.Min(ChatEntryDto.MaxTextChars, _config.ChatMaxLength));
                return new ChatHistoryMsg
                {
                    ChatEnabled = _config.ChatEnabled,
                    PolicyFlags = (byte)GetPolicyFlagsLocked(),
                    LatestMessageId = _nextMessageId > 1UL ? _nextMessageId - 1UL : 0UL,
                    MaxMessageChars = (ushort)maxLen,
                    Entries = arr,
                };
            }
        }

        public void ClearHistory()
        {
            lock (_lock)
            {
                _entries.Clear();
                if (SaveHistoryAtomicLocked(preserveBackup: false))
                    DeleteBackupHistoryLocked();
            }
        }

        public string[] GetRecentSummaryLines(int count)
        {
            int cap = Math.Max(1, Math.Min(50, count));
            lock (_lock)
            {
                int start = _entries.Count > cap ? _entries.Count - cap : 0;
                int n = _entries.Count - start;
                var lines = new string[n];
                for (int i = 0; i < n; i++)
                {
                    ChatEntryDto e = _entries[start + i].Dto;
                    string ch = ((ChatChannel)e.Channel).ToString();
                    lines[i] = "#" + e.MessageId + " [D" + e.GameDay + "][" + ch + "] " + e.SenderName + ": " + e.Text;
                }
                return lines;
            }
        }

        private bool CheckAndRecordRateLimitLocked(Guid playerId, long nowUtcMs)
        {
            int limit = Math.Max(1, _config.ChatRateLimitPer10s);
            if (_rateWindows.Count > 256)
                PruneStaleRateWindowsLocked(nowUtcMs);

            if (!_rateWindows.TryGetValue(playerId, out Queue<long> q))
            {
                q = new Queue<long>(limit + 1);
                _rateWindows[playerId] = q;
            }

            while (q.Count > 0)
            {
                long oldest = q.Peek();
                if (oldest > nowUtcMs || nowUtcMs - oldest >= RateWindowMs)
                    q.Dequeue();
                else
                    break;
            }

            if (q.Count >= limit)
                return false;

            q.Enqueue(nowUtcMs);
            return true;
        }

        private void PruneStaleRateWindowsLocked(long nowUtcMs)
        {
            var dead = new List<Guid>();
            foreach (KeyValuePair<Guid, Queue<long>> kv in _rateWindows)
            {
                Queue<long> q = kv.Value;
                while (q.Count > 0 && (q.Peek() > nowUtcMs || nowUtcMs - q.Peek() >= RateWindowMs))
                    q.Dequeue();
                if (q.Count == 0)
                    dead.Add(kv.Key);
            }
            for (int i = 0; i < dead.Count; i++)
                _rateWindows.Remove(dead[i]);
        }

        private void AppendLocked(ChatEntryDto entry, Guid crewId, bool hasSenderPos, float senderX, float senderZ)
        {
            int maxHistory = Math.Max(0, Math.Min(200, _config.ChatHistorySize));
            if (maxHistory <= 0)
                return;

            _entries.Add(new StoredEntry
            {
                Dto = entry,
                CrewId = crewId,
                HasSenderPos = hasSenderPos,
                SenderX = senderX,
                SenderZ = senderZ,
            });
            while (_entries.Count > maxHistory)
                _entries.RemoveAt(0);
            SaveHistoryAtomicLocked(preserveBackup: true);
        }

        private void LoadHistory()
        {
            if (string.IsNullOrEmpty(_historyPath))
                return;

            ulong maxSeen = 0UL;
            int maxHistory = Math.Max(0, Math.Min(200, _config.ChatHistorySize));
            if (TryLoadHistoryFile(_historyPath, maxHistory, ref maxSeen))
            {
                if (maxSeen >= _nextMessageId)
                    _nextMessageId = maxSeen + 1UL;
                return;
            }

            string backupPath = _historyPath + ".bak";
            if (File.Exists(backupPath) && TryLoadHistoryFile(backupPath, maxHistory, ref maxSeen))
            {
                if (maxSeen >= _nextMessageId)
                    _nextMessageId = maxSeen + 1UL;
                // Repair corrupt/missing primary immediately while preserving .bak until next normal save.
                SaveHistoryAtomicLocked(preserveBackup: false);
            }
        }

        private bool TryLoadHistoryFile(string path, int maxHistory, ref ulong maxSeen)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;

            try
            {
                _entries.Clear();
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                int nonEmptyLines = 0;
                int parsedEntries = 0;

                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    nonEmptyLines++;
                    try
                    {
                        Dictionary<string, object> obj = MiniJson.ParseObject(line);
                        long rawId = MiniJson.GetLong(obj, "id", 0L);
                        if (rawId <= 0L) continue;
                        ulong msgId = (ulong)rawId;
                        if (msgId > maxSeen) maxSeen = msgId;

                        string text = SanitizeText(MiniJson.GetString(obj, "text", ""), ChatEntryDto.MaxTextChars);
                        if (text.Length == 0) continue;

                        string rawTod = MiniJson.GetString(obj, "tod", "");
                        float tod;
                        if (!string.IsNullOrEmpty(rawTod) &&
                            float.TryParse(rawTod, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedTod))
                        {
                            tod = NormalizeTimeOfDay(parsedTod);
                        }
                        else
                        {
                            tod = NormalizeTimeOfDay(MiniJson.GetInt(obj, "todInt", 0));
                        }

                        string crewStr = MiniJson.GetString(obj, "crewId", "");
                        Guid crewId = Guid.Empty;
                        if (!string.IsNullOrEmpty(crewStr))
                            Guid.TryParse(crewStr, out crewId);

                        long rawNetId = MiniJson.GetLong(obj, "netId", 0L);
                        uint senderNetId = rawNetId > 0 && rawNetId <= uint.MaxValue ? (uint)rawNetId : 0u;
                        int regionInt = Math.Max(0, Math.Min(255, MiniJson.GetInt(obj, "region", (int)ChatRegionKind.Unknown)));
                        if (!ChatEntryDto.IsValidRegionKind((byte)regionInt))
                            regionInt = (int)ChatRegionKind.Unknown;
                        int channelInt = Math.Max(0, Math.Min(255, MiniJson.GetInt(obj, "channel", (int)ChatChannel.Global)));
                        if (!ChatEntryDto.IsValidChannel((byte)channelInt))
                            channelInt = (int)ChatChannel.Global;
                        int mediumInt = Math.Max(0, Math.Min(255, MiniJson.GetInt(obj, "medium", (int)ChatMediumKind.Scroll)));
                        if (!ChatEntryDto.IsValidMediumKind((byte)mediumInt))
                            mediumInt = (int)ChatMediumKind.Scroll;

                        bool hasSenderPos = false;
                        float senderX = 0f, senderZ = 0f;
                        string rawSx = MiniJson.GetString(obj, "sx", "");
                        string rawSz = MiniJson.GetString(obj, "sz", "");
                        if (!string.IsNullOrEmpty(rawSx) && !string.IsNullOrEmpty(rawSz) &&
                            float.TryParse(rawSx, NumberStyles.Float, CultureInfo.InvariantCulture, out float px) &&
                            float.TryParse(rawSz, NumberStyles.Float, CultureInfo.InvariantCulture, out float pz) &&
                            new Pos3D(px, 0f, pz).IsFiniteXZ)
                        {
                            hasSenderPos = true;
                            senderX = px;
                            senderZ = pz;
                        }

                        var dto = new ChatEntryDto
                        {
                            MessageId = msgId,
                            ServerUtcMs = MiniJson.GetLong(obj, "utc", 0L),
                            GameDay = Math.Max(0, MiniJson.GetInt(obj, "day", 0)),
                            GameTimeOfDay = tod,
                            SenderNetId = senderNetId,
                            SenderName = SanitizeSenderName(MiniJson.GetString(obj, "sender", "Sailor")),
                            SenderRegion = (byte)regionInt,
                            Channel = (byte)channelInt,
                            MediumKind = (byte)mediumInt,
                            Text = text,
                        };

                        parsedEntries++;
                        if (maxHistory > 0)
                        {
                            _entries.Add(new StoredEntry
                            {
                                Dto = dto,
                                CrewId = crewId,
                                HasSenderPos = hasSenderPos,
                                SenderX = senderX,
                                SenderZ = senderZ,
                            });
                        }
                    }
                    catch
                    {
                        // Skip corrupt line defensively on startup.
                    }
                }

                while (_entries.Count > maxHistory)
                    _entries.RemoveAt(0);

                return nonEmptyLines == 0 || parsedEntries > 0;
            }
            catch
            {
                _entries.Clear();
                return false;
            }
        }

        private bool SaveHistoryAtomicLocked(bool preserveBackup = true)
        {
            if (string.IsNullOrEmpty(_historyPath))
                return true;

            try
            {
                var sb = new StringBuilder(_entries.Count * 160);
                for (int i = 0; i < _entries.Count; i++)
                {
                    StoredEntry se = _entries[i];
                    ChatEntryDto e = se.Dto;
                    var map = new Dictionary<string, object>(13, StringComparer.Ordinal)
                    {
                        { "id", e.MessageId },
                        { "utc", e.ServerUtcMs },
                        { "day", e.GameDay },
                        { "tod", e.GameTimeOfDay.ToString("R", CultureInfo.InvariantCulture) },
                        { "netId", e.SenderNetId },
                        { "sender", e.SenderName ?? "" },
                        { "region", e.SenderRegion },
                        { "channel", e.Channel },
                        { "medium", e.MediumKind },
                        { "crewId", se.CrewId != Guid.Empty ? se.CrewId.ToString("N") : "" },
                        { "text", e.Text ?? "" },
                    };
                    if (se.HasSenderPos && new Pos3D(se.SenderX, 0f, se.SenderZ).IsFiniteXZ)
                    {
                        map["sx"] = se.SenderX.ToString("R", CultureInfo.InvariantCulture);
                        map["sz"] = se.SenderZ.ToString("R", CultureInfo.InvariantCulture);
                    }
                    sb.Append(MiniJson.SerializeObject(map, pretty: false)).Append('\n');
                }

                byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
                AtomicFile.WriteAllBytes(_historyPath, bytes, preserveBackup: preserveBackup);
                return true;
            }
            catch
            {
                // Best-effort history persistence; never crash the world tick.
                return false;
            }
        }

        private void DeleteBackupHistoryLocked()
        {
            if (string.IsNullOrEmpty(_historyPath))
                return;
            try
            {
                string backup = _historyPath + ".bak";
                if (File.Exists(backup))
                    File.Delete(backup);
            }
            catch
            {
                // Ignore cleanup failure.
            }
        }
    }
}
