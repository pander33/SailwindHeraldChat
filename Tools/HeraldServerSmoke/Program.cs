using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SailwindCoop.Net;
using SailwindCoop.WorldServer;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ServerPlugin;

namespace HeraldServerSmoke;

internal static class Program
{
    private static int Main()
    {
        string tempWorld = Path.Combine(Path.GetTempPath(), "herald_srv_smoke_" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(tempWorld, "plugin_data", "com.pander33.sailwind.heraldchat");
        Directory.CreateDirectory(dataDir);
        try
        {
            RunServerPluginEndToEnd(dataDir);
            Console.WriteLine("[HeraldServerSmoke] ALL SERVER PLUGIN CHECKS PASSED.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("[HeraldServerSmoke] FAILED: " + e);
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempWorld, recursive: true); } catch { }
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception("Assertion failed: " + msg);
    }

    private static void RunServerPluginEndToEnd(string dataDir)
    {
        uint modId = ModIdHasher.ComputeModId(HeraldProtocol.ModGuid);

        Guid idAlice = Guid.NewGuid();
        Guid idBob = Guid.NewGuid();
        Guid idCara = Guid.NewGuid();
        Guid crewA = Guid.NewGuid();
        Guid crewB = Guid.NewGuid();

        var pAlice = new PeerSessionSnapshot { SessionId = 1, NetId = 2u, PlayerId = idAlice, PlayerName = "Alice", RealX = -44500f, RealY = 0f, RealZ = -39000f }; // AlAnkh
        var pBob = new PeerSessionSnapshot { SessionId = 2, NetId = 3u, PlayerId = idBob, PlayerName = "Bob", RealX = 43000f, RealY = 0f, RealZ = -40500f }; // Emerald
        var pCara = new PeerSessionSnapshot { SessionId = 3, NetId = 4u, PlayerId = idCara, PlayerName = "Cara", RealX = -44000f, RealY = 0f, RealZ = -39200f }; // AlAnkh

        var wAlice = new PlayerWorldSnapshot { PlayerId = idAlice, Name = "Alice", IsOnline = true, NetId = 2u, CrewId = crewA };
        var wBob = new PlayerWorldSnapshot { PlayerId = idBob, Name = "Bob", IsOnline = true, NetId = 3u, CrewId = crewB };
        var wCara = new PlayerWorldSnapshot { PlayerId = idCara, Name = "Cara", IsOnline = true, NetId = 4u, CrewId = crewA };

        var ctx = new MockServerContext(dataDir);
        ctx.OnlinePeers.AddRange(new[] { pAlice, pBob, pCara });
        ctx.WorldView.Players.AddRange(new[] { wAlice, wBob, wCara });

        var host = new ServerPluginHost(line => { });
        var plugin = new HeraldChatServerPlugin();
        ctx.BindHost(host, plugin);
        host.RegisterPlugin(plugin, ctx);

        Assert(host.HasEndpoint(modId, out ushort epSchema) && epSchema == HeraldProtocol.SchemaVersion,
            "ServerPlugin endpoint not registered");
        Assert(File.Exists(Path.Combine(dataDir, HeraldServerConfig.ConfigFileName)), "Config file not created on init");
        Assert(File.Exists(Path.Combine(dataDir, HeraldChatServerPlugin.StatusFileName)), "Status JSON not created on init");

        // Auth must allow even clients without Herald mod
        ModHookVerdict authRes = host.EvaluateAuthenticating(new PeerAuthContext { PlayerId = idAlice, PlayerName = "Alice" });
        Assert(!authRes.IsDenied, "Client-optional auth must never deny");

        // Join Alice -> sends initial history with AllowCrewChannel enabled dynamically
        host.NotifyPeerJoined(pAlice);
        List<SentPacket> aliceJoinPkts = ctx.TakePacketsFor(pAlice.NetId);
        Assert(aliceJoinPkts.Count == 1 && aliceJoinPkts[0].MessageId == HeraldProtocol.MsgChatHistory,
            "Expected initial history on peer join");
        ChatHistoryMsg initHist = HeraldProtocol.DecodeChatHistory(aliceJoinPkts[0].Payload);
        Assert((initHist.PolicyFlags & (byte)ChatPolicyFlags.AllowCrewChannel) != 0,
            "Auto crew mode should enable Crew channel when crews exist");

        // Alice sends Global dispatch -> all 3 receive
        ctx.ClearPackets();
        host.DispatchModPacket(modId, pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 1u,
            Text = "Ahoy Sailwind!",
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pCara.NetId, HeraldProtocol.MsgChatDeliver) == 1,
            "Global message must deliver to all 3 peers");

        // Alice sends Region dispatch in AlAnkh -> Alice & Cara receive, Bob in Emerald does NOT
        ctx.ClearPackets();
        host.DispatchModPacket(modId, pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Region,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 2u,
            Text = "Reef near AlAnkh!",
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pCara.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "Region message leaked outside AlAnkh");

        // Alice sends Crew dispatch -> Alice & Cara (crewA) receive, Bob (crewB) does NOT
        ctx.ClearPackets();
        host.DispatchModPacket(modId, pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Crew,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 3u,
            Text = "Secret cargo plan",
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pCara.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "Crew message leaked to crewB");

        // Pre-populate crewB message before Cara switches into crewB, then also verify OnPeerJoined doesn't drop another peer's crew scrub!
        ctx.ClearPackets();
        host.DispatchModPacket(modId, pBob, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Crew,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 10u,
            Text = "Pre-join crewB secret",
        }), reliable: true);
        Assert(ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pCara.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "crewB secret must go only to Bob before Cara joins crewB");

        // Cara switches crewA -> crewB, AND a fourth peer (Dave) joins BEFORE the 1s TickAll poll runs!
        Guid idDave = Guid.NewGuid();
        var pDave = new PeerSessionSnapshot { SessionId = 4, NetId = 5u, PlayerId = idDave, PlayerName = "Dave", RealX = -44500f, RealY = 0f, RealZ = -39000f };
        var wDave = new PlayerWorldSnapshot { PlayerId = idDave, Name = "Dave", IsOnline = true, NetId = 5u, CrewId = crewB };
        ctx.OnlinePeers.Add(pDave);
        ctx.WorldView.Players.Add(wDave);
        ctx.ClearPackets();
        wCara.CrewId = crewB;
        host.NotifyPeerJoined(pDave);

        List<SentPacket> caraScrubPkts = ctx.TakePacketsFor(pCara.NetId);
        Assert(caraScrubPkts.Count == 1 && caraScrubPkts[0].MessageId == HeraldProtocol.MsgChatHistory,
            "Expected history scrub pushed to Cara even when OnPeerJoined runs before next TickAll");
        ChatHistoryMsg scrubbed = HeraldProtocol.DecodeChatHistory(caraScrubPkts[0].Payload);
        for (int i = 0; i < scrubbed.Entries.Length; i++)
            Assert(scrubbed.Entries[i].Channel != (byte)ChatChannel.Crew,
                "Cara must see neither old crewA history nor pre-join crewB history");

        // Post-join crewB message IS delivered and visible to Cara
        ctx.ClearPackets();
        host.DispatchModPacket(modId, pBob, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Crew,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 11u,
            Text = "Post-join crewB welcome",
        }), reliable: true);
        Assert(ctx.SentCountFor(pCara.NetId, HeraldProtocol.MsgChatDeliver) == 1,
            "Post-join crewB message must be delivered to Cara");

        // MsgHistoryRequest cooldown throttling within 1000ms
        long fakeMs = 5000000L;
        plugin.UtcNowMsProvider = () => fakeMs;
        ctx.ClearPackets();
        byte[] reqHistBytes = HeraldProtocol.EncodeHistoryRequest(new HistoryRequestMsg { LastKnownMessageId = 0UL });
        host.DispatchModPacket(modId, pDave, HeraldProtocol.MsgHistoryRequest, reqHistBytes, reliable: true);
        host.DispatchModPacket(modId, pDave, HeraldProtocol.MsgHistoryRequest, reqHistBytes, reliable: true);
        Assert(ctx.SentCountFor(pDave.NetId, HeraldProtocol.MsgChatHistory) == 1,
            "MsgHistoryRequest cooldown should throttle back-to-back requests inside 1s");

        // Switch config to strict_items + rateLimit=2 and run 'chat reload'
        var strictCfg = new HeraldServerConfig
        {
            ChatEnabled = true,
            ChatPolicy = HeraldServerConfig.ChatPolicyStrictItems,
            ChatRateLimitPer10s = 2,
            ChatHistorySize = 60,
        };
        strictCfg.Save(Path.Combine(dataDir, HeraldServerConfig.ConfigFileName));
        ctx.ClearPackets();
        var reloadCmd = new AdminCommandContext { Command = "chat", Arguments = "reload", CommandLine = "chat reload" };
        Assert(host.TryHandleAdminCommand(reloadCmd) && reloadCmd.Reply.Contains("strict_items"), "chat reload failed");
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatHistory) == 1, "Reload must broadcast updated history flags");

        // Strict mode rejects Alice without ink and sends Notice ONLY to Alice
        ctx.ClearPackets();
        host.DispatchModPacket(modId, pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 4u,
            Text = "No ink",
        }), reliable: true);
        List<SentPacket> noticePkts = ctx.TakePacketsFor(pAlice.NetId);
        Assert(noticePkts.Count == 1 && HeraldProtocol.DecodeChatDeliver(noticePkts[0].Payload).IsNotice,
            "Strict reject should send notice to sender");
        Assert(ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0, "Notice must not broadcast to others");

        // Admin 'say', 'chat status', 'herald history'
        ctx.ClearPackets();
        var sayCmd = new AdminCommandContext { Command = "say", Arguments = "Storm approaching!", CommandLine = "say Storm approaching!" };
        Assert(host.TryHandleAdminCommand(sayCmd) && sayCmd.Reply.Contains("Broadcasted"), "say command failed");
        Assert(ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 1, "say must broadcast to peers");

        var histCmd = new AdminCommandContext { Command = "herald", Arguments = "history 5", CommandLine = "herald history 5" };
        Assert(host.TryHandleAdminCommand(histCmd) && histCmd.Reply.Contains("Storm approaching!"), "herald history failed");

        host.ShutdownAll();

        // Corrupt primary JSONL on disk and verify restart recovers cleanly from .jsonl.bak!
        string jsonlPath = Path.Combine(dataDir, "chat_history.jsonl");
        Assert(File.Exists(jsonlPath) && File.Exists(jsonlPath + ".bak"), "Expected .jsonl and .bak before restart test");
        File.WriteAllText(jsonlPath, "{{{corrupt\n");

        var host2 = new ServerPluginHost(line => { });
        var plugin2 = new HeraldChatServerPlugin();
        ctx.BindHost(host2, plugin2);
        host2.RegisterPlugin(plugin2, ctx);
        var status2 = new AdminCommandContext { Command = "chat", Arguments = "status", CommandLine = "chat status" };
        Assert(host2.TryHandleAdminCommand(status2) && !status2.Reply.Contains("entries=0"),
            "Restart should recover non-empty history from .jsonl.bak: " + status2.Reply);

        var clearCmd = new AdminCommandContext { Command = "chat", Arguments = "clear", CommandLine = "chat clear" };
        Assert(host2.TryHandleAdminCommand(clearCmd), "chat clear failed");
        Assert(!File.Exists(jsonlPath + ".bak"), "chat clear must remove .bak");
        host2.ShutdownAll();
    }

    private sealed class SentPacket
    {
        public uint TargetNetId;
        public ushort MessageId;
        public byte[] Payload = Array.Empty<byte>();
    }

    private sealed class MockWorldView : ISailwindServerWorldView
    {
        private readonly string _dataDir;
        public readonly List<PlayerWorldSnapshot> Players = new();

        public MockWorldView(string dataDir) => _dataDir = dataDir;

        public string GetPluginDataDirectory() => _dataDir;
        public bool IsPaused => false;
        public int StartRegion => 0;
        public ulong EconomyRevision => 1UL;
        public IReadOnlyList<VesselWorldSnapshot> GetVessels() => Array.Empty<VesselWorldSnapshot>();
        public IReadOnlyList<PlayerWorldSnapshot> GetPlayers(bool includeOffline = true)
        {
            if (includeOffline) return Players;
            var online = new List<PlayerWorldSnapshot>(Players.Count);
            for (int i = 0; i < Players.Count; i++)
            {
                if (Players[i].IsOnline) online.Add(Players[i]);
            }
            return online;
        }
        public IReadOnlyList<BubbleWorldSnapshot> GetActiveBubbles() => Array.Empty<BubbleWorldSnapshot>();
        public EconomyWorldSnapshot GetEconomySnapshot() => new();
    }

    private sealed class MockStateAccessor : IServerModStateAccessor
    {
        public bool TryGetGlobal(uint m, ushort k, out byte[] v, out uint r) { v = Array.Empty<byte>(); r = 0; return false; }
        public bool TryGetVessel(Guid g, uint m, ushort k, out byte[] v, out uint r) { v = Array.Empty<byte>(); r = 0; return false; }
        public bool TryGetItem(uint i, uint m, ushort k, out byte[] v, out uint r) { v = Array.Empty<byte>(); r = 0; return false; }
        public bool TryGetPlayer(Guid p, uint m, ushort k, out byte[] v, out uint r) { v = Array.Empty<byte>(); r = 0; return false; }
        public bool TryGetScene(string s, uint m, ushort k, out byte[] v, out uint r) { v = Array.Empty<byte>(); r = 0; return false; }
        public bool TryWriteState(uint m, ModStateScope sc, ushort k, Guid eg, uint eu, string sk, byte[] val, ModVisibility vis, ModWritePolicy wp, bool p, bool d, out uint nr) { nr = 0; return false; }
    }

    private sealed class MockServerContext : ISailwindServerContext
    {
        private readonly Dictionary<uint, IServerModEndpoint> _endpoints = new();
        public readonly List<PeerSessionSnapshot> OnlinePeers = new();
        public readonly List<SentPacket> Sent = new();
        public readonly MockWorldView WorldView;
        private ServerPluginHost? _host;
        private ISailwindServerPlugin? _plugin;

        public MockServerContext(string dataDir) => WorldView = new MockWorldView(dataDir);

        public void BindHost(ServerPluginHost host, ISailwindServerPlugin plugin)
        {
            _host = host;
            _plugin = plugin;
        }

        public long CurrentServerTick => 100L;
        public int GameDay => 7;
        public float TimeOfDay => 14.5f;
        public string WorldId => "smoke-world";
        public IServerModStateAccessor State { get; } = new MockStateAccessor();
        public ISailwindServerWorldView World => WorldView;

        public void RegisterModEndpoint(string modGuid, ushort schemaVersion, IServerModEndpoint handler)
        {
            _endpoints[ModIdHasher.ComputeModId(modGuid)] = handler;
            if (_host != null && _plugin != null)
            {
                var findOwner = typeof(ServerPluginHost).GetMethod(
                    "FindOwnerByPlugin",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var regEp = typeof(ServerPluginHost).GetMethod(
                    "RegisterEndpoint",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                object? owner = findOwner?.Invoke(_host, new object[] { _plugin });
                regEp?.Invoke(_host, new object?[] { owner, modGuid, schemaVersion, handler });
            }
        }

        public void SendModPacketToPeer(uint targetNetId, uint modId, ushort messageId, byte[] payload, bool reliable = true)
        {
            int maxBytes = reliable ? 16384 : 900;
            if (payload != null && payload.Length > maxBytes)
                throw new Exception("Outbound server plugin packet exceeds ModApi ceiling (" + payload.Length + " > " + maxBytes + ")");
            Sent.Add(new SentPacket { TargetNetId = targetNetId, MessageId = messageId, Payload = payload ?? Array.Empty<byte>() });
        }

        public void BroadcastModPacket(uint modId, ushort messageId, byte[] payload, bool reliable = true, uint bubbleId = 0u)
        {
            for (int i = 0; i < OnlinePeers.Count; i++)
                SendModPacketToPeer(OnlinePeers[i].NetId, modId, messageId, payload, reliable);
        }

        public IReadOnlyList<PeerSessionSnapshot> GetOnlinePeers() => OnlinePeers;
        public bool TryGetPeerByNetId(uint netId, out PeerSessionSnapshot peer)
        {
            for (int i = 0; i < OnlinePeers.Count; i++)
            {
                if (OnlinePeers[i].NetId == netId) { peer = OnlinePeers[i]; return true; }
            }
            peer = new PeerSessionSnapshot();
            return false;
        }
        public bool TryGetVesselOwnerCrew(Guid vesselId, out Guid crewId) { crewId = Guid.Empty; return false; }
        public bool IsPlayerInVesselCrew(Guid vesselId, Guid playerId) => false;
        public void KickPeer(uint netId, string reason) { }
        public void BanPlayer(Guid playerId, string reason) { }
        public void LogInfo(string message) { }
        public void LogWarning(string message) { }

        public void ClearPackets() => Sent.Clear();

        public List<SentPacket> TakePacketsFor(uint netId)
        {
            var list = new List<SentPacket>();
            for (int i = 0; i < Sent.Count; i++)
            {
                if (Sent[i].TargetNetId == netId) list.Add(Sent[i]);
            }
            return list;
        }

        public int SentCountFor(uint netId, ushort msgId)
        {
            int count = 0;
            for (int i = 0; i < Sent.Count; i++)
            {
                if (Sent[i].TargetNetId == netId && Sent[i].MessageId == msgId)
                    count++;
            }
            return count;
        }
    }
}
