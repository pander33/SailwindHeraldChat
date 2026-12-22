using System;
using System.Collections.Generic;
using System.IO;
using SailwindCoop.Net;
using SailwindCoop.Server;
using SailwindCoop.Server.Contracts;
using SailwindCoop.Server.Contracts.Atomics;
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
            RunRealAlcLoadCheck(tempWorld);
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

    private static void RunRealAlcLoadCheck(string tempRoot)
    {
        string serverRoot = Path.Combine(tempRoot, "alc_server");
        string worldDir = Path.Combine(serverRoot, "world");
        string pluginsDir = Path.Combine(serverRoot, "server_plugins");
        Directory.CreateDirectory(worldDir);
        Directory.CreateDirectory(pluginsDir);

        string pluginDll = typeof(HeraldChatServerPlugin).Assembly.Location;
        string manifestPath = Path.ChangeExtension(pluginDll, ".plugin.json");
        Assert(File.Exists(pluginDll), "Built SailwindHeraldChat.ServerPlugin.dll not found: " + pluginDll);
        Assert(File.Exists(manifestPath), "Manifest SailwindHeraldChat.ServerPlugin.plugin.json not found: " + manifestPath);

        File.Copy(pluginDll, Path.Combine(pluginsDir, Path.GetFileName(pluginDll)), overwrite: true);
        File.Copy(manifestPath, Path.Combine(pluginsDir, Path.GetFileName(manifestPath)), overwrite: true);

        var cfg = new ServerConfig
        {
            WorldId = "herald-alc-smoke",
            WorldName = "Herald ALC Smoke",
            Port = 0,
            UseRealStarterWorld = false,
            EnableServerPlugins = true,
            ServerPluginsDirectory = "server_plugins",
        };
        using var host = new WorldServerHost(worldDir, new NullTransport(), cfg);
        using var loader = new ServerPluginLoader();
        int loaded = loader.LoadFromConfig(host, serverRoot);
        Assert(loaded == 1, "Expected ServerPluginLoader to load 1 Herald plugin, got " + loaded);
        string status = host.ExecuteAdminCommand("chat status");
        Assert(status.StartsWith("Chat: enabled=", StringComparison.Ordinal), "ALC Herald chat status failed: " + status);
        string plugins = host.ExecuteAdminCommand("plugins");
        Assert(plugins.Contains(HeraldProtocol.ModGuid) && plugins.Contains("api=v1"),
            "Expected plugins output to list Herald with api=v1: " + plugins);
    }

    private sealed class NullTransport : IWorldServerTransport
    {
        public void SendToPeer(uint peerSessionId, byte channel, LiteNetLib.DeliveryMethod method, INetMessage msg) { }
        public void SendRawEnvelope(uint peerSessionId, byte channel, LiteNetLib.DeliveryMethod method,
            uint bubbleId, uint bubbleEpoch, uint senderNetId, MsgType innerType, ArraySegment<byte> innerPayload) { }
        public void SendRawDirect(uint peerSessionId, byte channel, LiteNetLib.DeliveryMethod method,
            MsgType msgType, ArraySegment<byte> payload) { }
        public void DisconnectPeer(uint peerSessionId, RejectReason reason, string detail) { }
    }

    private static void RunServerPluginEndToEnd(string dataDir)
    {
        uint modId = ModIdHasher.ComputeModId(HeraldProtocol.ModGuid);

        Guid idAlice = Guid.NewGuid();
        Guid idBob = Guid.NewGuid();
        Guid idCara = Guid.NewGuid();
        Guid crewA = Guid.NewGuid();
        Guid crewB = Guid.NewGuid();

        var pAlice = new PeerSnapshot { SessionId = 1, NetId = 2u, PlayerId = idAlice, PlayerName = "Alice", RealX = -44500f, RealY = 0f, RealZ = -39000f }; // AlAnkh
        var pBob = new PeerSnapshot { SessionId = 2, NetId = 3u, PlayerId = idBob, PlayerName = "Bob", RealX = 43000f, RealY = 0f, RealZ = -40500f }; // Emerald
        var pCara = new PeerSnapshot { SessionId = 3, NetId = 4u, PlayerId = idCara, PlayerName = "Cara", RealX = -44000f, RealY = 0f, RealZ = -39200f }; // AlAnkh

        var wAlice = new PlayerSnapshot { PlayerId = idAlice, Name = "Alice", IsOnline = true, NetId = 2u, CrewId = crewA };
        var wBob = new PlayerSnapshot { PlayerId = idBob, Name = "Bob", IsOnline = true, NetId = 3u, CrewId = crewB };
        var wCara = new PlayerSnapshot { PlayerId = idCara, Name = "Cara", IsOnline = true, NetId = 4u, CrewId = crewA };

        var ctx = new MockPluginContext(dataDir);
        ctx.WorldImpl.OnlinePeers.AddRange(new[] { pAlice, pBob, pCara });
        ctx.WorldImpl.Players.AddRange(new[] { wAlice, wBob, wCara });

        var plugin = new HeraldChatServerPlugin();
        Assert(plugin.Metadata.ApiVersion == PluginMetadata.CurrentApiVersion && plugin.Metadata.ApiVersion == 1,
            "Expected PluginMetadata.ApiVersion == 1");
        plugin.OnLoad(ctx);
        plugin.OnStart(ctx);

        Assert(ctx.ModNetImpl.Endpoints.TryGetValue(modId, out var registeredEp) && registeredEp.Schema == HeraldProtocol.SchemaVersion,
            "ServerPlugin endpoint not registered");
        Assert(File.Exists(Path.Combine(dataDir, HeraldServerConfig.ConfigFileName)), "Config file not created on init");
        Assert(File.Exists(Path.Combine(dataDir, HeraldChatServerPlugin.StatusFileName)), "Status JSON not created on init");

        // Join Alice -> sends initial history with AllowCrewChannel enabled dynamically
        ctx.EventsImpl.Publish(new PeerJoinedEvent { Peer = pAlice });
        List<SentPacket> aliceJoinPkts = ctx.TakePacketsFor(pAlice.NetId);
        Assert(aliceJoinPkts.Count == 1 && aliceJoinPkts[0].MessageId == HeraldProtocol.MsgChatHistory,
            "Expected initial history on peer join");
        ChatHistoryMsg initHist = HeraldProtocol.DecodeChatHistory(aliceJoinPkts[0].Payload);
        Assert((initHist.PolicyFlags & (byte)ChatPolicyFlags.AllowCrewChannel) != 0,
            "Auto crew mode should enable Crew channel when crews exist");

        // Alice sends Global dispatch -> all 3 receive
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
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
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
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
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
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

        // Pre-populate crewB message before Cara switches into crewB
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pBob, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Crew,
            MediumKind = (byte)ChatMediumKind.Scroll,
            ClientNonce = 10u,
            Text = "Pre-join crewB secret",
        }), reliable: true);
        Assert(ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pCara.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "crewB secret must go only to Bob before Cara joins crewB");

        // Cara switches crewA -> crewB via real-time PlayerCrewChangedEvent
        ctx.ClearPackets();
        wCara.CrewId = crewB;
        ctx.EventsImpl.Publish(new PlayerCrewChangedEvent
        {
            PlayerId = idCara,
            PreviousCrewId = crewA,
            NewCrewId = crewB,
            Reason = "join_crew",
        });

        List<SentPacket> caraScrubPkts = ctx.TakePacketsFor(pCara.NetId);
        Assert(caraScrubPkts.Count == 1 && caraScrubPkts[0].MessageId == HeraldProtocol.MsgChatHistory,
            "Expected immediate history scrub pushed to Cara via PlayerCrewChangedEvent");
        ChatHistoryMsg scrubbed = HeraldProtocol.DecodeChatHistory(caraScrubPkts[0].Payload);
        for (int i = 0; i < scrubbed.Entries.Length; i++)
            Assert(scrubbed.Entries[i].Channel != (byte)ChatChannel.Crew,
                "Cara must see neither old crewA history nor pre-join crewB history");

        // Dave joins afterwards and receives clean history without disturbing Cara
        Guid idDave = Guid.NewGuid();
        var pDave = new PeerSnapshot { SessionId = 4, NetId = 5u, PlayerId = idDave, PlayerName = "Dave", RealX = -44500f, RealY = 0f, RealZ = -39000f };
        var wDave = new PlayerSnapshot { PlayerId = idDave, Name = "Dave", IsOnline = true, NetId = 5u, CrewId = crewB };
        ctx.WorldImpl.OnlinePeers.Add(pDave);
        ctx.WorldImpl.Players.Add(wDave);
        ctx.ClearPackets();
        ctx.EventsImpl.Publish(new PeerJoinedEvent { Peer = pDave });
        Assert(ctx.SentCountFor(pDave.NetId, HeraldProtocol.MsgChatHistory) == 1, "Expected initial history for Dave");

        // Post-join crewB message IS delivered and visible to Cara
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pBob, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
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
        registeredEp.Handler.OnModPacket(pDave, HeraldProtocol.MsgHistoryRequest, reqHistBytes, reliable: true);
        registeredEp.Handler.OnModPacket(pDave, HeraldProtocol.MsgHistoryRequest, reqHistBytes, reliable: true);
        Assert(ctx.SentCountFor(pDave.NetId, HeraldProtocol.MsgChatHistory) == 1,
            "MsgHistoryRequest cooldown should throttle back-to-back requests inside 1s");

        // Switch config to strict_items + prefab allowlists + rateLimit=10 and run 'chat reload'
        var strictCfg = new HeraldServerConfig
        {
            ChatEnabled = true,
            ChatPolicy = HeraldServerConfig.ChatPolicyStrictItems,
            ChatRateLimitPer10s = 10,
            ChatHistorySize = 60,
            StrictVerifyServerItems = true,
            InkPrefabIndices = new[] { 301 },
            TotemPrefabIndices = new[] { 401 },
        };
        strictCfg.Save(Path.Combine(dataDir, HeraldServerConfig.ConfigFileName));
        ctx.ClearPackets();
        string reloadReply = ctx.RunCommand("chat", "reload");
        Assert(reloadReply.Contains("strict_items"), "chat reload failed: " + reloadReply);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatHistory) == 1, "Reload must broadcast updated history flags");

        // Seed authoritative world items
        ctx.WorldImpl.Items[1001u] = new ItemSnapshot
        {
            ItemId = 1001u, PrefabIndex = 301, Placement = ContractItemPlacementKind.PlayerBelt,
            HolderPlayerId = idAlice, Health = 1f, HasRealPos = true, RealX = pAlice.RealX, RealY = 0f, RealZ = pAlice.RealZ,
        };
        ctx.WorldImpl.Items[1002u] = new ItemSnapshot
        {
            ItemId = 1002u, PrefabIndex = 301, Placement = ContractItemPlacementKind.Tombstone,
            HolderPlayerId = idAlice, Health = 1f,
        };
        ctx.WorldImpl.Items[1003u] = new ItemSnapshot
        {
            ItemId = 1003u, PrefabIndex = 301, Placement = ContractItemPlacementKind.WorldShore,
            HasRealPos = true, RealX = pAlice.RealX + 100f, RealY = 0f, RealZ = pAlice.RealZ, Health = 1f,
        };
        ctx.WorldImpl.Items[2001u] = new ItemSnapshot
        {
            ItemId = 2001u, PrefabIndex = 401, Placement = ContractItemPlacementKind.WorldShore,
            HasRealPos = true, RealX = pAlice.RealX + 2f, RealY = 0f, RealZ = pAlice.RealZ, Health = -1f,
        };
        ctx.WorldImpl.Items[2002u] = new ItemSnapshot
        {
            ItemId = 2002u, PrefabIndex = 401, Placement = ContractItemPlacementKind.WorldShore,
            HasRealPos = true, RealX = pAlice.RealX + 4f, RealY = 0f, RealZ = pAlice.RealZ, Health = 0.8f,
        };

        // Strict mode rejects Alice without ink, with tombstoned ink, or with far-away ink
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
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

        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInk,
            ClientNonce = 5u,
            Text = "Spoofed tombstoned ink",
            InkItemId = 1002u,
        }), reliable: true);
        Assert(HeraldProtocol.DecodeChatDeliver(ctx.TakePacketsFor(pAlice.NetId)[0].Payload).IsNotice,
            "Strict verify must reject tombstoned InkItemId");

        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInk,
            ClientNonce = 6u,
            Text = "Spoofed distant ink",
            InkItemId = 1003u,
        }), reliable: true);
        Assert(HeraldProtocol.DecodeChatDeliver(ctx.TakePacketsFor(pAlice.NetId)[0].Payload).IsNotice,
            "Strict verify must reject distant InkItemId (>12m)");

        // Valid ink + exhausted totem (#2001 Health=-1) -> downgraded Global -> Region
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem,
            ClientNonce = 7u,
            Text = "Exhausted totem check",
            InkItemId = 1001u,
            TotemItemId = 2001u,
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "Exhausted totem (Health=-1) must downgrade Global -> Region");

        // Spoofed duplicate ItemId -> downgraded Global -> Region
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem,
            ClientNonce = 8u,
            Text = "Duplicate item id check",
            InkItemId = 1001u,
            TotemItemId = 1001u,
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "TotemItemId==InkItemId must downgrade Global -> Region");

        // Valid belt ink (#1001) + valid nearby healthy totem (#2002) -> delivered Global to Bob
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem,
            ClientNonce = 9u,
            Text = "Authoritative global dispatch!",
            InkItemId = 1001u,
            TotemItemId = 2002u,
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 1,
            "Verified belt Ink + nearby healthy Totem must deliver Global to Bob");

        // NaN totem health must fail closed
        ctx.WorldImpl.Items[2003u] = new ItemSnapshot
        {
            ItemId = 2003u, PrefabIndex = 401, Placement = ContractItemPlacementKind.WorldShore,
            HasRealPos = true, RealX = pAlice.RealX + 1f, RealY = 0f, RealZ = pAlice.RealZ, Health = float.NaN,
        };
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem,
            ClientNonce = 12u,
            Text = "NaN totem test",
            InkItemId = 1001u,
            TotemItemId = 2003u,
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "NaN totem Health must downgrade Global -> Region");

        // Crewmate's held InkSet on same boat must be rejected for Alice
        pAlice.AboardBoatIndex = 1;
        ctx.WorldImpl.Items[1004u] = new ItemSnapshot
        {
            ItemId = 1004u, PrefabIndex = 301, Placement = ContractItemPlacementKind.PlayerHand,
            HolderPlayerId = idCara, BoatIndex = 1, Health = 1f, HasRealPos = true, RealX = pAlice.RealX, RealY = 0f, RealZ = pAlice.RealZ,
        };
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInk,
            ClientNonce = 13u,
            Text = "Crewmate ink spoof",
            InkItemId = 1004u,
        }), reliable: true);
        Assert(HeraldProtocol.DecodeChatDeliver(ctx.TakePacketsFor(pAlice.NetId)[0].Payload).IsNotice,
            "Another player's held InkSet must not satisfy Alice's strict_items check");

        // Corrupt JSON on 'chat reload' must keep active strict_items config
        string cfgPath = Path.Combine(dataDir, HeraldServerConfig.ConfigFileName);
        string validStrictJson = File.ReadAllText(cfgPath);
        File.WriteAllText(cfgPath, "{broken_json!!!");
        Assert(ctx.RunCommand("chat", "reload").Contains("Failed"), "Corrupt config reload must report failure");
        Assert(ctx.RunCommand("chat", "status").Contains("policy=strict_items"), "Failed reload must preserve strict_items policy");

        // Empty allowlist + single item nearby: TotemItemId=0 must NOT double-count InkItemId=1001 as a Totem
        var emptyAllowCfg = new HeraldServerConfig
        {
            ChatEnabled = true,
            ChatPolicy = HeraldServerConfig.ChatPolicyStrictItems,
            ChatRateLimitPer10s = 20,
            ChatHistorySize = 60,
            StrictVerifyServerItems = true,
        };
        emptyAllowCfg.Save(cfgPath);
        Assert(ctx.RunCommand("chat", "reload").Contains("Reloaded"), "empty allow reload failed");
        ctx.WorldImpl.Items.Clear();
        ctx.WorldImpl.Items[1001u] = new ItemSnapshot
        {
            ItemId = 1001u, PrefabIndex = 301, Placement = ContractItemPlacementKind.PlayerBelt,
            HolderPlayerId = idAlice, Health = 1f, HasRealPos = true, RealX = pAlice.RealX, RealY = 0f, RealZ = pAlice.RealZ,
        };
        ctx.ClearPackets();
        registeredEp.Handler.OnModPacket(pAlice, HeraldProtocol.MsgChatSend, HeraldProtocol.EncodeChatSend(new ChatSendMsg
        {
            Channel = (byte)ChatChannel.Global,
            MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem,
            ClientNonce = 14u,
            Text = "Single item reuse spoof",
            InkItemId = 1001u,
            TotemItemId = 0u,
        }), reliable: true);
        Assert(ctx.SentCountFor(pAlice.NetId, HeraldProtocol.MsgChatDeliver) == 1 &&
               ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 0,
            "With only 1 item nearby, TotemItemId=0 must NOT reuse InkItemId=1001 as Totem");

        // Restore valid strict config
        File.WriteAllText(cfgPath, validStrictJson);
        Assert(ctx.RunCommand("chat", "reload").Contains("Reloaded"), "restore reload failed");

        // Single-crew mode flag disables AllowCrewChannel in auto mode immediately
        ctx.WorldImpl.SingleCrewMode = true;
        ctx.ClearPackets();
        plugin.OnServerTick(200L, 1.5);
        List<SentPacket> scPkts = ctx.TakePacketsFor(pAlice.NetId);
        Assert(scPkts.Count == 1 &&
               (HeraldProtocol.DecodeChatHistory(scPkts[0].Payload).PolicyFlags & (byte)ChatPolicyFlags.AllowCrewChannel) == 0,
            "IsSingleCrewMode=true must disable AllowCrewChannel in crewMode=auto");
        ctx.WorldImpl.SingleCrewMode = false;

        // Admin 'say', 'chat status', 'herald history'
        ctx.ClearPackets();
        Assert(ctx.RunCommand("say", "Storm approaching!").Contains("Broadcasted"), "say command failed");
        Assert(ctx.SentCountFor(pBob.NetId, HeraldProtocol.MsgChatDeliver) == 1, "say must broadcast to peers");
        Assert(ctx.RunCommand("herald", "history 5").Contains("Storm approaching!"), "herald history failed");

        plugin.OnStop();

        // Corrupt primary JSONL on disk and verify restart recovers cleanly from .jsonl.bak!
        string jsonlPath = Path.Combine(dataDir, "chat_history.jsonl");
        Assert(File.Exists(jsonlPath) && File.Exists(jsonlPath + ".bak"), "Expected .jsonl and .bak before restart test");
        File.WriteAllText(jsonlPath, "{{{corrupt\n");

        var ctx2 = new MockPluginContext(dataDir);
        ctx2.WorldImpl.OnlinePeers.AddRange(ctx.WorldImpl.OnlinePeers);
        ctx2.WorldImpl.Players.AddRange(ctx.WorldImpl.Players);
        var plugin2 = new HeraldChatServerPlugin();
        plugin2.OnLoad(ctx2);
        plugin2.OnStart(ctx2);
        string status2 = ctx2.RunCommand("chat", "status");
        Assert(!status2.Contains("entries=0"), "Restart should recover non-empty history from .jsonl.bak: " + status2);
        Assert(ctx2.RunCommand("chat", "clear").Contains("Cleared"), "chat clear failed");
        Assert(!File.Exists(jsonlPath + ".bak"), "chat clear must remove .bak");
        plugin2.OnStop();
    }

    private sealed class SentPacket
    {
        public uint TargetNetId;
        public ushort MessageId;
        public byte[] Payload = Array.Empty<byte>();
    }

    private sealed class MockLogger : IPluginLogger
    {
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
    }

    private sealed class MockEventBus : IServerEventBus
    {
        private readonly Dictionary<Type, List<Delegate>> _handlers = new();
        public IDisposable Subscribe<TEvent>(Action<TEvent> handler, ContractEventPriority priority = ContractEventPriority.Normal)
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out var list))
                _handlers[typeof(TEvent)] = list = new List<Delegate>();
            list.Add(handler);
            return new NoopDisposable();
        }

        public void Publish<TEvent>(TEvent ev)
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out var list)) return;
            foreach (Delegate d in list) ((Action<TEvent>)d)(ev);
        }
    }

    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }

    private sealed class MockWorldQuery : IWorldQueryService
    {
        public readonly List<PeerSnapshot> OnlinePeers = new();
        public readonly List<PlayerSnapshot> Players = new();
        public readonly Dictionary<uint, ItemSnapshot> Items = new();
        public bool SingleCrewMode;

        public long CurrentServerTick => 100L;
        public int GameDay => 7;
        public float TimeOfDay => 14.5f;
        public string WorldId => "smoke-world";
        public bool IsPaused => false;
        public int StartRegion => 0;
        public ulong EconomyRevision => 1UL;
        public bool IsSingleCrewMode => SingleCrewMode;

        public IReadOnlyList<PeerSnapshot> GetOnlinePeers() => OnlinePeers;
        public bool TryGetPeerByNetId(uint netId, out PeerSnapshot peer)
        {
            for (int i = 0; i < OnlinePeers.Count; i++)
                if (OnlinePeers[i].NetId == netId) { peer = OnlinePeers[i]; return true; }
            peer = new PeerSnapshot();
            return false;
        }
        public IReadOnlyList<VesselSnapshot> GetVessels() => Array.Empty<VesselSnapshot>();
        public IReadOnlyList<PlayerSnapshot> GetPlayers(bool includeOffline = true)
        {
            if (includeOffline) return Players;
            var online = new List<PlayerSnapshot>(Players.Count);
            for (int i = 0; i < Players.Count; i++)
                if (Players[i].IsOnline) online.Add(Players[i]);
            return online;
        }
        public IReadOnlyList<BubbleSnapshot> GetActiveBubbles() => Array.Empty<BubbleSnapshot>();
        public EconomySnapshot GetEconomySnapshot() => new();
        public IReadOnlyList<ItemSnapshot> GetItems(bool includeTombstones = false)
        {
            var list = new List<ItemSnapshot>(Items.Count);
            foreach (ItemSnapshot item in Items.Values)
            {
                if (!includeTombstones && item.Placement == ContractItemPlacementKind.Tombstone) continue;
                list.Add(item);
            }
            return list;
        }
        public bool TryGetItem(uint itemId, out ItemSnapshot item)
        {
            if (Items.TryGetValue(itemId, out ItemSnapshot? found) && found != null) { item = found; return true; }
            item = new ItemSnapshot();
            return false;
        }
        public IReadOnlyList<ItemSnapshot> GetNearbyItems(Guid playerId, float radiusMeters = 15f)
        {
            var list = new List<ItemSnapshot>();
            double rSq = (double)radiusMeters * radiusMeters;
            PlayerSnapshot? p = null;
            for (int i = 0; i < Players.Count; i++)
                if (Players[i].PlayerId == playerId) { p = Players[i]; break; }
            foreach (ItemSnapshot item in Items.Values)
            {
                if (item.Placement == ContractItemPlacementKind.Tombstone) continue;
                if (item.HolderPlayerId == playerId) { list.Add(item); continue; }
                if (p != null && item.HasRealPos)
                {
                    double dx = (double)item.RealX - p.X;
                    double dy = (double)item.RealY - p.Y;
                    double dz = (double)item.RealZ - p.Z;
                    if (dx * dx + dy * dy + dz * dz <= rSq) list.Add(item);
                }
            }
            return list;
        }
        public bool TryGetVesselOwnerCrew(Guid vesselId, out Guid crewId) { crewId = Guid.Empty; return false; }
        public bool IsPlayerInVesselCrew(Guid vesselId, Guid playerId) => false;
    }

    private sealed class MockModNet : IModNetworkService
    {
        public readonly Dictionary<uint, (ushort Schema, IServerModEndpointV4 Handler)> Endpoints = new();
        public readonly List<SentPacket> Sent = new();
        private readonly MockWorldQuery _world;

        public MockModNet(MockWorldQuery world) => _world = world;
        public uint ComputeModId(string modGuid) => ModIdHasher.ComputeModId(modGuid);
        public void RegisterEndpoint(string modGuid, ushort schemaVersion, IServerModEndpointV4 handler)
            => Endpoints[ComputeModId(modGuid)] = (schemaVersion, handler);
        public void SendToPeer(uint targetNetId, uint modId, ushort messageId, byte[] payload, bool reliable = true)
        {
            int maxBytes = reliable ? 16384 : 900;
            if (payload != null && payload.Length > maxBytes)
                throw new Exception("Outbound server plugin packet exceeds ModApi ceiling (" + payload.Length + " > " + maxBytes + ")");
            Sent.Add(new SentPacket { TargetNetId = targetNetId, MessageId = messageId, Payload = payload ?? Array.Empty<byte>() });
        }
        public void Broadcast(uint modId, ushort messageId, byte[] payload, bool reliable = true, uint bubbleId = 0u)
        {
            for (int i = 0; i < _world.OnlinePeers.Count; i++)
                SendToPeer(_world.OnlinePeers[i].NetId, modId, messageId, payload, reliable);
        }
        public void RegisterRpcHandler(string modGuid, ushort schemaVersion, ushort requestMessageId, Func<PeerSnapshot, byte[], byte[]> handler) { }
        public void SendRpcRequest(uint targetNetId, uint modId, ushort messageId, byte[] requestPayload, Action<byte[]> onResponse, long timeoutMs = 5000L) { }
        public bool HasCompatibleClient(uint peerNetId, uint modId, ushort minSchemaVersion = 1) => true;
    }

    private sealed class MockCommands : ICommandRegistry
    {
        public readonly Dictionary<string, Func<string, string, string>> Commands = new(StringComparer.OrdinalIgnoreCase);
        public void RegisterCommand(string name, Func<string, string, string> execute, string usage = "", string description = "", params string[] aliases)
        {
            Commands[name] = execute;
            if (aliases != null)
                foreach (string a in aliases)
                    if (!string.IsNullOrWhiteSpace(a)) Commands[a] = execute;
        }
    }

    private sealed class MockScheduler : ISchedulerContract
    {
        public IDisposable RunAfter(long delayMs, Action callback) => new NoopDisposable();
        public IDisposable RunEvery(long intervalMs, Action callback) => new NoopDisposable();
        public IDisposable RunEvery(long intervalMs, Action<double> callbackWithDeltaSeconds) => new NoopDisposable();
        public bool EnqueueMainThread(Action callback) { callback?.Invoke(); return true; }
    }

    private sealed class MockStorage : IPluginStorageService
    {
        private readonly string _dir;
        public MockStorage(string dir) => _dir = dir;
        public string GetDataDirectory() => _dir;
        public bool TryReadSidecar(string key, out byte[] payload) { payload = Array.Empty<byte>(); return false; }
        public void WriteSidecar(string key, byte[] payload) { }
        public Dictionary<string, object> LoadJsonConfig(string fileName) => new();
        public void SaveJsonConfig(string fileName, Dictionary<string, object> data) { }
    }

    private sealed class MockPluginContext : IPluginContext
    {
        public readonly MockWorldQuery WorldImpl = new();
        public readonly MockEventBus EventsImpl = new();
        public readonly MockModNet ModNetImpl;
        public readonly MockCommands CommandsImpl = new();
        public readonly MockStorage StorageImpl;

        public MockPluginContext(string dataDir)
        {
            StorageImpl = new MockStorage(dataDir);
            ModNetImpl = new MockModNet(WorldImpl);
        }

        public PluginMetadata Metadata { get; } = new() { Guid = HeraldProtocol.ModGuid, ApiVersion = PluginMetadata.CurrentApiVersion };
        public PluginPermission GrantedPermissions => PluginPermission.WorldRead | PluginPermission.ModNetwork | PluginPermission.CustomCommands | PluginPermission.FileStorage;
        public bool HasPermission(PluginPermission permission) => (GrantedPermissions & permission) == permission;
        public IPluginLogger Logger { get; } = new MockLogger();
        public IServerEventBus Events => EventsImpl;
        public IPluginServiceRegistry Services => throw new NotImplementedException();
        public IWorldQueryService World => WorldImpl;
        public IPortCatalogContract Ports => throw new NotImplementedException();
        public IEconomyMutationService Economy => throw new NotImplementedException();
        public IItemMutationService Items => throw new NotImplementedException();
        public IVesselMutationService Vessels => throw new NotImplementedException();
        public IWorldControlService Control => throw new NotImplementedException();
        public IModerationService Moderation => throw new NotImplementedException();
        public IModNetworkService ModNet => ModNetImpl;
        public IModStateService State => throw new NotImplementedException();
        public ICommandRegistry Commands => CommandsImpl;
        public IPanelExtensionContract Panel => throw new NotImplementedException();
        public ISchedulerContract Scheduler { get; } = new MockScheduler();
        public IPluginStorageService Storage => StorageImpl;
        public IAtomicCatalogRegistrarV1 AtomicCatalog => null!;

        public string RunCommand(string name, string args)
            => CommandsImpl.Commands.TryGetValue(name, out var fn) ? fn(name, args) : "Unknown command: " + name;
        public void ClearPackets() => ModNetImpl.Sent.Clear();
        public List<SentPacket> TakePacketsFor(uint netId)
        {
            var list = new List<SentPacket>();
            for (int i = 0; i < ModNetImpl.Sent.Count; i++)
                if (ModNetImpl.Sent[i].TargetNetId == netId) list.Add(ModNetImpl.Sent[i]);
            return list;
        }
        public int SentCountFor(uint netId, ushort msgId)
        {
            int count = 0;
            for (int i = 0; i < ModNetImpl.Sent.Count; i++)
                if (ModNetImpl.Sent[i].TargetNetId == netId && ModNetImpl.Sent[i].MessageId == msgId) count++;
            return count;
        }
    }
}
