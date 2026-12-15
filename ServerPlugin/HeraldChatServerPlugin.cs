using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using SailwindCoop.Net;
using SailwindCoop.WorldServer;
using SailwindHeraldChat.Core;

[assembly: InternalsVisibleTo("HeraldServerSmoke")]

namespace SailwindHeraldChat.ServerPlugin;

/// <summary>
/// Authoritative Dedicated Server plugin for SailwindHeraldChat (ServerPlugin API v3).
/// Hosts <see cref="HeraldChatEngine"/> inside the WorldServer process, persists config/history/status
/// under the plugin data directory, subscribes to real-time <see cref="ISailwindServerCrewObserver"/>
/// crew changes to scrub crew history immediately, verifies <c>strict_items</c> claims against the
/// authoritative world item database, limits history-request bandwidth, and exposes <c>say</c>,
/// <c>chat</c>, and <c>herald</c> admin commands.
/// </summary>
public sealed class HeraldChatServerPlugin : ISailwindServerPlugin, IServerModEndpoint, ISailwindServerCrewObserver
{
    public const string StatusFileName = "herald_chat.status.json";

    private const double CrewPollIntervalSeconds = 1.0;
    private const double StatusFlushIntervalSeconds = 2.0;
    private const long HistoryRequestCooldownMs = 1000L;
    private const float ServerInkVerifyRadiusMeters = 12.0f;
    private const float ServerTotemVerifyRadiusMeters = 16.0f;

    private readonly object _pluginLock = new();
    private readonly Dictionary<Guid, Guid> _knownCrewByPlayerId = new();
    private readonly Dictionary<Guid, ulong> _crewJoinFloorByPlayerId = new();
    private readonly Dictionary<Guid, long> _lastHistoryReqMsByPlayerId = new();
    private readonly HashSet<Guid> _distinctCrewsScratch = new();
    private readonly List<Guid> _resyncPlayerIdsScratch = new();

    private ISailwindServerContext? _ctx;
    private uint _modId;
    private string _dataDir = "";
    private string _configPath = "";
    private string _statusPath = "";
    private HeraldServerConfig _config = new();
    private HeraldChatEngine? _engine;

    private double _crewPollAccum;
    private double _statusFlushAccum;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private volatile bool _statusDirty;

    internal Func<long> UtcNowMsProvider = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public int TargetServerPluginApiVersion => 3;
    public string PluginGuid => HeraldProtocol.ModGuid;
    public string DisplayName => "Sailwind Herald Chat Server Plugin";
    public string Version => "0.1.0";

    public void Initialize(ISailwindServerContext context)
    {
        ISailwindServerContext ctx = context ?? throw new ArgumentNullException(nameof(context));
        lock (_pluginLock)
        {
            _ctx = ctx;
            _modId = ModIdHasher.ComputeModId(HeraldProtocol.ModGuid);
            _dataDir = ctx.World.GetPluginDataDirectory();
            if (string.IsNullOrWhiteSpace(_dataDir))
                _dataDir = Path.Combine(AppContext.BaseDirectory, "plugin_data", "herald_chat");

            Directory.CreateDirectory(_dataDir);
            _configPath = Path.Combine(_dataDir, HeraldServerConfig.ConfigFileName);
            _statusPath = Path.Combine(_dataDir, StatusFileName);

            _config = HeraldServerConfig.LoadOrCreate(_configPath);
            _engine = new HeraldChatEngine(_config, _dataDir);
            _lastTickUtc = DateTime.UtcNow;
            _knownCrewByPlayerId.Clear();
            _crewJoinFloorByPlayerId.Clear();
            _lastHistoryReqMsByPlayerId.Clear();

            SyncCrewStateAndFlagsLocked(isInitialSeed: true, resyncChangedPeers: false, excludeNetId: 0u);
            ctx.RegisterModEndpoint(HeraldProtocol.ModGuid, HeraldProtocol.SchemaVersion, this);

            _statusDirty = true;
            WriteStatusSnapshotLocked();
            ctx.LogInfo("[HeraldChat] Initialized dataDir=" + _dataDir +
                        " policy=" + _config.NormalizedChatPolicy +
                        " strictVerify=" + _config.StrictVerifyServerItems +
                        " entries=" + _engine.EntryCount);
            LogStrictAllowlistWarningIfNeededLocked();
        }
    }

    public void Shutdown()
    {
        lock (_pluginLock)
        {
            if (_ctx == null) return;
            WriteStatusSnapshotLocked();
        }
    }

    public void OnServerTick(long serverTick, double deltaSeconds)
    {
        _ = serverTick;
        lock (_pluginLock)
        {
            if (_ctx == null || _engine == null) return;

            DateTime nowUtc = DateTime.UtcNow;
            double wallDt = Math.Max(0.0, Math.Min(1.0, (nowUtc - _lastTickUtc).TotalSeconds));
            _lastTickUtc = nowUtc;
            double effectiveDt = Math.Max(Math.Max(0.0, deltaSeconds), wallDt);

            _crewPollAccum += effectiveDt;
            if (_crewPollAccum >= CrewPollIntervalSeconds)
            {
                _crewPollAccum = 0.0;
                SyncCrewStateAndFlagsLocked(isInitialSeed: false, resyncChangedPeers: true, excludeNetId: 0u);
            }

            if (_statusDirty)
            {
                _statusFlushAccum += effectiveDt;
                if (_statusFlushAccum >= StatusFlushIntervalSeconds)
                {
                    _statusFlushAccum = 0.0;
                    WriteStatusSnapshotLocked();
                }
            }
        }
    }

    public ModHookVerdict OnPeerAuthenticating(PeerAuthContext auth)
        => ModHookVerdict.Allow();

    public void OnPeerJoined(PeerSessionSnapshot peer)
    {
        if (peer == null) return;
        lock (_pluginLock)
        {
            if (_ctx == null || _engine == null) return;

            // Resync any other online peers whose CrewId changed since the last tick, skipping the newly joined peer below.
            SyncCrewStateAndFlagsLocked(isInitialSeed: false, resyncChangedPeers: true, excludeNetId: peer.NetId);
            SendHistoryToPeerLocked(peer, reqOverride: null);
            _statusDirty = true;
        }
    }

    public void OnPeerLeft(PeerSessionSnapshot peer, string reason)
    {
        _ = reason;
        if (peer == null) return;
        lock (_pluginLock)
        {
            if (_ctx == null || _engine == null) return;
            _statusDirty = true;
        }
    }

    public void OnPlayerCrewChanged(PlayerCrewChangedContext change)
    {
        if (change == null || change.PlayerId == Guid.Empty) return;
        lock (_pluginLock)
        {
            if (_ctx == null || _engine == null) return;

            bool hadKnown = _knownCrewByPlayerId.TryGetValue(change.PlayerId, out Guid prevCrew);
            if (hadKnown && prevCrew == change.NewCrewId)
                return;

            _knownCrewByPlayerId[change.PlayerId] = change.NewCrewId;
            _crewJoinFloorByPlayerId[change.PlayerId] = change.NewCrewId != Guid.Empty ? _engine.LatestMessageId : 0UL;
            _statusDirty = true;

            bool policyChanged = RefreshDynamicCrewPolicyLocked();
            if (policyChanged)
            {
                BroadcastHistoryToAllOnlinePeersLocked();
                return;
            }

            IReadOnlyList<PeerSessionSnapshot> peers = _ctx.GetOnlinePeers();
            for (int i = 0; i < peers.Count; i++)
            {
                if (peers[i].PlayerId == change.PlayerId)
                {
                    SendHistoryToPeerLocked(peers[i], reqOverride: null);
                    break;
                }
            }
        }
    }

    public void OnModPacket(PeerSessionSnapshot sender, ushort messageId, byte[] payload, bool reliable)
    {
        _ = reliable;
        if (sender == null) return;
        ISailwindServerContext? ctx;
        lock (_pluginLock)
        {
            ctx = _ctx;
            if (ctx == null || _engine == null) return;

            try
            {
                switch (messageId)
                {
                    case HeraldProtocol.MsgChatSend:
                        HandleChatSendLocked(sender, payload);
                        break;
                    case HeraldProtocol.MsgHistoryRequest:
                        HistoryRequestMsg req = HeraldProtocol.DecodeHistoryRequest(payload);
                        if (!CanProcessHistoryRequestLocked(sender.PlayerId, UtcNowMsProvider()))
                            return;
                        SyncCrewStateAndFlagsLocked(isInitialSeed: false, resyncChangedPeers: true, excludeNetId: sender.NetId);
                        SendHistoryToPeerLocked(sender, req);
                        break;
                }
            }
            catch (Exception e)
            {
                ctx.LogWarning("[HeraldChat] Invalid packet msg#" + messageId +
                               " from net#" + sender.NetId + ": " + e.Message);
            }
        }
    }

    public bool OnConsoleOrAdminCommand(AdminCommandContext cmd)
    {
        if (cmd == null) return false;
        lock (_pluginLock)
        {
            if (_ctx == null || _engine == null) return false;

            string verb = (cmd.Command ?? "").Trim().ToLowerInvariant();
            if (verb == "say")
            {
                string text = (cmd.Arguments ?? "").Trim();
                if (text.Length == 0)
                {
                    cmd.Reply = "Usage: say <text>";
                    return true;
                }

                long nowMs = UtcNowMsProvider();
                ChatEntryDto entry = _engine.PostSystemMessage(text, _ctx.GameDay, _ctx.TimeOfDay, nowMs);
                if (entry.MessageId == 0UL || string.IsNullOrEmpty(entry.Text))
                {
                    cmd.Reply = "Message is empty.";
                    return true;
                }

                _statusDirty = true;
                _ctx.LogInfo("[HeraldChat] [System] Harbormaster: " + entry.Text);
                DeliverMessageToEligiblePeersLocked(entry, Guid.Empty, Pos3D.Invalid, senderNetId: 0u);
                cmd.Reply = "Broadcasted Herald message #" + entry.MessageId + ": " + entry.Text;
                return true;
            }

            if (verb != "chat" && verb != "herald")
                return false;

            string[] sub = string.IsNullOrWhiteSpace(cmd.Arguments)
                ? Array.Empty<string>()
                : cmd.Arguments.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
            string action = sub.Length > 0 ? sub[0].ToLowerInvariant() : "status";
            string param = sub.Length > 1 ? sub[1].Trim() : "";

            if (action == "status")
            {
                HeraldServerConfig cfg = _engine.ConfigSnapshot;
                ChatPolicyFlags flags = _engine.GetPolicyFlags();
                cmd.Reply = "Chat: enabled=" + cfg.ChatEnabled +
                            " policy=" + cfg.NormalizedChatPolicy +
                            " strictVerify=" + cfg.StrictVerifyServerItems +
                            " inkPrefabs=" + cfg.InkPrefabIndices.Length +
                            " totemPrefabs=" + cfg.TotemPrefabIndices.Length +
                            " showRegion=" + cfg.ChatShowSenderRegion +
                            " crewMode=" + cfg.NormalizedCrewMode +
                            " allowCrew=" + ((flags & ChatPolicyFlags.AllowCrewChannel) != 0) +
                            " entries=" + _engine.EntryCount +
                            " lastId=" + _engine.LatestMessageId;
                return true;
            }

            if (action == "history")
            {
                int n = 10;
                if (!string.IsNullOrEmpty(param) &&
                    int.TryParse(param, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    n = Math.Max(1, Math.Min(50, parsed));
                }
                string[] lines = _engine.GetRecentSummaryLines(n);
                cmd.Reply = lines.Length == 0
                    ? "Chat history is empty."
                    : "Chat history (" + lines.Length + "):\n  " + string.Join("\n  ", lines);
                return true;
            }

            if (action == "clear")
            {
                _engine.ClearHistory();
                _crewJoinFloorByPlayerId.Clear();
                _statusDirty = true;
                BroadcastHistoryToAllOnlinePeersLocked();
                WriteStatusSnapshotLocked();
                cmd.Reply = "Cleared Herald chat history.";
                return true;
            }

            if (action == "reload")
            {
                if (!HeraldServerConfig.TryLoad(_configPath, out HeraldServerConfig? reloaded, out string loadErr) || reloaded == null)
                {
                    cmd.Reply = "Failed to reload Herald chat config (keeping current settings): " + loadErr;
                    return true;
                }
                _config = reloaded;
                _engine.UpdateConfig(_config);
                SyncCrewStateAndFlagsLocked(isInitialSeed: false, resyncChangedPeers: false, excludeNetId: 0u);
                _statusDirty = true;
                BroadcastHistoryToAllOnlinePeersLocked();
                WriteStatusSnapshotLocked();
                LogStrictAllowlistWarningIfNeededLocked();
                cmd.Reply = "Reloaded Herald chat config (policy=" + _config.NormalizedChatPolicy +
                            ", enabled=" + _config.ChatEnabled +
                            ", strictVerify=" + _config.StrictVerifyServerItems + ").";
                return true;
            }

            cmd.Reply = "Usage: " + verb + " [status|history [n]|clear|reload]";
            return true;
        }
    }

    public ModHookVerdict OnBeforeEconomyOp(EconomyOpHookContext op) => ModHookVerdict.Allow();
    public ModHookVerdict OnBeforeItemOp(ItemOpHookContext op) => ModHookVerdict.Allow();
    public ModHookVerdict OnBeforeModStateWrite(ModStateWriteHookContext write) => ModHookVerdict.Allow();
    public ModHookVerdict OnBeforeModPacketRelay(ModPacketRelayHookContext packet) => ModHookVerdict.Allow();

    private bool CanProcessHistoryRequestLocked(Guid playerId, long nowMs)
    {
        if (playerId == Guid.Empty) return true;
        if (_lastHistoryReqMsByPlayerId.Count > 256)
        {
            var expired = new List<Guid>();
            foreach (KeyValuePair<Guid, long> kv in _lastHistoryReqMsByPlayerId)
            {
                if (nowMs < kv.Value || nowMs - kv.Value >= HistoryRequestCooldownMs * 10L)
                    expired.Add(kv.Key);
            }
            for (int i = 0; i < expired.Count; i++)
                _lastHistoryReqMsByPlayerId.Remove(expired[i]);
        }

        if (_lastHistoryReqMsByPlayerId.TryGetValue(playerId, out long prevMs) &&
            nowMs >= prevMs &&
            nowMs - prevMs < HistoryRequestCooldownMs)
        {
            return false;
        }
        _lastHistoryReqMsByPlayerId[playerId] = nowMs;
        return true;
    }

    private void HandleChatSendLocked(PeerSessionSnapshot sender, byte[] payload)
    {
        if (_ctx == null || _engine == null) return;

        ChatSendMsg req = HeraldProtocol.DecodeChatSend(payload);
        long nowMs = UtcNowMsProvider();
        if (_engine.CanSubmitRateLimitPeek(sender.PlayerId, nowMs))
            VerifyStrictItemsOnServerLocked(sender, req);
        Guid senderCrewId = ResolvePlayerCrewIdLocked(sender.PlayerId);
        Pos3D senderPos = new Pos3D(sender.RealX, sender.RealY, sender.RealZ);
        int gameDay = _ctx.GameDay;
        float tod = _ctx.TimeOfDay;

        if (!_engine.TrySubmitPlayerMessage(
                sender.PlayerId,
                sender.NetId,
                sender.PlayerName,
                senderCrewId,
                senderPos,
                gameDay,
                tod,
                req,
                nowMs,
                out ChatEntryDto entry,
                out Guid scopedCrewId,
                out string rejectNotice))
        {
            var noticeMsg = new ChatDeliverMsg
            {
                IsNotice = true,
                Entry = new ChatEntryDto
                {
                    GameDay = Math.Max(0, gameDay),
                    GameTimeOfDay = HeraldChatEngine.NormalizeTimeOfDay(tod),
                    SenderName = "Herald",
                    Channel = (byte)ChatChannel.System,
                    MediumKind = (byte)ChatMediumKind.ServerConsole,
                    Text = rejectNotice,
                },
            };
            byte[] noticeBytes = HeraldProtocol.EncodeChatDeliver(noticeMsg);
            _ctx.SendModPacketToPeer(sender.NetId, _modId, HeraldProtocol.MsgChatDeliver, noticeBytes, reliable: true);
            return;
        }

        _statusDirty = true;
        string channelTag = ((ChatChannel)entry.Channel).ToString();
        _ctx.LogInfo("[HeraldChat] [" + channelTag + "] " + entry.SenderName + ": " + entry.Text);
        DeliverMessageToEligiblePeersLocked(entry, scopedCrewId, senderPos, sender.NetId);
    }

    private void DeliverMessageToEligiblePeersLocked(ChatEntryDto entry, Guid scopedCrewId, Pos3D senderPos, uint senderNetId)
    {
        if (_ctx == null) return;

        byte[] deliverBytes = HeraldProtocol.EncodeChatDeliver(new ChatDeliverMsg
        {
            IsNotice = false,
            Entry = entry,
        });

        IReadOnlyList<PeerSessionSnapshot> peers = _ctx.GetOnlinePeers();
        ChatChannel ch = (ChatChannel)entry.Channel;

        if (ch == ChatChannel.Global || ch == ChatChannel.System)
        {
            for (int i = 0; i < peers.Count; i++)
                _ctx.SendModPacketToPeer(peers[i].NetId, _modId, HeraldProtocol.MsgChatDeliver, deliverBytes, reliable: true);
            return;
        }

        if (ch == ChatChannel.Crew)
        {
            if (scopedCrewId == Guid.Empty) return;
            Dictionary<Guid, Guid> crewByPlayer = BuildPlayerCrewMapLocked();
            for (int i = 0; i < peers.Count; i++)
            {
                PeerSessionSnapshot target = peers[i];
                if (crewByPlayer.TryGetValue(target.PlayerId, out Guid targetCrew) &&
                    targetCrew == scopedCrewId)
                {
                    _ctx.SendModPacketToPeer(target.NetId, _modId, HeraldProtocol.MsgChatDeliver, deliverBytes, reliable: true);
                }
            }
            return;
        }

        if (ch == ChatChannel.Region)
        {
            bool hasSenderPos = senderPos.IsFiniteXZ;
            ChatRegionKind senderRegion = (ChatRegionKind)entry.SenderRegion;
            for (int i = 0; i < peers.Count; i++)
            {
                PeerSessionSnapshot target = peers[i];
                if (target.NetId == senderNetId ||
                    HeraldChatEngine.IsRegionMessageVisibleTo(
                        senderPos,
                        hasSenderPos,
                        senderRegion,
                        new Pos3D(target.RealX, target.RealY, target.RealZ)))
                {
                    _ctx.SendModPacketToPeer(target.NetId, _modId, HeraldProtocol.MsgChatDeliver, deliverBytes, reliable: true);
                }
            }
        }
    }

    private void SendHistoryToPeerLocked(PeerSessionSnapshot peer, HistoryRequestMsg? reqOverride)
    {
        if (_ctx == null || _engine == null || peer == null) return;

        Guid crewId = ResolvePlayerCrewIdLocked(peer.PlayerId);
        ulong crewJoinFloor = _crewJoinFloorByPlayerId.TryGetValue(peer.PlayerId, out ulong floor) ? floor : 0UL;
        Pos3D viewerPos = new Pos3D(peer.RealX, peer.RealY, peer.RealZ);
        bool hasViewerPos = viewerPos.IsFiniteXZ;
        if (!hasViewerPos && reqOverride != null && reqOverride.HasViewerPos && reqOverride.ViewerPos.IsFiniteXZ)
        {
            viewerPos = reqOverride.ViewerPos;
            hasViewerPos = true;
        }

        ChatHistoryMsg hist = _engine.BuildHistoryForViewer(
            crewId,
            viewerPos,
            hasViewerPos,
            ChatHistoryMsg.MaxEntries,
            minCrewMessageId: crewJoinFloor);
        byte[] bytes = HeraldProtocol.EncodeChatHistory(hist);
        _ctx.SendModPacketToPeer(peer.NetId, _modId, HeraldProtocol.MsgChatHistory, bytes, reliable: true);
    }

    private void BroadcastHistoryToAllOnlinePeersLocked(uint excludeNetId = 0u)
    {
        if (_ctx == null) return;
        IReadOnlyList<PeerSessionSnapshot> peers = _ctx.GetOnlinePeers();
        for (int i = 0; i < peers.Count; i++)
        {
            if (excludeNetId != 0u && peers[i].NetId == excludeNetId)
                continue;
            SendHistoryToPeerLocked(peers[i], reqOverride: null);
        }
    }

    private void SyncCrewStateAndFlagsLocked(bool isInitialSeed, bool resyncChangedPeers, uint excludeNetId)
    {
        if (_ctx == null || _engine == null) return;

        IReadOnlyList<PlayerWorldSnapshot> players = _ctx.World.GetPlayers(includeOffline: true);
        _distinctCrewsScratch.Clear();
        _resyncPlayerIdsScratch.Clear();

        for (int i = 0; i < players.Count; i++)
        {
            PlayerWorldSnapshot p = players[i];
            if (p.CrewId != Guid.Empty)
                _distinctCrewsScratch.Add(p.CrewId);

            bool hadKnown = _knownCrewByPlayerId.TryGetValue(p.PlayerId, out Guid prevCrew);
            if (!hadKnown || prevCrew != p.CrewId)
            {
                _knownCrewByPlayerId[p.PlayerId] = p.CrewId;
                if (isInitialSeed)
                    _crewJoinFloorByPlayerId[p.PlayerId] = 0UL;
                else
                    _crewJoinFloorByPlayerId[p.PlayerId] = p.CrewId != Guid.Empty ? _engine.LatestMessageId : 0UL;

                if (p.IsOnline && (excludeNetId == 0u || p.NetId != excludeNetId))
                    _resyncPlayerIdsScratch.Add(p.PlayerId);
            }
        }

        bool policyChanged = RefreshDynamicCrewPolicyLocked(players);

        if (!resyncChangedPeers) return;

        if (policyChanged)
        {
            BroadcastHistoryToAllOnlinePeersLocked(excludeNetId);
            return;
        }

        if (_resyncPlayerIdsScratch.Count == 0) return;

        IReadOnlyList<PeerSessionSnapshot> peers = _ctx.GetOnlinePeers();
        for (int i = 0; i < peers.Count; i++)
        {
            PeerSessionSnapshot peer = peers[i];
            if (excludeNetId != 0u && peer.NetId == excludeNetId) continue;
            if (_resyncPlayerIdsScratch.Contains(peer.PlayerId))
                SendHistoryToPeerLocked(peer, reqOverride: null);
        }
    }

    private bool RefreshDynamicCrewPolicyLocked(IReadOnlyList<PlayerWorldSnapshot>? cachedPlayers = null)
    {
        if (_ctx == null || _engine == null) return false;
        if (!string.Equals(_config.NormalizedCrewMode, HeraldServerConfig.CrewModeAuto, StringComparison.Ordinal))
            return false;

        bool anyMultiCrew;
        if (_ctx.World.IsSingleCrewMode)
        {
            anyMultiCrew = false;
        }
        else
        {
            if (cachedPlayers == null)
            {
                IReadOnlyList<PlayerWorldSnapshot> players = _ctx.World.GetPlayers(includeOffline: true);
                _distinctCrewsScratch.Clear();
                for (int i = 0; i < players.Count; i++)
                {
                    if (players[i].CrewId != Guid.Empty)
                        _distinctCrewsScratch.Add(players[i].CrewId);
                }
            }

            if (_distinctCrewsScratch.Count >= 2)
            {
                anyMultiCrew = true;
            }
            else
            {
                int nonGlobalCrewsCount = 0;
                bool anyExplicitTeam = false;
                try
                {
                    EconomyWorldSnapshot econ = _ctx.World.GetEconomySnapshot();
                    if (econ != null && econ.Crews != null)
                    {
                        for (int i = 0; i < econ.Crews.Length; i++)
                        {
                            CrewWorldSnapshot cr = econ.Crews[i];
                            if (cr == null || cr.IsGlobalSingleCrew) continue;
                            nonGlobalCrewsCount++;
                            if (cr.IsExplicitTeam)
                                anyExplicitTeam = true;
                        }
                    }
                }
                catch { }

                anyMultiCrew = anyExplicitTeam || nonGlobalCrewsCount >= 2;
            }
        }

        ChatPolicyFlags beforeFlags = _engine.GetPolicyFlags();
        _engine.SetDynamicCrewChannelEnabled(anyMultiCrew);
        ChatPolicyFlags afterFlags = _engine.GetPolicyFlags();
        return beforeFlags != afterFlags;
    }

    private void LogStrictAllowlistWarningIfNeededLocked()
    {
        if (_ctx == null) return;
        if (string.Equals(_config.NormalizedChatPolicy, HeraldServerConfig.ChatPolicyStrictItems, StringComparison.Ordinal) &&
            _config.StrictVerifyServerItems &&
            (_config.InkPrefabIndices.Length == 0 || _config.TotemPrefabIndices.Length == 0))
        {
            _ctx.LogWarning("[HeraldChat] strict_items + strictVerifyServerItems is active with empty inkPrefabIndices/totemPrefabIndices; " +
                            "server verifies distinct nearby non-tombstone items, but configure prefab allowlists to enforce exact Ink Set / Totem types.");
        }
    }

    private void VerifyStrictItemsOnServerLocked(PeerSessionSnapshot sender, ChatSendMsg req)
    {
        if (_ctx == null || _engine == null || req == null) return;
        HeraldServerConfig cfg = _engine.ConfigSnapshot;
        if (!cfg.ChatEnabled ||
            !cfg.StrictVerifyServerItems ||
            !string.Equals(cfg.NormalizedChatPolicy, HeraldServerConfig.ChatPolicyStrictItems, StringComparison.Ordinal))
        {
            return;
        }

        ChatMediumKind medium = (ChatMediumKind)req.MediumKind;
        bool claimedInk = medium == ChatMediumKind.ScrollWithInk || medium == ChatMediumKind.ScrollWithInkAndTotem;
        bool claimedTotem = medium == ChatMediumKind.ScrollWithTotem || medium == ChatMediumKind.ScrollWithInkAndTotem;
        if (!claimedInk && !claimedTotem)
            return;

        IReadOnlyList<ItemWorldSnapshot>? nearbyItems = null;
        IReadOnlyList<ItemWorldSnapshot> GetNearby()
        {
            if (nearbyItems == null)
                nearbyItems = _ctx.World.GetNearbyItems(sender.PlayerId, ServerTotemVerifyRadiusMeters);
            return nearbyItems;
        }

        bool verifiedInk = false;
        uint matchedInkItemId = 0u;
        if (claimedInk)
        {
            if (req.InkItemId != 0u)
            {
                if (_ctx.World.TryGetItem(req.InkItemId, out ItemWorldSnapshot inkItem) &&
                    IsItemAccessibleToSender(sender, inkItem, ServerInkVerifyRadiusMeters, requireAliveHealth: false) &&
                    MatchesPrefabAllowlist(inkItem.PrefabIndex, cfg.InkPrefabIndices))
                {
                    verifiedInk = true;
                    matchedInkItemId = inkItem.ItemId;
                }
            }
            else if (TryFindMatchingNearbyItem(sender, GetNearby(), ServerInkVerifyRadiusMeters, requireAliveHealth: false, cfg.InkPrefabIndices, excludeItemId: 0u, out uint foundInkId))
            {
                verifiedInk = true;
                matchedInkItemId = foundInkId;
            }
        }

        bool verifiedTotem = false;
        // Skip totem verification if strict_items will already reject for missing ink.
        if (claimedTotem && verifiedInk)
        {
            if (req.TotemItemId != 0u)
            {
                if (req.TotemItemId != matchedInkItemId &&
                    _ctx.World.TryGetItem(req.TotemItemId, out ItemWorldSnapshot totemItem) &&
                    IsItemAccessibleToSender(sender, totemItem, ServerTotemVerifyRadiusMeters, requireAliveHealth: true) &&
                    MatchesPrefabAllowlist(totemItem.PrefabIndex, cfg.TotemPrefabIndices))
                {
                    verifiedTotem = true;
                }
            }
            else if (TryFindMatchingNearbyItem(sender, GetNearby(), ServerTotemVerifyRadiusMeters, requireAliveHealth: true, cfg.TotemPrefabIndices, excludeItemId: matchedInkItemId, out _))
            {
                verifiedTotem = true;
            }
        }

        ChatMediumKind effective = (verifiedInk && verifiedTotem) ? ChatMediumKind.ScrollWithInkAndTotem
            : verifiedTotem ? ChatMediumKind.ScrollWithTotem
            : verifiedInk ? ChatMediumKind.ScrollWithInk
            : ChatMediumKind.Scroll;
        req.MediumKind = (byte)effective;
    }

    private static bool TryFindMatchingNearbyItem(
        PeerSessionSnapshot sender,
        IReadOnlyList<ItemWorldSnapshot> nearby,
        float maxRadiusMeters,
        bool requireAliveHealth,
        int[] prefabAllowlist,
        uint excludeItemId,
        out uint matchedItemId)
    {
        for (int i = 0; i < nearby.Count; i++)
        {
            ItemWorldSnapshot item = nearby[i];
            if (item == null || (excludeItemId != 0u && item.ItemId == excludeItemId))
                continue;
            if (IsItemAccessibleToSender(sender, item, maxRadiusMeters, requireAliveHealth) &&
                MatchesPrefabAllowlist(item.PrefabIndex, prefabAllowlist))
            {
                matchedItemId = item.ItemId;
                return true;
            }
        }
        matchedItemId = 0u;
        return false;
    }

    private static bool IsItemAccessibleToSender(
        PeerSessionSnapshot sender,
        ItemWorldSnapshot? item,
        float maxRadiusMeters,
        bool requireAliveHealth)
    {
        if (item == null || item.ItemId == 0u || item.Placement == ItemPlacementKind.Tombstone)
            return false;
        if (requireAliveHealth && !(item.Health > -1f))
            return false;
        if (item.HolderPlayerId != Guid.Empty ||
            item.Placement == ItemPlacementKind.PlayerHand ||
            item.Placement == ItemPlacementKind.PlayerBelt)
        {
            return item.HolderPlayerId == sender.PlayerId;
        }
        if (sender.AboardBoatIndex != 0 && sender.AboardBoatIndex != ushort.MaxValue &&
            item.BoatIndex != 0 && item.BoatIndex == sender.AboardBoatIndex)
        {
            return true;
        }
        if (!item.HasRealPos)
            return false;
        Pos3D senderPos = new Pos3D(sender.RealX, sender.RealY, sender.RealZ);
        if (!senderPos.IsFiniteXZ)
            return false;
        double dx = (double)item.RealX - sender.RealX;
        double dy = (double)item.RealY - sender.RealY;
        double dz = (double)item.RealZ - sender.RealZ;
        double r = (double)maxRadiusMeters;
        return dx * dx + dy * dy + dz * dz <= r * r;
    }

    private static bool MatchesPrefabAllowlist(int prefabIndex, int[] allowlist)
    {
        if (allowlist == null || allowlist.Length == 0)
            return true;
        for (int i = 0; i < allowlist.Length; i++)
        {
            if (allowlist[i] == prefabIndex)
                return true;
        }
        return false;
    }

    private Guid ResolvePlayerCrewIdLocked(Guid playerId)
    {
        if (_ctx == null || playerId == Guid.Empty) return Guid.Empty;
        IReadOnlyList<PlayerWorldSnapshot> players = _ctx.World.GetPlayers(includeOffline: false);
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].PlayerId == playerId)
                return players[i].CrewId;
        }
        return Guid.Empty;
    }

    private Dictionary<Guid, Guid> BuildPlayerCrewMapLocked()
    {
        var map = new Dictionary<Guid, Guid>();
        if (_ctx == null) return map;
        IReadOnlyList<PlayerWorldSnapshot> players = _ctx.World.GetPlayers(includeOffline: false);
        for (int i = 0; i < players.Count; i++)
            map[players[i].PlayerId] = players[i].CrewId;
        return map;
    }

    private void WriteStatusSnapshotLocked()
    {
        if (_ctx == null || _engine == null || string.IsNullOrEmpty(_statusPath)) return;

        try
        {
            HeraldServerConfig cfg = _engine.ConfigSnapshot;
            ChatPolicyFlags flags = _engine.GetPolicyFlags();
            var map = new Dictionary<string, object>(14, StringComparer.Ordinal)
            {
                { "pluginGuid", HeraldProtocol.ModGuid },
                { "version", Version },
                { "enabled", cfg.ChatEnabled },
                { "policy", cfg.NormalizedChatPolicy },
                { "strictVerifyServerItems", cfg.StrictVerifyServerItems },
                { "inkPrefabAllowlistCount", cfg.InkPrefabIndices.Length },
                { "totemPrefabAllowlistCount", cfg.TotemPrefabIndices.Length },
                { "showSenderRegion", cfg.ChatShowSenderRegion },
                { "crewMode", cfg.NormalizedCrewMode },
                { "allowCrewChannel", (flags & ChatPolicyFlags.AllowCrewChannel) != 0 },
                { "entryCount", _engine.EntryCount },
                { "latestMessageId", _engine.LatestMessageId },
                { "onlinePeers", _ctx.GetOnlinePeers().Count },
                { "updatedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) },
            };
            byte[] bytes = Encoding.UTF8.GetBytes(MiniJson.SerializeObject(map, pretty: true));
            AtomicFile.WriteAllBytes(_statusPath, bytes, preserveBackup: false);
            _statusDirty = false;
        }
        catch (Exception e)
        {
            _ctx.LogWarning("[HeraldChat] Could not write status snapshot: " + e.Message);
        }
    }
}
