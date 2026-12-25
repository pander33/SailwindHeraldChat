using System;
using System.Linq;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.CSharp;
using Mono.Cecil;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Core;

namespace HeraldClientSmoke
{
    internal static class Program
    {
        private static void TestReleasedHeraldProjection()
        {
            var policy = typeof(HeraldScrollContent).GetMethod("KeepFreeNativePageClosed",
                BindingFlags.Public | BindingFlags.Static);
            Assert(policy != null, "rolled Herald release lost its hand-only protection against an accepted open snapshot");
            bool Close(bool standalone, bool localHand, bool knownPlacement, bool remoteHand) =>
                (bool)policy.Invoke(null, new object[] { standalone, localHand, knownPlacement, remoteHand });
            Assert(Close(true, false, true, false), "a released Herald must not project blank native paper after its hand goes away");
            Assert(!Close(true, true, true, false) && !Close(true, false, true, true),
                "local pickup and accepted remote-held open state are not free paper");
            Assert(!Close(true, false, false, false), "unknown/old Co-op placement cannot suppress a possible remote held page");
            Assert(!Close(false, false, true, false), "Guide and ordinary scrolls retain native geometry");
            var terminal = typeof(HeraldScrollContent).GetMethod("ShouldRollTerminalHeldReader",
                BindingFlags.Public | BindingFlags.Static);
            Assert(terminal != null, "Esc and every terminal local reader release must roll the physical held scroll, not reveal blank base texture");
            bool Roll(bool ownedReader, bool exactHeld, bool vanillaTransfer, bool sameRebind) =>
                (bool)terminal.Invoke(null, new object[] { ownedReader, exactHeld, vanillaTransfer, sameRebind });
            Assert(Roll(true, true, false, false) && !Roll(false, true, false, false) &&
                !Roll(true, false, false, false) && !Roll(true, true, true, false) &&
                !Roll(true, true, false, true),
                "only terminal exact old held reader rolls; unrelated/new/remote/desk or same-item rebind untouched");
            var suspend = typeof(HeraldScrollContent).GetMethod("CanKeepSuspendedHeldVisual", BindingFlags.Public | BindingFlags.Static);
            Assert(suspend != null, "external modal keeps a valid held visual or terminally rolls");
            bool Keep(bool exact, bool valid) => (bool)suspend.Invoke(null,new object[]{exact,valid});
            Assert(Keep(true,true) && !Keep(false,true) && !Keep(true,false),
                "temporary modal may keep an exact valid visual lease without input, never a lost or remote lease");
            var leaseType = typeof(HeraldScrollContent).Assembly.GetType("SailwindHeraldChat.Core.HeraldHeldRollLeases`2");
            Assert(leaseType != null, "two simultaneous VR hand rolls must not overwrite one another");
            leaseType = leaseType.MakeGenericType(typeof(object), typeof(object));
            var leases = Activator.CreateInstance(leaseType, nonPublic: true);
            object a = new object(), b = new object(), c = new object(), left = new object(), right = new object(), other = new object();
            object Call(string method, params object[] args) =>
                leaseType.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(leases, args);
            bool Set(object item, object hand) => (bool)Call("TrySet", item, hand);
            bool Own(object item, object hand) => (bool)Call("Contains", item, hand);
            Assert(Set(a, left) && Set(b, right) && Own(a,left) && Own(b,right) &&
                !Set(c,other) && Own(a,left) && Own(b,right),
                "two independently rolled VR hands retain exact item/hand identity, bounded to two");
            Assert(!HeraldScrollContent.ResolveScrollPresentation(true, Own(a,left),false,false,false),
                "late accepted open on A is suppressed even after B rolls");
            Call("Remove", b);
            Assert(Own(a,left) && !Own(b,right) && Set(b,right), "unroll B does not clear A");
            Call("Remove", b);
            Assert(Own(a,left) && !Own(b,right) && Set(c,right), "drop B leaves A rolled and frees only right-hand slot");
            Assert(Set(b,left) && !Own(a,left) && Own(b,left) && Own(c,right),
                "a replacement in the same hand supersedes only that hand");
            Call("Clear");
            Assert(!Own(b,left) && !Own(c,right), "session reset clears both exact leases");
            Console.WriteLine("  [PASS] Herald release/pickup/belt/desk projection ownership");
        }

        private static void TestSharedGroundProjection()
        {
            var resolve = typeof(HeraldScrollContent).GetMethod("ResolveScrollPresentation",
                BindingFlags.Public | BindingFlags.Static);
            Assert(resolve != null, "free Herald is currently always native-closed and cannot accept a shared open bit");
            bool Open(bool incoming, bool rolled, bool sharedKnown, bool sharedOpen, bool legacyFree) =>
                (bool)resolve.Invoke(null, new object[] { incoming, rolled, sharedKnown, sharedOpen, legacyFree });
            Assert(Open(false, false, true, true, true) && !Open(true, false, true, false, false),
                "shared server bit overrides an ordinary stale open or close sample");
            Assert(!Open(true, true, false, false, false) && !Open(true, false, false, false, true) &&
                Open(true, false, false, false, false), "held roll, old Co-op free desk and remote held conventions preserved");
            var ready = typeof(HeraldScrollContent).GetMethod("CanCompleteSharedDeskIntent",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(int) }, null);
            Assert(ready != null, "local reader must wait for its own exact server acknowledgement, not another player's open");
            bool Ready(bool exact, bool reachable, bool desired, bool actual, bool known, bool current, int receipt = 2) =>
                (bool)ready.Invoke(null, new object[] { exact, reachable, desired, actual, known, current, receipt });
            Assert(Ready(true, true, true, true, true, true) && Ready(true, true, false, false, true, true) &&
                !Ready(true, true, true, false, true, true) && !Ready(false, true, true, true, true, true) &&
                !Ready(true, false, true, true, true, true) && !Ready(true, true, true, true, false, true) &&
                !Ready(true, true, true, true, true, false), "stale/denied/expired or lost desk intent never creates a local reader");
            Assert(!Ready(true, true, true, true, true, true, 0) &&
                !Ready(true, true, true, true, true, true, 1) &&
                !Ready(true, true, true, true, true, true, 3) &&
                Ready(true, true, true, true, true, true, 2),
                "remote open while own ack pending, cancellation on epoch/custody and opposite rejection cannot capture local input");
            Console.WriteLine("  [PASS] Shared ground page accepted state, remote reader and lifetime");
        }

        private static void TestMirrorTransport()
        {
            var sent=new List<HeraldMirrorFrame>();
            ulong nonce=10;
            var session=new HeraldMirrorSession(sent.Add,()=>++nonce);
            var route=new HeraldMirrorRoute(55,7,9);
            var otherRoute=new HeraldMirrorRoute(55,7,10);
            var item=new HeraldMirrorItem(111,24640,8);
            object local=new object(), hand=new object(), remote=new object(), replacement=new object();
            int captures=0, retired=0;
            session.WatchRetired += _=>retired++;
            byte[] body={1,2,3};
            byte[] Capture(){ captures++; return body; }
            object Decode(byte[] b)=>b.Length==3 ? new object() : null;
            HeraldMirrorFrame Reply(HeraldMirrorKind kind,HeraldMirrorFrame request,uint actor=2,
                ulong token=99,uint life=3,uint? seq=null,byte[] content=null) =>
                new HeraldMirrorFrame { Kind=kind, Route=route, Challenge=100, Item=request.Item,
                    Actor=actor, Token=token, Life=life, Seq=seq??request.Seq, Body=content??Array.Empty<byte>() };
            // No private body before a current route and authenticated Ready.
            session.SetAuthor(local,hand,item,0); session.Pump(0);
            Assert(sent.Count==0 && !session.TryPublish(0,Capture) && captures==0,"legacy/no-route no probe or payload");
            session.SetRoute(route,2,0); session.SetAuthor(local,hand,item,0); session.Pump(0);
            var probe=sent.Single();
            byte[] p=probe.Pack();
            Assert(p.Length==60 && p[0]==1 && p[1]==0 && BitConverter.ToUInt64(p,12)==nonce,
                "exact server 60-byte Probe golden");
            Assert(!session.TryPublish(.1f,Capture) && captures==0,"legacy server ignoring Probe never sees visible data");
            var ready=new HeraldMirrorFrame{ Kind=HeraldMirrorKind.Ready,Route=route,Challenge=nonce,Token=100 };
            var wire=ready.Pack();
            Assert(HeraldMirrorFrame.TryReadResponse(wire,out var parsed) && parsed.Token==100 &&
                !HeraldMirrorFrame.TryReadResponse(wire.Concat(new byte[]{1}).ToArray(),out _) &&
                !HeraldMirrorFrame.TryReadResponse(wire.Take(59).ToArray(),out _),"strict Ready length and wire shape");
            parsed.Challenge++; Assert(!session.Receive(parsed,.1f,Decode),"wrong handshake nonce");
            parsed.Challenge=nonce; parsed.Route=otherRoute;
            Assert(!session.Receive(parsed,.1f,Decode),"wrong current route");
            Assert(session.Receive(ready,.2f,Decode),"exact Ready");
            session.Pump(.2f); var begin=sent.Last();
            Assert(begin.Kind==HeraldMirrorKind.Begin && begin.Item.Id==item.Id && begin.Challenge==100 &&
                begin.Token==0 && begin.Life==0 && begin.Seq!=0 && begin.Body.Length==0,"author intent only after Ready");
            Assert(!session.Receive(Reply(HeraldMirrorKind.ReaderGrant,begin,seq:begin.Seq+1),.21f,Decode),
                "unrelated grant request");
            Assert(session.Receive(Reply(HeraldMirrorKind.ReaderGrant,begin),.22f,Decode) &&
                !session.TryPublish(.23f,Capture) && captures==0,"granted without demand remains private");
            Assert(!session.Receive(Reply(HeraldMirrorKind.Demand,begin,token:98,seq:1),.23f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Demand,begin,seq:1),.24f,Decode),"exact token demand");
            Assert(session.TryPublish(.25f,Capture) && sent.Last().Kind==HeraldMirrorKind.Snapshot &&
                sent.Last().Body.SequenceEqual(body) && captures==1,"only granted/visible demand may capture");
            body=new byte[]{4,5,6};
            Assert(!session.TryPublish(.30f,Capture) && captures==1 && session.TryPublish(.46f,Capture),
                "5Hz maximum, latest changed page");
            body=new byte[]{4,5,6};
            Assert(!session.TryPublish(.68f,Capture),"byte-identical page does not send");
            session.Receive(Reply(HeraldMirrorKind.Demand,begin,seq:0),.7f,Decode);
            int before=captures;
            Assert(!session.TryPublish(.90f,Capture) && captures==before,"no demand no private capture");
            session.Receive(Reply(HeraldMirrorKind.Demand,begin,seq:1),.91f,Decode);
            Assert(session.TryPublish(.92f,Capture),"new demand reasserts latest unchanged page");
            session.EndAuthor();
            Assert(sent.Last().Kind==HeraldMirrorKind.End && sent.Last().Body.Length==0 &&
                !session.TryPublish(1.2f,Capture) && !session.Receive(Reply(HeraldMirrorKind.Demand,begin,seq:1),1.2f,Decode),
                "close retires author and stale grant data");
            // Watch only visible/current exact local item; accepted server view gets immediate ACK.
            session.BeginWatchScan(); session.MarkWatch(remote,item,1.3f); session.EndWatchScan(); session.Pump(1.3f);
            var watch=sent.Last();
            Assert(watch.Kind==HeraldMirrorKind.Watch && watch.Body.Length==0 &&
                session.Receive(Reply(HeraldMirrorKind.WatchGrant,watch,actor:3,token:101),1.31f,Decode),
                "exact watcher granted independently of author");
            var snap=Reply(HeraldMirrorKind.Snapshot,watch,actor:3,token:101,seq:2,content:body);
            Assert(!session.Receive(Reply(HeraldMirrorKind.Snapshot,watch,actor:4,token:101,seq:2,content:body),1.32f,Decode),
                "wrong reader identity is not displayed");
            Assert(session.Receive(snap,1.33f,Decode) && sent.Last().Kind==HeraldMirrorKind.Ack &&
                sent.Last().Seq==2 && session.TryGetView(remote,item,1.34f,out _,out ulong token,out uint seq) &&
                token==101 && seq==2 && !session.TryGetView(replacement,item,1.34f,out _,out _,out _),
                "fresh exact observer snapshot + ACK, no reincarnated object");
            Assert(!session.Receive(snap,1.35f,Decode),"stale duplicate sequence cannot repaint");
            session.BeginWatchScan(); session.EndWatchScan();
            Assert(retired==1 && sent.Last().Kind==HeraldMirrorKind.Unwatch &&
                !session.TryGetView(remote,item,1.4f,out _,out _,out _) && !session.Receive(snap,1.4f,Decode),
                "hidden/out-of-scope page clears view immediately");
            session.SetRoute(otherRoute,2,1.5f); session.Pump(1.5f);
            Assert(!session.Ready && !session.Receive(ready,1.6f,Decode) && sent.Last().Kind==HeraldMirrorKind.Probe,
                "new route invalidates old nonce, watcher and writer");
            // A synthetic editing session: private draft remains in the local
            // model, but losing visibility/blur/tab terminates the author token.
            session.SetRoute(route,2,2f); session.Pump(2f);
            var ready2=new HeraldMirrorFrame{ Kind=HeraldMirrorKind.Ready,Route=route,Challenge=nonce,Token=100 };
            Assert(!session.Receive(ready,2.01f,Decode) && session.Receive(ready2,2.01f,Decode),
                "same world/bubble rejoin has a fresh process nonce; old Ready rejected");
            var owned=new HeraldMirrorItem(item.Id,item.Prefab,9,2);
            session.SetAuthor(local,hand,owned,2.02f);session.Pump(2.02f);
            var privateBegin=sent.Last();
            Assert(session.Receive(Reply(HeraldMirrorKind.ReaderGrant,privateBegin,token:200),2.03f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Demand,privateBegin,token:200,seq:1),2.04f,Decode),"private author granted");
            byte[] draft={9,8,7};
            Assert(session.TryPublish(2.05f,()=>draft),"visible opted-in draft");
            session.EndAuthor(); // blur/tab switch, not deletion of local draft
            int afterClose=sent.Count;
            Assert(draft.Length==3 && !session.TryPublish(2.3f,()=>draft) && sent.Count==afterClose &&
                sent.Last().Kind==HeraldMirrorKind.End,"hidden local draft remains local and old author revoked");
            session.SetAuthor(local,hand,owned,2.31f);session.Pump(2.31f);
            var tabBegin=sent.Last();
            Assert(tabBegin.Seq!=privateBegin.Seq &&
                !session.Receive(Reply(HeraldMirrorKind.ReaderGrant,privateBegin,token:200),2.32f,Decode),
                "tab switch reauthorizes; delayed grant from previous private tab rejected");
            Assert(session.Receive(Reply(HeraldMirrorKind.ReaderGrant,tabBegin,token:201),2.33f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Demand,tabBegin,token:201,seq:1),2.34f,Decode) &&
                session.TryPublish(2.35f,()=>new byte[]{1,1,1}),"only new visible page can be captured");
            Assert(!session.TryPublish(2.60f,()=>{session.EndAuthor();return draft;}),
                "terminal transition during capture cannot publish stale bytes");
            // Remote hand changes while replica identity stays; revoke before
            // delayed network Revoke. Exact actor must match the new holder.
            var handA=new HeraldMirrorItem(item.Id,item.Prefab,10,3);
            var handB=new HeraldMirrorItem(item.Id,item.Prefab,11,4);
            session.BeginWatchScan();session.MarkWatch(remote,handA,3f);session.EndWatchScan();session.Pump(3f);
            var watchA=sent.Last();
            Assert(session.Receive(Reply(HeraldMirrorKind.WatchGrant,watchA,actor:3,token:202),3.01f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Snapshot,watchA,actor:3,token:202,seq:1,content:draft),3.02f,Decode),
                "watcher sees current actual holder's visible frame");
            session.PruneWatches(_=>handB);
            Assert(!session.TryGetView(remote,handB,3.03f,out _,out _,out _) &&
                !session.Receive(Reply(HeraldMirrorKind.Snapshot,watchA,actor:3,token:202,seq:2,content:draft),3.03f,Decode),
                "holder A→B removes old private frame immediately even same native reference");
            session.BeginWatchScan();session.MarkWatch(remote,handB,3.04f);session.EndWatchScan();session.Pump(3.04f);
            var watchB=sent.Last();
            Assert(!session.Receive(Reply(HeraldMirrorKind.WatchGrant,watchB,actor:3,token:203),3.05f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.WatchGrant,watchB,actor:4,token:203),3.05f,Decode),
                "only new actual holder may be the reader");
            session.PruneWatches(_=>null); // visibility/range observer left
            Assert(!session.Receive(Reply(HeraldMirrorKind.Snapshot,watchB,actor:4,token:203,seq:1,content:draft),3.06f,Decode) &&
                !session.TryGetView(remote,handB,3.06f,out _,out _,out _),"outside 12m/hidden item has no cached private frame");
            session.Clear(false);
            Assert(!session.Ready && !session.TryPublish(4f,()=>draft),"disconnect withdraws every grant and private frame");
            session.SetRoute(route,2,4.1f);session.Pump(4.1f);
            var ready3=new HeraldMirrorFrame{ Kind=HeraldMirrorKind.Ready,Route=route,Challenge=nonce,Token=100 };
            Assert(session.Receive(ready3,4.11f,Decode),"current rejoin ready");
            session.SetAuthor(local,hand,owned,4.12f);session.Pump(4.12f);
            var pendingAuthor=sent.Last();
            session.EndAuthor();
            Assert(!session.Receive(Reply(HeraldMirrorKind.ReaderGrant,pendingAuthor,token:300),4.13f,Decode) &&
                sent.Last().Kind==HeraldMirrorKind.End && sent.Last().Token==300 && sent.Last().Body.Length==0,
                "late abandoned author grant is promptly released without publishing");
            session.SetAuthor(local,hand,owned,4.14f);session.Pump(4.14f);
            var freshAuthor=sent.Last();int prior=sent.Count;
            Assert(!session.Receive(Reply(HeraldMirrorKind.ReaderGrant,pendingAuthor,token:300),4.15f,Decode) &&
                sent.Count==prior,"late old grant must not terminate fresh same-item intent");
            Assert(session.Receive(Reply(HeraldMirrorKind.ReaderGrant,freshAuthor,token:301),4.16f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Demand,freshAuthor,token:301,seq:1),4.17f,Decode) &&
                session.TryPublish(4.18f,()=>draft),"publish current disclosed page");
            Assert(!session.StopIfCaptureLost(true) && session.StopIfCaptureLost(false) &&
                sent.Last().Kind==HeraldMirrorKind.End && !session.HasPublishedFrame,
                "loss of cache before next 5Hz slot immediately retires author's last private page");
            session.BeginWatchScan();session.MarkWatch(remote,handA,4.2f);session.EndWatchScan();session.Pump(4.2f);
            var pendingWatch=sent.Last();session.RemoveWatch(remote);
            Assert(!session.Receive(Reply(HeraldMirrorKind.WatchGrant,pendingWatch,actor:3,token:302),4.21f,Decode) &&
                sent.Last().Kind==HeraldMirrorKind.Unwatch && sent.Last().Token==302 && sent.Last().Body.Length==0,
                "late abandoned watch grant immediately unwatches, never displays");
            session.BeginWatchScan();session.MarkWatch(remote,handA,4.22f);session.EndWatchScan();session.Pump(4.22f);
            var freshWatch=sent.Last();prior=sent.Count;
            Assert(!session.Receive(Reply(HeraldMirrorKind.WatchGrant,pendingWatch,actor:3,token:302),4.23f,Decode) &&
                sent.Count==prior,"fresh watch for same item is never killed by old grant");
            Assert(session.Receive(Reply(HeraldMirrorKind.WatchGrant,freshWatch,actor:3,token:303),4.24f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Snapshot,freshWatch,actor:3,token:303,seq:1,content:draft),4.25f,Decode),
                "fresh visible watcher gets view");
            Assert(!session.RevalidateWatch(remote,handB,4.26f) &&
                sent.Last().Kind==HeraldMirrorKind.Unwatch && !session.TryGetView(remote,handB,4.26f,out _,out _,out _),
                "direct callback revalidation retires the old exact watcher immediately");
            Assert(HeraldMirrorSession.IsEffectiveTexture(true,true,true,false,true,false) &&
                !HeraldMirrorSession.IsEffectiveTexture(true,false,true,false,true,false) &&
                !HeraldMirrorSession.IsEffectiveTexture(true,true,false,false,true,false) &&
                HeraldMirrorSession.IsEffectiveTexture(false,false,false,false,true,true) &&
                !HeraldMirrorSession.IsEffectiveTexture(false,false,false,true,true,true) &&
                !HeraldMirrorSession.IsEffectiveTexture(false,false,false,false,false,true),
                "only actual indexed owned RT or unobstructed exact material fallback can be shared");
            session.BeginWatchScan();session.MarkWatch(remote,handB,4.27f);session.EndWatchScan();session.Pump(4.27f);
            var teardownWatch=sent.Last();
            Assert(session.Receive(Reply(HeraldMirrorKind.WatchGrant,teardownWatch,actor:4,token:304),4.28f,Decode) &&
                session.Receive(Reply(HeraldMirrorKind.Snapshot,teardownWatch,actor:4,token:304,seq:1,content:draft),4.29f,Decode),
                "cached private watcher before teardown");
            session.ClearWithRouteWitness(true,()=>throw new InvalidOperationException("test route unavailable"));
            Assert(!session.Ready && !session.TryGetView(remote,handB,4.3f,out _,out _,out _),
                "throwing route witness always clears private cache/token");
            session.SetRoute(route,2,4.4f);session.Pump(4.4f);
            Assert(!session.Receive(ready3,4.41f,Decode),"same numeric route cannot reuse old Ready after teardown exception");
            bool called=false;
            session.ClearWithRouteWitness(false,()=>{ called=true; return true; });
            Assert(!called && !session.Ready,"session-ended cleanup never consults a departed route accessor");
            object oldComponent=new object(), newComponent=new object(), oldTexture=new object(), newTexture=new object();
            Assert(HeraldMirrorSession.MatchesRetiringMaterialLease(77,77,oldComponent,oldComponent,oldTexture,oldTexture,true) &&
                !HeraldMirrorSession.MatchesRetiringMaterialLease(77,77,oldComponent,newComponent,oldTexture,oldTexture,true) &&
                !HeraldMirrorSession.MatchesRetiringMaterialLease(77,77,oldComponent,oldComponent,oldTexture,newTexture,true) &&
                !HeraldMirrorSession.MatchesRetiringMaterialLease(77,78,oldComponent,oldComponent,oldTexture,oldTexture,true) &&
                !HeraldMirrorSession.MatchesRetiringMaterialLease(77,77,oldComponent,oldComponent,oldTexture,oldTexture,false),
                "destroyed component's retained reference retires only exact mirrored material on captured ID, never a replacement/public lease");
            Console.WriteLine("  [PASS] mirror exact Ready/grant/demand/token, 5Hz, stale frames and visibility reset");
        }

        private static int Main(string[] args)
        {
            try
            {
                string repoRoot = ResolveRepoRoot();
                string sailwindDir = ResolveSailwindDir(args, repoRoot);
                Console.WriteLine("[HeraldClientSmoke] repo=" + repoRoot);
                Console.WriteLine("[HeraldClientSmoke] sailwind=" + sailwindDir);

                if (args != null && args.Contains("--view-render-only"))
                {
                    HeraldViewRenderSmoke.Run();
                    return 0;
                }
                if (args != null && args.Contains("--public-page-only"))
                {
                    HeraldPublicPageSmoke.Run();
                    return 0;
                }

                RunStandaloneScrollTests(repoRoot);
                TestReleasedHeraldProjection();
                TestSharedGroundProjection();
                TestMirrorTransport();
                RunMiniJsonAndConfigTests();
                RunProtocolTests();
                RunEngineTests();
                RunModelAndLayoutTests();
                RunUnreadChannelTests();
                HeraldPublicPageSmoke.Run();
                HeraldViewRenderSmoke.Run();
                RunPageInteractionTests();
                RunCecilAndSymbolAudits(repoRoot, sailwindDir);
                RunSoloBridgeTest();
                RunBoundBridgeAppDomainTest(repoRoot);

                Console.WriteLine("[HeraldClientSmoke] ALL CLIENT CHECKS PASSED.");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("[HeraldClientSmoke] FAILED: " + e);
                return 1;
            }
        }

        private static uint Crc(string row)
        {
            uint crc = uint.MaxValue;
            foreach (byte value in Encoding.UTF8.GetBytes(row + "\n"))
            {
                crc ^= value;
                for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1u) != 0 ? 0xedb88320u : 0u);
            }
            return crc ^ uint.MaxValue;
        }

        private static void RunStandaloneScrollTests(string root)
        {
            Assert(HeraldScrollContent.IsOwnPrefab(HeraldScrollContent.Prefab, true) &&
                !HeraldScrollContent.IsOwnPrefab(HeraldScrollContent.SourcePrefab, true) &&
                !HeraldScrollContent.IsOwnPrefab(HeraldScrollContent.Prefab, false), "stable slot AND marker are necessary");

            Assert(!HeraldScrollContent.ClearRetainedMarkerAfterLoad(false, true) &&
                HeraldScrollContent.ClearRetainedMarkerAfterLoad(true, true) &&
                !HeraldScrollContent.ClearRetainedMarkerAfterLoad(true, false),
                "failed/skipped load retains marker; successful old save removes stale marker and actual saved dictionary preserves its marker");
            Assert(!HeraldScrollContent.ConfirmNewWorld(true, false, false, false) &&
                !HeraldScrollContent.ConfirmNewWorld(true, true, true, false) &&
                !HeraldScrollContent.ConfirmNewWorld(true, true, false, true) &&
                HeraldScrollContent.ConfirmNewWorld(true, true, false, false), "new world marker only clears after native Solo gameplay");
            foreach (string toast in new[] { HeraldScrollContent.ContentModeOffToast, HeraldScrollContent.ContentUnavailableToast,
                HeraldScrollContent.FullBeltToast, HeraldScrollContent.ReceivedToast })
            {
                string[] lines = toast.Split('\n');
                Assert(lines.Length <= 2 && lines.All(line => line.Length <= 40), "Herald toast fits the bounded notification stack");
            }
            Assert(HeraldScrollContent.ContentModeOffToast.Contains("unavailable") && HeraldScrollContent.ContentModeOffToast.Contains("World content mode is off") &&
                !HeraldScrollContent.ContentModeOffToast.Contains("manual"), "unsupported network mode explains why the standalone item is unavailable; no manual fallback");
            Assert(HeraldScrollContent.TryPlanLodRepair(0f, .69389840f, .16131360f, .07948480f,
                    0f, 0f, -.01126480f, out float lodSize) && lodSize == .69389840f,
                "zero-sized native closed-belt LOD uses the exact local mesh maximum axis");
            Assert(!HeraldScrollContent.TryPlanLodRepair(.6938985f, .7f, .2f, .1f, 0f, 0f, 0f, out _) &&
                !HeraldScrollContent.TryPlanLodRepair(0f, 0f, 0f, 0f, 0f, 0f, 0f, out _) &&
                !HeraldScrollContent.TryPlanLodRepair(0f, float.NaN, .2f, .1f, 0f, 0f, 0f, out _) &&
                !HeraldScrollContent.TryPlanLodRepair(0f, .7f, .2f, .1f, float.PositiveInfinity, 0f, 0f, out _),
                "valid LOD retained; invalid/empty mesh geometry rejected");
            Assert(HeraldScrollContent.NextChannelTab(0, true, false) == 1 &&
                HeraldScrollContent.NextChannelTab(1, true, false) == 2 &&
                HeraldScrollContent.NextChannelTab(2, true, false) == 0 &&
                HeraldScrollContent.NextChannelTab(0, true, true) == 2 &&
                HeraldScrollContent.NextChannelTab(2, true, true) == 1 &&
                HeraldScrollContent.NextChannelTab(0, false, true) == 1 &&
                HeraldScrollContent.NextChannelTab(1, false, false) == 0,
                "wheel cycles both directions and never selects an unavailable crew channel");
            Assert(HeraldScrollContent.HoldsRollLease(true, true, true, true, false) &&
                !HeraldScrollContent.HoldsRollLease(false, true, true, true, false) &&
                !HeraldScrollContent.HoldsRollLease(true, false, true, true, false) &&
                !HeraldScrollContent.HoldsRollLease(true, true, false, true, false) &&
                !HeraldScrollContent.HoldsRollLease(true, true, true, false, false) &&
                !HeraldScrollContent.HoldsRollLease(true, true, true, true, true),
                "rolled lease only applies to exact live item in exact hand; dropped/replaced/loading item loses lease");
            Assert(HeraldScrollContent.CanPreserveBeltPage(true, false, false) &&
                !HeraldScrollContent.CanPreserveBeltPage(false, false, false) &&
                !HeraldScrollContent.CanPreserveBeltPage(true, true, false) &&
                !HeraldScrollContent.CanPreserveBeltPage(true, false, true),
                "only the native belt retains the physical chat page, not pause/cargo/shop/other modal");
            bool notified = false, committed = true;
            HeraldScrollContent.NotifyAfterCommit(() => throw new InvalidOperationException("broken UI"), _ => notified = true);
            Assert(committed && notified, "throwing cosmetic notification cannot cause a committed grant to roll back");
            Assert(HeraldScrollContent.CanIssueSolo(true, false, false, true), "Solo allows first native belt grant");
            Assert(!HeraldScrollContent.CanIssueSolo(true, true, false, true) &&
                !HeraldScrollContent.CanIssueSolo(true, false, true, true) &&
                !HeraldScrollContent.CanIssueSolo(true, false, false, false) &&
                !HeraldScrollContent.CanIssueSolo(false, false, false, true), "no network mint, repeat, full or unready belt grant");
            Assert(Crc("herald-scroll:24640:24640:1") == HeraldScrollContent.PrefabFingerprint &&
                Crc("starter-belt:herald-scroll") == HeraldScrollContent.ConfigFingerprint,
                "catalog fingerprints must match wire rows");
            var catalog = File.ReadAllText(Path.Combine(root, "world-content.herald-scroll.json"));
            Assert(catalog.Contains(HeraldScrollContent.Guid) && catalog.Contains("418c2b69") && catalog.Contains("418e40f0") &&
                catalog.Contains("\"kind\": \"item\"") && catalog.Contains("\"boxPrefab\": 24640") && catalog.Contains("\"starterBelt\": true") && catalog.Contains("\"offers\": []"),
                "shipped catalog is single-item content");
            Console.WriteLine("[HeraldClientSmoke] Standalone scroll identity, admission, starter belt and catalog checks passed.");
        }
        private static string ResolveRepoRoot()
        {
            string explicitRepo = Environment.GetEnvironmentVariable("SAILWIND_HERALD_REPO");
            if (!string.IsNullOrEmpty(explicitRepo)) return Path.GetFullPath(explicitRepo);
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "SailwindHeraldChat.csproj")))
                    return dir;
                dir = Path.GetDirectoryName(dir);
            }
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        }

        private static string ResolveSailwindDir(string[] args, string repoRoot)
        {
            if (args != null && args.Length > 0 && Directory.Exists(args[0]))
                return args[0];
            string parent = Path.GetDirectoryName(repoRoot);
            if (!string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent, "Sailwind_Data", "Managed", "Assembly-CSharp.dll")))
                return parent;
            return @"D:\SteamLibrary\steamapps\common\Sailwind";
        }

        private static void Assert(bool cond, string message)
        {
            if (!cond)
                throw new Exception("Assertion failed: " + message);
        }

        private static void AssertThrows(Action action, string label)
        {
            bool threw = false;
            try { action(); }
            catch { threw = true; }
            Assert(threw, label + " should have thrown");
        }

        private static void RunMiniJsonAndConfigTests()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "herald_cfg_smoke_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string cfgPath = Path.Combine(tempDir, HeraldServerConfig.ConfigFileName);
                HeraldServerConfig created = HeraldServerConfig.LoadOrCreate(cfgPath);
                Assert(File.Exists(cfgPath), "LoadOrCreate did not create config file");
                Assert(created.ChatEnabled && created.NormalizedChatPolicy == HeraldServerConfig.ChatPolicyRelaxed, "Default config mismatch");
                Assert(created.NormalizedCrewMode == HeraldServerConfig.CrewModeAuto, "Default CrewMode should be auto");

                string customJson = "{\"chatEnabled\":false,\"chatPolicy\":\"STRICT_ITEMS\",\"chatShowSenderRegion\":false,\"chatHistorySize\":999,\"chatMaxLength\":12,\"chatRateLimitPer10s\":0,\"crewMode\":\"MULTI_CREW\",\"strictVerifyServerItems\":false,\"inkPrefabIndices\":[12,12,-1,15],\"totemPrefabIndices\":[88],\"note\":\"\\u041f\\u0440\\u0438\\u0432\\u0435\\u0442\"}";
                AtomicFile.WriteAllBytes(cfgPath, Encoding.UTF8.GetBytes(customJson), preserveBackup: false);
                HeraldServerConfig loaded = HeraldServerConfig.LoadOrCreate(cfgPath);
                Assert(!loaded.ChatEnabled, "Expected chatEnabled=false");
                Assert(loaded.NormalizedChatPolicy == HeraldServerConfig.ChatPolicyStrictItems, "Expected strict_items");
                Assert(!loaded.ChatShowSenderRegion, "Expected chatShowSenderRegion=false");
                Assert(loaded.ChatHistorySize == 200, "Expected clamped ChatHistorySize=200");
                Assert(loaded.ChatMaxLength == 40, "Expected clamped ChatMaxLength=40");
                Assert(loaded.ChatRateLimitPer10s == 1, "Expected clamped ChatRateLimitPer10s=1");
                Assert(loaded.NormalizedCrewMode == HeraldServerConfig.CrewModeMultiCrew, "Expected multi_crew");
                Assert(!loaded.StrictVerifyServerItems, "Expected strictVerifyServerItems=false");
                Assert(loaded.InkPrefabIndices.Length == 2 && loaded.InkPrefabIndices[0] == 12 && loaded.InkPrefabIndices[1] == 15, "Expected deduped non-negative InkPrefabIndices");
                Assert(loaded.TotemPrefabIndices.Length == 1 && loaded.TotemPrefabIndices[0] == 88, "Expected TotemPrefabIndices=[88]");

                Dictionary<string, object> parsed = MiniJson.ParseObject(customJson);
                Assert(MiniJson.GetString(parsed, "note", "") == "Привет", "Unicode \\uXXXX decode mismatch");
                AssertThrows(() => MiniJson.ParseObject("{\"a\":1}{trailing}"), "Trailing JSON garbage");
                Assert(double.IsNaN(MiniJson.GetDouble(new Dictionary<string, object> { { "x", double.PositiveInfinity } }, "x", double.NaN)),
                    "GetDouble must reject Infinity");
                Assert(HeraldChatEngine.SanitizeText("Hi \uD800 There \uDC00\uD83C\uDF0A!", 64) == "Hi There \uD83C\uDF0A!",
                    "SanitizeText must strip unpaired surrogates cleanly");

                string testBin = Path.Combine(tempDir, "atomic.dat");
                AtomicFile.WriteAllBytes(testBin, Encoding.UTF8.GetBytes("v1"), preserveBackup: true);
                AtomicFile.WriteAllBytes(testBin, Encoding.UTF8.GetBytes("v2"), preserveBackup: true);
                Assert(File.ReadAllText(testBin) == "v2", "Atomic overwrite primary mismatch");
                Assert(File.Exists(testBin + ".bak") && File.ReadAllText(testBin + ".bak") == "v1", "Atomic backup mismatch");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
            Console.WriteLine("  [PASS] MiniJson, AtomicFile & HeraldServerConfig");
        }

        private static void RunProtocolTests()
        {
            byte[] sendBytes = HeraldProtocol.EncodeChatSend(new ChatSendMsg
            {
                Channel = (byte)ChatChannel.Region,
                MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem,
                ClientNonce = 42u,
                Text = "Ветер крепчает у Аль-Анха \uD83C\uDF0A",
                InkItemId = 101u,
                TotemItemId = 202u,
            });
            ChatSendMsg decSend = HeraldProtocol.DecodeChatSend(sendBytes);
            Assert(decSend.Channel == (byte)ChatChannel.Region &&
                   decSend.MediumKind == (byte)ChatMediumKind.ScrollWithInkAndTotem &&
                   decSend.ClientNonce == 42u &&
                   decSend.InkItemId == 101u &&
                   decSend.TotemItemId == 202u &&
                   decSend.Text.Contains("Аль-Анха"),
                "ChatSend with ItemIds roundtrip mismatch");

            byte[] legacySendBytes = HeraldProtocol.EncodeChatSend(new ChatSendMsg
            {
                Channel = (byte)ChatChannel.Global,
                MediumKind = (byte)ChatMediumKind.Scroll,
                ClientNonce = 7u,
                Text = "Legacy format",
            });
            ChatSendMsg decLegacy = HeraldProtocol.DecodeChatSend(legacySendBytes);
            Assert(decLegacy.InkItemId == 0u && decLegacy.TotemItemId == 0u && decLegacy.Text == "Legacy format",
                "Legacy ChatSend (0 item IDs) roundtrip mismatch");

            byte[] malformedTrailing = new byte[legacySendBytes.Length + 3];
            Buffer.BlockCopy(legacySendBytes, 0, malformedTrailing, 0, legacySendBytes.Length);
            AssertThrows(() => HeraldProtocol.DecodeChatSend(malformedTrailing), "Unexpected 3 trailing bytes in ChatSend");

            var sampleEntry = new ChatEntryDto
            {
                MessageId = 77UL,
                ServerUtcMs = 1796745600000L,
                GameDay = 14,
                GameTimeOfDay = 18.5f,
                SenderNetId = 3u,
                SenderName = "Капитан",
                SenderRegion = (byte)ChatRegionKind.Emerald,
                Channel = (byte)ChatChannel.Global,
                MediumKind = (byte)ChatMediumKind.ScrollWithTotem,
                Text = "Full sail northeast!",
            };
            ChatDeliverMsg decDeliver = HeraldProtocol.DecodeChatDeliver(
                HeraldProtocol.EncodeChatDeliver(new ChatDeliverMsg { IsNotice = false, Entry = sampleEntry }));
            Assert(!decDeliver.IsNotice && decDeliver.Entry.MessageId == 77UL && decDeliver.Entry.SenderName == "Капитан",
                "ChatDeliver roundtrip mismatch");

            HistoryRequestMsg decReq = HeraldProtocol.DecodeHistoryRequest(
                HeraldProtocol.EncodeHistoryRequest(new HistoryRequestMsg
                {
                    LastKnownMessageId = 55UL,
                    HasViewerPos = true,
                    ViewerPos = new Pos3D(43000f, 2f, -40500f),
                }));
            Assert(decReq.LastKnownMessageId == 55UL && decReq.HasViewerPos && Math.Abs(decReq.ViewerPos.X - 43000f) < 0.01f,
                "HistoryRequest roundtrip mismatch");

            byte[] cueBytes = HeraldProtocol.EncodeSoundCue(HeraldSoundCueKind.ChartWrite);
            Assert(HeraldProtocol.TryDecodeSoundCue(cueBytes, out HeraldSoundCueKind cue) && cue == HeraldSoundCueKind.ChartWrite,
                "SoundCue roundtrip mismatch");
            Assert(!HeraldProtocol.TryDecodeSoundCue(new byte[] { 99, 1 }, out _), "Bad version SoundCue should fail");

            Guid relayId = Guid.NewGuid();
            PeerRelayMsg decRelay = HeraldProtocol.DecodePeerRelay(
                HeraldProtocol.EncodePeerRelay(new PeerRelayMsg
                {
                    EventId = relayId,
                    HasSenderPos = true,
                    SenderPos = new Pos3D(-44500f, 1f, -39000f),
                    Entry = sampleEntry,
                }));
            Assert(decRelay.EventId == relayId && decRelay.HasSenderPos && decRelay.Entry.Text == "Full sail northeast!",
                "PeerRelay roundtrip mismatch");

            // Large 60-entry history must auto-trim oldest entries so encoded bytes remain <= 16000 B.
            var hugeEntries = new ChatEntryDto[ChatHistoryMsg.MaxEntries];
            string longBody = new string('A', 350);
            for (int i = 0; i < hugeEntries.Length; i++)
            {
                hugeEntries[i] = new ChatEntryDto
                {
                    MessageId = (ulong)(i + 1),
                    ServerUtcMs = 1796745600000L + i,
                    GameDay = 1,
                    GameTimeOfDay = 12f,
                    SenderNetId = 2u,
                    SenderName = "Sailor",
                    SenderRegion = (byte)ChatRegionKind.OpenSea,
                    Channel = (byte)ChatChannel.Global,
                    MediumKind = (byte)ChatMediumKind.Scroll,
                    Text = longBody,
                };
            }
            byte[] trimmedHistBytes = HeraldProtocol.EncodeChatHistory(new ChatHistoryMsg
            {
                ChatEnabled = true,
                PolicyFlags = (byte)ChatPolicyFlags.ShowSenderRegion,
                LatestMessageId = 60UL,
                MaxMessageChars = 400,
                Entries = hugeEntries,
            });
            Assert(trimmedHistBytes.Length <= HeraldProtocol.MaxReliablePayloadBytes,
                "ChatHistory exceeded 16000 B budget: " + trimmedHistBytes.Length);
            ChatHistoryMsg decHist = HeraldProtocol.DecodeChatHistory(trimmedHistBytes);
            Assert(decHist.Entries.Length > 0 && decHist.Entries.Length < 60 &&
                   decHist.Entries[decHist.Entries.Length - 1].MessageId == 60UL,
                "ChatHistory trimming did not keep newest entries");

            // Fuzz / malformed checks
            AssertThrows(() => HeraldProtocol.DecodeChatSend(null), "Null payload");
            AssertThrows(() => HeraldProtocol.DecodeChatSend(new byte[2]), "Truncated payload");
            AssertThrows(() => HeraldProtocol.DecodeChatDeliver(new byte[50]), "Truncated deliver");
            AssertThrows(() => HeraldProtocol.DecodeChatHistory(new byte[] { 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 240, 0, 255, 255 }), "Oversized count");
            AssertThrows(() => HeraldProtocol.EncodeChatDeliver(new ChatDeliverMsg
            {
                Entry = new ChatEntryDto
                {
                    GameDay = 0,
                    GameTimeOfDay = float.NaN,
                    Text = "bad",
                }
            }), "NaN GameTimeOfDay");

            Console.WriteLine("  [PASS] HeraldProtocol roundtrips, 16KB cap & fuzz guards");
        }

        private static void RunEngineTests()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "herald_engine_smoke_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var cfg = new HeraldServerConfig
                {
                    ChatEnabled = true,
                    ChatPolicy = HeraldServerConfig.ChatPolicyStrictItems,
                    ChatShowSenderRegion = true,
                    ChatRateLimitPer10s = 2,
                    ChatHistorySize = 10,
                    CrewMode = HeraldServerConfig.CrewModeMultiCrew,
                };
                var engine = new HeraldChatEngine(cfg, tempDir);
                Guid alice = Guid.NewGuid();
                Guid bob = Guid.NewGuid();
                Guid crewA = Guid.NewGuid();
                Guid crewB = Guid.NewGuid();
                long t0 = 1700000000000L;

                // Strict mode rejects missing ink
                bool okNoInk = engine.TrySubmitPlayerMessage(
                    alice, 2u, "Alice", crewA, new Pos3D(-44500f, 0f, -39000f),
                    3, 12f, new ChatSendMsg { Channel = (byte)ChatChannel.Global, MediumKind = (byte)ChatMediumKind.Scroll, Text = "Hello" },
                    t0, out _, out _, out string rejInk);
                Assert(!okNoInk && rejInk.Contains("Ink Set"), "Strict mode should require Ink Set");

                // Strict mode without Totem downgrades Global -> Region
                bool okReg = engine.TrySubmitPlayerMessage(
                    alice, 2u, "Alice", crewA, new Pos3D(-44500f, 0f, -39000f),
                    3, 12f, new ChatSendMsg { Channel = (byte)ChatChannel.Global, MediumKind = (byte)ChatMediumKind.ScrollWithInk, Text = "Port AlAnkh" },
                    t0 + 100, out ChatEntryDto eReg, out _, out _);
                Assert(okReg && eReg.Channel == (byte)ChatChannel.Region && eReg.SenderRegion == (byte)ChatRegionKind.AlAnkh,
                    "Strict mode without totem must force Region in AlAnkh");

                // Crew channel stays private to crewA
                bool okCrew = engine.TrySubmitPlayerMessage(
                    alice, 2u, "Alice", crewA, new Pos3D(-44500f, 0f, -39000f),
                    3, 12f, new ChatSendMsg { Channel = (byte)ChatChannel.Crew, MediumKind = (byte)ChatMediumKind.ScrollWithInk, Text = "Secret tack" },
                    t0 + 200, out ChatEntryDto eCrew, out Guid scopedCrew, out _);
                Assert(okCrew && eCrew.Channel == (byte)ChatChannel.Crew && scopedCrew == crewA, "Crew send failed");
                int privateCount = engine.EntryCount;
                bool noCrew = engine.TrySubmitPlayerMessage(
                    bob, 3u, "Bob", Guid.Empty, new Pos3D(0f, 0f, 0f),
                    3, 12f, new ChatSendMsg { Channel = (byte)ChatChannel.Crew, MediumKind = (byte)ChatMediumKind.ScrollWithInk, Text = "Stay private" },
                    t0 + 300, out ChatEntryDto rejectedCrew, out Guid rejectedScope, out string crewNotice);
                Assert(!noCrew && rejectedCrew.MessageId == 0UL && rejectedScope == Guid.Empty &&
                    engine.EntryCount == privateCount && !string.IsNullOrEmpty(crewNotice),
                    "Unavailable crew send must not create data for any audience");

                // Rate limit kicks in on 3rd within 10s
                bool okRate = engine.TrySubmitPlayerMessage(
                    alice, 2u, "Alice", crewA, new Pos3D(-44500f, 0f, -39000f),
                    3, 12f, new ChatSendMsg { Channel = (byte)ChatChannel.Global, MediumKind = (byte)ChatMediumKind.ScrollWithInkAndTotem, Text = "Spam" },
                    t0 + 300, out _, out _, out string rejRate);
                Assert(!okRate && rejRate.Contains("Wait"), "Rate limit should reject 3rd message within 10s");

                // After window passes, Bob at Emerald cannot see Alice's AlAnkh region message or crewA message
                ChatHistoryMsg bobHist = engine.BuildHistoryForViewer(crewB, new Pos3D(43000f, 0f, -40500f));
                Assert(bobHist.Entries.Length == 0, "Bob in Emerald/crewB should see neither AlAnkh Region nor crewA messages");
                ChatHistoryMsg crewAHist = engine.BuildHistoryForViewer(crewA, new Pos3D(-44000f, 0f, -39000f));
                Assert(crewAHist.Entries.Length == 2, "CrewA in AlAnkh should see both messages");

                // OpenSea 25 km radius visibility
                Assert(HeraldChatEngine.IsRegionMessageVisibleTo(new Pos3D(0f, 0f, 0f), true, ChatRegionKind.OpenSea, new Pos3D(24000f, 0f, 0f)),
                    "Within 25km at open sea should be visible");
                Assert(!HeraldChatEngine.IsRegionMessageVisibleTo(new Pos3D(0f, 0f, 0f), true, ChatRegionKind.OpenSea, new Pos3D(26000f, 0f, 0f)),
                    "Beyond 25km at open sea should be hidden");

                // Backup recovery on corrupt primary JSONL
                string primaryPath = Path.Combine(tempDir, "chat_history.jsonl");
                Assert(File.Exists(primaryPath) && File.Exists(primaryPath + ".bak"), "Primary and .bak JSONL files must exist");
                File.WriteAllText(primaryPath, "{not valid json}\n");
                var recovered = new HeraldChatEngine(cfg, tempDir);
                Assert(recovered.EntryCount >= 1, "Backup .jsonl.bak recovery should restore entries when primary is corrupt");

                recovered.ClearHistory();
                Assert(recovered.EntryCount == 0 && !File.Exists(primaryPath + ".bak"), "ClearHistory should clear entries and .bak");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
            Console.WriteLine("  [PASS] HeraldChatEngine policies, regions, crew scoping & persistence");
        }

        private static void RunModelAndLayoutTests()
        {
            var m = new HeraldChatModel();
            m.BeginCompose();
            m.Paste("Привет 🌍 мира\tстрока", 60);
            Assert(m.DraftText == "Привет 🌍 мира строка", "Surrogate/Cyrillic paste mismatch: " + m.DraftText);
            m.Backspace();
            m.AppendChar('а');
            Assert(m.DraftText.EndsWith("строка"), "Backspace/append mismatch");

            var wrapped = new List<string>();
            HeraldChatModel.WrapInto("Короткое слово и длинныйморскойпутьвтумане 🌍🌍🌍", 14, wrapped);
            Assert(wrapped.Count >= 3, "WrapInto should wrap multi-line Cyrillic + emojis cleanly");
            for (int i = 0; i < wrapped.Count; i++)
            {
                string line = wrapped[i];
                for (int j = 0; j < line.Length; j++)
                {
                    if (char.IsHighSurrogate(line[j]))
                        Assert(j + 1 < line.Length && char.IsLowSurrogate(line[j + 1]), "Split high surrogate in WrapInto");
                    if (char.IsLowSurrogate(line[j]))
                        Assert(j > 0 && char.IsHighSurrogate(line[j - 1]), "Split low surrogate in WrapInto");
                }
            }

            // PeerRelay dedupe + collision-free message IDs across concurrent peers + composer unpaired surrogate guard
            Guid g1 = Guid.NewGuid();
            Assert(m.TryAcceptPeerRelayEvent(g1) && !m.TryAcceptPeerRelayEvent(g1), "PeerRelay EventId dedupe failed");
            ulong idPeerA = m.AllocatePeerMeshMessageId(2u, 1796745600000L);
            ulong idPeerB = m.AllocatePeerMeshMessageId(3u, 1796745600000L);
            Assert(idPeerA != idPeerB, "Concurrent peer mesh IDs collided");

            m.MergePeerMeshHistory(new[]
            {
                new ChatEntryDto { MessageId = idPeerB, SenderNetId = 3u, SenderName = "Peer3", Text = "B", GameDay = 1, GameTimeOfDay = 10f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = idPeerA, SenderNetId = 2u, SenderName = "Peer2", Text = "A", GameDay = 1, GameTimeOfDay = 10f, Channel = (byte)ChatChannel.Global },
            }, currentlyReadingHerald: false);
            Assert(m.EntryCount == 2 && m.UnreadCount == 0, "First peer mesh merge should mark initial entries read");

            var meshUnread = new HeraldChatModel();
            ulong meshA = meshUnread.AllocatePeerMeshMessageId(2u, 1796745600000L);
            meshUnread.MergePeerMeshHistory(new[]
            {
                new ChatEntryDto { MessageId = meshA, SenderNetId = 2u, SenderName = "Peer2", Text = "Initial", GameDay = 1, GameTimeOfDay = 10f, Channel = (byte)ChatChannel.Global },
            }, currentlyReadingHerald: false);
            ulong meshB = meshUnread.AllocatePeerMeshMessageId(3u, 1796745605000L);
            meshUnread.MergePeerMeshHistory(new[]
            {
                new ChatEntryDto { MessageId = meshB, SenderNetId = 3u, SenderName = "Peer3", Text = "LaterFromSecondPeer", GameDay = 1, GameTimeOfDay = 10.5f, Channel = (byte)ChatChannel.Global },
            }, currentlyReadingHerald: false);
            Assert(meshUnread.EntryCount == 2 && meshUnread.UnreadCount == 1,
                "Second PeerMesh merge with newer entries while not reading Herald must raise UnreadCount");

            // Slow-clock remote entry with slightly lower timestamp than LatestMessageId still raises UnreadCount, and MessageId==0 is rejected
            Assert(m.ApplyIncoming(false, new ChatEntryDto { MessageId = 0UL, SenderNetId = 4u, SenderName = "Bad", Text = "ZeroId", GameDay = 1, GameTimeOfDay = 10f }, 2u, false, 1f) == HeraldChatModel.IncomingOutcome.None,
                "Non-notice MessageId==0 must be ignored");
            ulong laggingId = idPeerA - (1UL << 16);
            Assert(m.ApplyIncoming(false, new ChatEntryDto { MessageId = laggingId, SenderNetId = 4u, SenderName = "SlowPeer", Text = "Lag", GameDay = 1, GameTimeOfDay = 10f }, 2u, false, 1f) == HeraldChatModel.IncomingOutcome.NewRemoteMessage,
                "Slow-clock remote PeerMesh entry must still be accepted");
            Assert(m.UnreadCount == 1, "Slow-clock remote PeerMesh entry must increment UnreadCount");
            m.MergePeerMeshHistory(new[]
            {
                new ChatEntryDto { MessageId = idPeerA, SenderNetId = 2u, SenderName = "PeerA", Text = "Hello", GameDay = 1, GameTimeOfDay = 10f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = idPeerB + 100UL, SenderNetId = 3u, SenderName = "PeerB", Text = "AfterLag", GameDay = 1, GameTimeOfDay = 11f, Channel = (byte)ChatChannel.Global },
            }, currentlyReadingHerald: false);
            Assert(m.UnreadCount == 2,
                "MergePeerMeshHistory must preserve existing slow-clock lagging unread entry while adding newly merged unread entry");
            ulong nextLocal = m.AllocatePeerMeshMessageId(2u, 1796745600000L);
            Assert(nextLocal > idPeerB, "AllocatePeerMeshMessageId must always order above LatestMessageId");

            // Composer must refuse lone high surrogate when at exact char cap boundary, and strip dangling high surrogate on submit
            m.CancelCompose();
            m.BeginCompose();
            m.Paste(new string('x', 39), 40);
            m.AppendChar('\uD83C', 40);
            Assert(m.TakeSubmitDraft(out string cleanDraft) && cleanDraft.Length == 39,
                "TakeSubmitDraft must not keep dangling high surrogate at cap");
            m.BeginCompose();
            m.AppendChar('A');
            m.AppendChar('\uD83C');
            Assert(m.TakeSubmitDraft(out string cleanPartial) && cleanPartial == "A",
                "TakeSubmitDraft must strip lone trailing high surrogate before wire encode");

            // Shift+Tab crew-only view filter (FilterCrewOnly) filtering, header prefix, empty prompt, and auto-clear on !AllowCrewChannel
            var crewFilterModel = new HeraldChatModel();
            ChatEntryDto[] multiCrewAndGlobal =
            {
                new ChatEntryDto { MessageId = 10UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine", GameDay = 1, GameTimeOfDay = 10f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 11UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine2", GameDay = 1, GameTimeOfDay = 10.2f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 12UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine3", GameDay = 1, GameTimeOfDay = 10.4f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 13UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine4", GameDay = 1, GameTimeOfDay = 10.6f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 20UL, SenderNetId = 3u, SenderName = "CrewMate", Text = "CrewLineOnly", GameDay = 1, GameTimeOfDay = 11f, Channel = (byte)ChatChannel.Crew },
                new ChatEntryDto { MessageId = 21UL, SenderNetId = 3u, SenderName = "CrewMate", Text = "CrewLine2", GameDay = 1, GameTimeOfDay = 11.2f, Channel = (byte)ChatChannel.Crew },
                new ChatEntryDto { MessageId = 22UL, SenderNetId = 3u, SenderName = "CrewMate", Text = "CrewLine3", GameDay = 1, GameTimeOfDay = 11.4f, Channel = (byte)ChatChannel.Crew },
            };
            crewFilterModel.ApplyHistory(
                chatEnabled: true,
                policyFlags: (byte)(ChatPolicyFlags.ShowSenderRegion | ChatPolicyFlags.AllowCrewChannel),
                latestMessageId: 22UL,
                maxMessageChars: 240,
                entries: multiCrewAndGlobal,
                currentlyReadingHerald: true);
            Assert(crewFilterModel.ToggleViewFilter() && crewFilterModel.FilterCrewOnly, "ToggleViewFilter should enable FilterCrewOnly when AllowCrewChannel");
            Assert(crewFilterModel.ScrollPages(1, 40, 2) && crewFilterModel.PageOffset > 0, "Expected scrolled PageOffset > 0 while filtering Crew");
            HeraldChatModel.FormattedHeraldPage filteredPage = crewFilterModel.FormatPage(40, 2, 1f, hasInk: true, hasTotem: true);
            Assert(filteredPage.HeaderRight.StartsWith("[Crew] Pg ") &&
                   filteredPage.BodyText.Contains("CrewLine") &&
                   !filteredPage.BodyText.Contains("GlobalLine"),
                "FilterCrewOnly page formatting mismatch");

            ChatEntryDto[] globalOnlyEntries =
            {
                new ChatEntryDto { MessageId = 10UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine", GameDay = 1, GameTimeOfDay = 10f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 11UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine2", GameDay = 1, GameTimeOfDay = 10.2f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 12UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine3", GameDay = 1, GameTimeOfDay = 10.4f, Channel = (byte)ChatChannel.Global },
                new ChatEntryDto { MessageId = 13UL, SenderNetId = 2u, SenderName = "GlobalSailor", Text = "GlobalLine4", GameDay = 1, GameTimeOfDay = 10.6f, Channel = (byte)ChatChannel.Global },
            };
            crewFilterModel.ApplyHistory(
                chatEnabled: true,
                policyFlags: (byte)ChatPolicyFlags.ShowSenderRegion,
                latestMessageId: 22UL,
                maxMessageChars: 240,
                entries: globalOnlyEntries,
                currentlyReadingHerald: true);
            Assert(!crewFilterModel.FilterCrewOnly && crewFilterModel.PageOffset == 0 && !crewFilterModel.ToggleViewFilter(),
                "FilterCrewOnly and its PageOffset must auto-clear and refuse toggling when AllowCrewChannel is false");

            Assert(crewFilterModel.ScrollPages(1, 40, 2) && crewFilterModel.PageOffset > 0,
                "Expected Global scrolling while AllowCrewChannel is false");
            int savedGlobalOffset = crewFilterModel.PageOffset;
            Assert(!crewFilterModel.ToggleViewFilter() && crewFilterModel.PageOffset == savedGlobalOffset,
                "ToggleViewFilter no-op when already unfiltered must preserve PageOffset");
            crewFilterModel.ApplyHistory(
                chatEnabled: true,
                policyFlags: (byte)ChatPolicyFlags.ShowSenderRegion,
                latestMessageId: 22UL,
                maxMessageChars: 240,
                entries: globalOnlyEntries,
                currentlyReadingHerald: true);
            Assert(crewFilterModel.PageOffset == savedGlobalOffset,
                "ApplyHistory when already unfiltered and !AllowCrewChannel must preserve PageOffset");

            crewFilterModel.ApplyHistory(
                chatEnabled: true,
                policyFlags: (byte)(ChatPolicyFlags.ShowSenderRegion | ChatPolicyFlags.AllowCrewChannel),
                latestMessageId: 22UL,
                maxMessageChars: 240,
                entries: multiCrewAndGlobal,
                currentlyReadingHerald: true);
            crewFilterModel.ConfigureLocalFallback(true, ChatPolicyFlags.ShowSenderRegion | ChatPolicyFlags.AllowCrewChannel);
            Assert(crewFilterModel.ToggleViewFilter() && crewFilterModel.ScrollPages(1, 40, 2) && crewFilterModel.PageOffset > 0,
                "Expected scrolled PageOffset before ConfigureLocalFallback revokes AllowCrewChannel");
            crewFilterModel.ConfigureLocalFallback(true, ChatPolicyFlags.ShowSenderRegion);
            Assert(!crewFilterModel.FilterCrewOnly && crewFilterModel.PageOffset == 0,
                "ConfigureLocalFallback revoking AllowCrewChannel must clear FilterCrewOnly and PageOffset");

            // 6 axis orientations in HeraldScrollLayoutMath
            var faces = new[]
            {
                new HeraldScrollLayoutMath.Vec3(0, 0, -1),
                new HeraldScrollLayoutMath.Vec3(0, 0, 1),
                new HeraldScrollLayoutMath.Vec3(0, 1, 0),
                new HeraldScrollLayoutMath.Vec3(0, -1, 0),
                new HeraldScrollLayoutMath.Vec3(1, 0, 0),
                new HeraldScrollLayoutMath.Vec3(-1, 0, 0),
            };
            for (int f = 0; f < faces.Length; f++)
            {
                HeraldScrollLayoutMath.Vec3 viewer = faces[f];
                HeraldScrollLayoutMath.Vec3 bSize = new HeraldScrollLayoutMath.Vec3(
                    Math.Abs(viewer.X) > 0.5f ? 0.01f : 0.35f,
                    Math.Abs(viewer.Y) > 0.5f ? 0.01f : 0.45f,
                    Math.Abs(viewer.Z) > 0.5f ? 0.01f : 0.35f);
                HeraldScrollLayoutMath.PageBasis basis = HeraldScrollLayoutMath.ComputePageBasis(
                    new HeraldScrollLayoutMath.Vec3(0, 0, 0), bSize,
                    new HeraldScrollLayoutMath.Vec3(0, 0, 0), new HeraldScrollLayoutMath.Vec3(0, 0, 0),
                    hasArrows: false, viewerLocal: viewer);
                Assert(HeraldScrollLayoutMath.Vec3.Dot(basis.FrontNormal, viewer) > 0.9f, "FrontNormal did not face viewer #" + f);
                Assert(Math.Abs(HeraldScrollLayoutMath.Vec3.Dot(basis.Right, basis.Up)) < 1e-4f, "Basis not orthogonal #" + f);
            }

            Console.WriteLine("  [PASS] HeraldChatModel, UTF-16 safety, PeerMesh & 3D LayoutMath");
        }

        private static void RunUnreadChannelTests()
        {
            var model = new HeraldChatModel();
            var world = new ChatEntryDto { MessageId = 11UL, Channel = (byte)ChatChannel.Global, SenderNetId = 2u, Text = "world" };
            var crew = new ChatEntryDto { MessageId = 12UL, Channel = (byte)ChatChannel.Crew, SenderNetId = 2u, Text = "crew" };
            var alert = new ChatEntryDto { MessageId = 13UL, Channel = (byte)ChatChannel.System, SenderNetId = 2u, Text = "system" };
            model.ApplyIncoming(false, world, 1, false, 1f);
            model.ApplyIncoming(false, crew, 1, false, 1f);
            model.ApplyIncoming(false, alert, 1, false, 1f);
            Assert(model.CountUnread(ChatChannel.Global) == 2 && model.CountUnread(ChatChannel.Crew) == 1,
                "World includes system alerts, independently from crew");
            model.MarkChannelRead(ChatChannel.Global);
            Assert(model.UnreadCount == 1 && model.CountUnread(ChatChannel.Crew) == 1,
                "Reading world must not clear off-tab crew messages");

            var mesh = new HeraldChatModel();
            mesh.MergePeerMeshHistory(Array.Empty<ChatEntryDto>(), false);
            mesh.ApplyIncoming(false, world, 1, false, 1f);
            mesh.MarkChannelRead(ChatChannel.Global);
            mesh.MergePeerMeshHistory(new[] { world, crew }, false);
            Assert(mesh.CountUnread(ChatChannel.Global) == 0 && mesh.CountUnread(ChatChannel.Crew) == 1,
                "History merge must not resurrect read-channel entries");
        }

        private static void RunPageInteractionTests()
        {
            Assert(HeraldPageInteraction.TryPageUv(-0.25f, 0.25f, -0.5f, -0.5f, 1f, 1f,
                1f, 1f, 0f, 0f, out float u, out float v) && u == 0.25f && v == 0.75f,
                "Page hit should keep native bottom-left UV orientation");
            Assert(HeraldPageInteraction.TryPageUv(-0.25f, 0.25f, -0.5f, -0.5f, 1f, 1f,
                -1f, 1f, 1f, 0f, out u, out v) && u == 0.75f && v == 0.75f,
                "Hit mapping should honor a flipped texture axis");
            Assert(!HeraldPageInteraction.TryPageUv(0.6f, 0f, -0.5f, -0.5f, 1f, 1f,
                1f, 1f, 0f, 0f, out _, out _) &&
                !HeraldPageInteraction.TryPageUv(float.NaN, 0f, -0.5f, -0.5f, 1f, 1f,
                1f, 1f, 0f, 0f, out _, out _),
                "Outside-paper or non-finite hits must never select a tab");

            var ime = new HeraldImeGuard();
            ime.Observe(30, composing: true, submitHeld: true);
            Assert(ime.BlocksSubmit(30) && ime.IsCompositionBoundary(30), "IME owns the candidate Enter");
            ime.Observe(31, composing: false, submitHeld: true);
            Assert(ime.BlocksSubmit(31), "Composition may clear before its commit key is delivered");
            ime.Observe(34, composing: false, submitHeld: true);
            Assert(ime.BlocksSubmit(34) && !ime.IsCompositionBoundary(34), "A held Enter must not send after the commit");
            ime.Observe(35, composing: false, submitHeld: false);
            ime.Observe(36, composing: false, submitHeld: true);
            Assert(!ime.BlocksSubmit(36), "A new Enter after IME commit and key release is a real send");

            string draft = "\u0416\u4E2D\u6587e\u0301\uD83C\uDF0A";
            string edited = HeraldPageInteraction.DeleteTextElement(draft, draft.Length, draft.Length,
                forward: false, out int caret);
            Assert(edited == "\u0416\u4E2D\u6587e\u0301" && caret == edited.Length,
                "Backspace should remove a complete surrogate pair without changing Cyrillic or CJK");
            edited = HeraldPageInteraction.DeleteTextElement(edited, caret, caret, forward: false, out caret);
            Assert(edited == "\u0416\u4E2D\u6587" && caret == 3, "Backspace should remove the combining mark with its base");
            edited = HeraldPageInteraction.DeleteTextElement(draft, 1, 2, forward: false, out caret);
            Assert(edited == "\u0416\u6587e\u0301\uD83C\uDF0A" && caret == 1, "Only the selected CJK character is removed");
            Console.WriteLine("  [PASS] Native page UV mapping, IME submit gate and Unicode editing");
        }

        private static bool Calls(TypeDefinition type, string declaringType, string methodName)
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody) continue;
                foreach (var instruction in method.Body.Instructions)
                    if (instruction.Operand is MethodReference called &&
                        called.DeclaringType.FullName == declaringType && called.Name == methodName)
                        return true;
            }
            return false;
        }

        private static void RunCecilAndSymbolAudits(string repoRoot, string sailwindDir)
        {
            string modDll = Environment.GetEnvironmentVariable("SAILWIND_HERALD_CLIENT_DLL");
            if (string.IsNullOrEmpty(modDll)) modDll = Path.Combine(repoRoot, "bin", "Release", "SailwindHeraldChat.dll");
            Assert(File.Exists(modDll), "Built client DLL not found: " + modDll);

            string managedDir = Path.Combine(sailwindDir, "Sailwind_Data", "Managed");
            string bepCoreDir = Path.Combine(sailwindDir, "BepInEx", "core");
            string coopDll = Environment.GetEnvironmentVariable("SAILWINDCOOP_DLL");
            if (string.IsNullOrEmpty(coopDll))
                coopDll = Path.Combine(sailwindDir, "BepInEx", "plugins", "SailwindCoop", "SailwindCoop.dll");

            using (var resolver = new DefaultAssemblyResolver())
            {
                resolver.AddSearchDirectory(managedDir);
                resolver.AddSearchDirectory(bepCoreDir);
                resolver.AddSearchDirectory(Path.GetDirectoryName(modDll));

                using (var modAsm = AssemblyDefinition.ReadAssembly(modDll, new ReaderParameters { AssemblyResolver = resolver }))
                {
                    foreach (AssemblyNameReference r in modAsm.MainModule.AssemblyReferences)
                    {
                        Assert(!r.Name.Equals("SailwindCoop", StringComparison.OrdinalIgnoreCase),
                            "Zero-dep violation: SailwindHeraldChat references SailwindCoop!");
                    }

                    var nativePage = FindType(modAsm, "SailwindHeraldChat.Client.HeraldNativePage");
                    var view = FindType(modAsm, "SailwindHeraldChat.Client.HeraldParchmentUi");
                    Assert(nativePage != null &&
                        Calls(nativePage, "UnityEngine.Renderer", "GetPropertyBlock") &&
                        Calls(nativePage, "UnityEngine.Renderer", "SetPropertyBlock") &&
                        Calls(nativePage, "UnityEngine.MaterialPropertyBlock", "SetTexture"),
                        "Herald must override the texture on the native renderer without taking over its material");
                    Assert(Calls(nativePage, "UnityEngine.Material", "set_mainTexture"),
                        "Native page must retain the compatibility fallback for unsupported shaders");
                    var quad = nativePage.Methods.SingleOrDefault(x => x.Name == "TryGetPageQuad");
                    Assert(quad != null && !quad.Body.Instructions.Any(x =>
                        x.Operand is MethodReference called && called.Name == "EnsureBoundVisuals"),
                        "Pointer and IME geometry lookup must not mutate the native renderer");

                    var controller = FindType(modAsm, "SailwindHeraldChat.Client.HeraldChatController");
                    var toggle = controller?.Methods.SingleOrDefault(x => x.Name == "TryHandleScrollAltActivate");
                    Assert(toggle != null && toggle.Body.Instructions.Any(x =>
                        x.OpCode.Code == Mono.Cecil.Cil.Code.Ldfld && x.Operand is FieldReference field &&
                        field.Name == "_rmbConsumedFrame") && toggle.Body.Instructions.Any(x =>
                        x.OpCode.Code == Mono.Cecil.Cil.Code.Ldfld && x.Operand is FieldReference field &&
                        field.Name == "_rmbConsumedScrollId"),
                        "The native toggle must consume duplicate RMB input in the same frame");
                    var terminalClose = controller.Methods.Single(m => m.Name == "CloseNativePage");
                    var roll = terminalClose.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "BeginRolledHeld");
                    var restoreClose = terminalClose.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "Restore");
                    Assert(roll.Offset > restoreClose.Offset && terminalClose.Body.ExceptionHandlers.Any(h =>
                        h.HandlerType == Mono.Cecil.Cil.ExceptionHandlerType.Finally && h.HandlerStart.Offset <= roll.Offset &&
                        (h.HandlerEnd == null || roll.Offset < h.HandlerEnd.Offset)) &&
                        CallsHerald(controller, "CloseNativePage", "ShouldRollTerminalHeldReader") &&
                        CallsHerald(controller, "TryHandleScrollAltActivate", "CloseNativePage") &&
                        !CallsHerald(controller, "TryHandleScrollAltActivate", "BeginRolledHeld"),
                        "every terminal release rolls after native restore even on cleanup failure; RMB cannot publish twice");
                    var tickNative = controller.Methods.Single(m => m.Name == "TickNativePage");
                    Assert(tickNative.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "TryHandleScrollAltActivate") &&
                        tickNative.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "GetMouseButtonDown" && i.Previous.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4_1),
                        "desktop RMB reaches the same toggle during compose and cursor input capture");
                    Assert(CallsHerald(controller, "TickNativePage", "CloseNativePage") &&
                        CallsHerald(controller, "OnScrollPickup", "BeginRolledHeld") &&
                        CallsHerald(controller, "SuspendNativePage", "CanKeepSuspendedHeldVisual") &&
                        CallsHerald(controller, "SuspendNativePage", "CloseNativePage") &&
                        CallsHerald(controller, "CloseNativePage", "RestoreObserverAfterReader") &&
                        CallsHerald(controller, "SuspendNativePage", "RestoreObserverAfterReader"),
                        "Esc, failed pickup, unsafe suspension and shared desk reader handoff enter the same safe lifecycle");
                    Assert(CallsHerald(nativePage,"Bind","ObserveSharedDeskOpen") &&
                        CallsHerald(FindTypeBySimpleName(modAsm, "HeraldScrollCoopProjection"),"AfterNativeScroll","ObserveSharedDeskOpen") &&
                        CallsHerald(controller,"CloseNativePage","ProjectAcceptedGroundPresentation") &&
                        CallsHerald(controller,"SuspendNativePage","ProjectAcceptedGroundPresentation"),
                        "failed/late-bound shared desk restores exact accepted physical bit including CompleteScrollLoad");
                    var open = controller.Methods.Single(m => m.Name == "TryOpenNativePage");
                    var sharedFlag = open.Body.Instructions.First(i => i.Operand is FieldReference f &&
                        f.Name == "_deskShared" && i.OpCode.Code == Mono.Cecil.Cil.Code.Stfld);
                    var present = open.Body.Instructions.First(i => i.Operand is MethodReference c && c.Name == "TryPresentNativePage");
                    Assert(sharedFlag.Offset < present.Offset, "remember the intended shared desk before a renderer bind can fail");
                    Assert(CallsHerald(controller,"EnsureSuspendedHeldVisual","TickVisuals") &&
                        CallsHerald(controller,"EnsureSuspendedHeldVisual","get_PageTexture") &&
                        CallsHerald(controller,"EnsureSuspendedHeldVisual","HasLiveTexture") &&
                        CallsHerald(controller,"EnsureSuspendedHeldVisual","CloseNativePage") &&
                        CallsHerald(controller,"TickNativePage","EnsureSuspendedHeldVisual") &&
                        CallsHerald(controller,"LateTick","EnsureSuspendedHeldVisual") &&
                        CallsHerald(nativePage,"EnsureBoundVisuals","IsCreated"),
                        "lost GPU render backing is recovered without focus on suspended belt/held pages, or closes safely");
                    var tickPointer = controller.Methods.Single(m => m.Name == "TickPointerMode");
                    Assert(tickPointer.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "GetMouseButtonDown" && i.Previous.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4_2) &&
                        tickPointer.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "AcquirePointerMode") &&
                        tickPointer.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ReleasePointerMode") &&
                        tickPointer.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsHistoryArea"),
                        "MMB uses existing cursor/look ownership; pointer history retains the page UV hit test");
                    var routeWheel = controller.Methods.Single(m => m.Name == "RouteWheel");
                    Assert(routeWheel.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "CycleVisibleChannel") &&
                        routeWheel.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ScrollPage"), "wheel routes channel cycle or history by context");
                    var composerType = FindTypeBySimpleName(modAsm, "HeraldInputField");
                    var uiType = FindTypeBySimpleName(modAsm, "HeraldParchmentUi");
                    Assert(!composerType.Events.Any(e => e.Name == "TabPressed") && !uiType.Events.Any(e => e.Name == "TabCycleRequested") &&
                        !tickNative.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "GetKeyDown" &&
                            i.Previous.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4 && (int)i.Previous.Operand == 9),
                        "Tab does not cycle channels even during composition");
                    var beltHooks = FindTypeBySimpleName(modAsm, "HeraldHarmonyPatches");
                    var beltVisual = controller.Methods.Single(m => m.Name == "CanPreserveForNativeBelt");
                    Assert(!beltVisual.Body.Instructions.Any(i => i.Operand is FieldReference field &&
                        field.DeclaringType.Name == "StartMenu" && field.Name == "menuEnabled") &&
                        beltVisual.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsNativeBeltOpen") &&
                        beltVisual.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "get_timeScale") &&
                        beltVisual.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsExternalCoopUiBlockingContinue"),
                        "live 1.0.6 belt: stale title flag must not discard the chat renderer; real pause and external modals still revoke it");
                    var nativeBeltInputHook = beltHooks.Methods.Single(m => m.Name == "PrePlayerNeedsUpdate");
                    Assert(nativeBeltInputHook.ReturnType.FullName == "System.Void" && nativeBeltInputHook.Body.Instructions.Any(i =>
                        i.Operand is MethodReference called && called.Name == "PrepareNativeBeltInput") &&
                        !nativeBeltInputHook.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ToggleUI"),
                        "native inventory Update stays in control of opening and closing the belt");
                    var inputHandoffHook = beltHooks.Methods.Single(m => m.Name == "PreGameInputBool");
                    var allowBelt = inputHandoffHook.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "get_AllowsNativeBeltInputThisFrame");
                    var suppressAll = inputHandoffHook.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "get_SuppressGameplayFast");
                    Assert(allowBelt.Offset < suppressAll.Offset, "native Tab inventory query takes precedence over own mouse drain only after handoff");
                    var prepareBelt = controller.Methods.Single(m => m.Name == "PrepareNativeBeltInput");
                    Assert(prepareBelt.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "get_ImeOwnsControls") &&
                        prepareBelt.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ReleasePointerMode") &&
                        prepareBelt.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "BlurInput"),
                        "belt handoff respects IME and releases cursor and typing ownership");
                    var beltSuspend = controller.Methods.Single(m => m.Name == "SuspendNativePage");
                    var blur = beltSuspend.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "BlurInput");
                    var restore = beltSuspend.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "Restore");
                    Assert(blur.Offset < restore.Offset && beltSuspend.Body.Instructions.Any(i => i.OpCode.FlowControl == Mono.Cecil.Cil.FlowControl.Cond_Branch &&
                        i.Offset < blur.Offset && i.Operand is Mono.Cecil.Cil.Instruction dest && dest.Offset > blur.Offset && dest.Offset <= restore.Offset) &&
                        beltSuspend.Body.Instructions.Any(i => i.OpCode.FlowControl == Mono.Cecil.Cil.FlowControl.Branch &&
                        i.Offset > blur.Offset && i.Offset < restore.Offset && i.Operand is Mono.Cecil.Cil.Instruction dest && dest.Offset > restore.Offset),
                        "belt and valid held modal suspension blur without restoring the native base texture; desk modal restores normally");
                    Assert(controller.Methods.Single(m => m.Name == "OnScrollPickup").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "SuspendNativePage") &&
                        controller.Methods.Single(m => m.Name == "ResumePendingBeltPickup").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsExactLocalHeld") &&
                        controller.Methods.Single(m => m.Name == "ResolveActiveHeraldScroll").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsExactLocalHeld"),
                        "equip during native belt obtains retained page or exact pending pickup; stale hand cannot retain a page");
                    foreach (string release in new[] { "OnScrollDrop", "Clear", "TryOpenNativePage", "CloseNativePage" })
                        Assert(controller.Methods.Single(m => m.Name == release).Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ClearPendingBeltPickup"),
                            release + " clears obsolete pending pickup");
                    Assert(!controller.Methods.Single(m => m.Name == "ReassertRolledHeld").Body.Instructions.Any(i =>
                        i.Operand is MethodReference called && called.Name == "ClearPendingBeltPickup"), "late network projection cannot cancel an exact failed-render pickup retry");
                    var projection = FindTypeBySimpleName(modAsm, "HeraldScrollCoopProjection");
                    var afterApplyProjection = projection.Methods.Single(m => m.Name == "AfterApply");
                    Assert(afterApplyProjection.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ReassertRolledHeld") &&
                        !afterApplyProjection.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "NotifyHeldChange"),
                        "late accepted open state reasserts the local rolled geometry without a network feedback loop");
                    Assert(projection.Methods.Single(m => m.Name == "AfterCapture").Body.Instructions.Any(i =>
                        i.Operand is MethodReference called && called.Name == "OwnsRolledHeld"), "rolled capture uses the exact local lease");
                    bool CallsHerald(TypeDefinition type, string method, string call) =>
                        type.Methods.Single(m => m.Name == method).Body.Instructions.Any(i => i.Operand is MethodReference c && c.Name == call);
                    Assert(CallsHerald(projection, "TryInstall", "GetField") &&
                        CallsHerald(projection, "TryRemoteInHand", "Contains") &&
                        CallsHerald(projection, "ShouldKeepFreeNativeClosed", "KeepFreeNativePageClosed"),
                        "the placement guard must distinguish a not-yet-indexed native replica and actual remote hand");
                    Assert(CallsHerald(projection, "BeforeNativeScroll", "ShouldKeepFreeNativeClosed") &&
                        CallsHerald(projection, "BeforeNativeScroll", "OwnsRolledHeld") &&
                        CallsHerald(projection, "TryRemoteInHand", "get_IsInSession") &&
                        CallsHerald(projection, "AfterApply", "ShouldKeepFreeNativeClosed") &&
                        CallsHerald(projection, "AfterCapture", "ShouldKeepFreeNativeClosed"),
                        "live and deferred native application plus outgoing capture both retain closed geometry");
                    Assert(CallsHerald(controller, "OnScrollDrop", "RollClosed") &&
                        CallsHerald(controller, "IsDeskScrollInReach", "IsRemoteInHand") &&
                        CallsHerald(controller, "TryOpenNativePage", "IsDeskScrollInReach"),
                        "native drop rolls immediately; only deliberately opened local desk items lease the page");
                    Assert(CallsHerald(projection, "BeforeNativeScroll", "ReleaseRemoteDesk") &&
                        CallsHerald(projection, "AfterApply", "ReleaseRemoteDesk") &&
                        CallsHerald(projection, "AfterCapture", "IsRemoteInHand") &&
                        CallsHerald(controller, "ReleaseRemoteDesk", "CloseNativePage"),
                        "remote pickup retires our local desk lease before we can overwrite its native page");
                    var altHook = FindTypeBySimpleName(modAsm, "HeraldHarmonyPatches").Methods.Single(m => m.Name == "PreShipItemAltActivate");
                    Assert(altHook.Body.Instructions.Any(i => i.Operand is MethodReference c && c.Name == "IsScroll"),
                        "recognized sold Herald is consumed by its own RMB handler; vanilla manuals use original");
                    Assert(CallsHerald(controller, "TryHandleScrollAltActivate", "RequestSharedDesk") &&
                        CallsHerald(controller, "TryHandleInkClickOnScroll", "RequestSharedDesk") &&
                        CallsHerald(controller, "MaintainSharedDeskIntent", "CanCompleteSharedDeskIntent") &&
                        CallsHerald(controller, "MaintainSharedDeskIntent", "TryOpenNativePage") &&
                        !CallsHerald(controller, "RequestSharedDesk", "TryOpenNativePage"),
                        "the local reader does not open speculatively before accepted public ground presentation");
                    Assert(CallsHerald(controller, "TryHandleScrollAltActivate", "SharedGroundAvailability") &&
                        CallsHerald(controller, "TryHandleInkClickOnScroll", "SharedGroundAvailability") &&
                        CallsHerald(controller, "MaintainSharedDeskIntent", "SharedGroundAvailability") &&
                        CallsHerald(controller, "MaintainSharedDeskIntent", "SharedGroundRequestResult") &&
                        CallsHerald(controller, "RequestSharedDesk", "SharedGroundRequestResult") &&
                        CallsHerald(controller, "RequestSharedDesk", "RequestSharedGround") &&
                        CallsHerald(controller, "ReleaseRetiredSharedDesk", "ReleaseSharedDesk") &&
                        CallsHerald(projection, "BeforeNativeScroll", "ReleaseRetiredSharedDesk") &&
                        CallsHerald(projection, "AfterApply", "ReleaseRetiredSharedDesk"),
                        "temporarily unavailable compatible routes cannot become local-only opens; retired free leases close even on delayed native callbacks");
                    Assert(CallsHerald(projection, "BeforeNativeScroll", "ResolveScrollPresentation") &&
                        CallsHerald(projection, "AfterApply", "ResolveScrollPresentation") &&
                        CallsHerald(projection, "AfterApply", "ReleaseSharedDesk") &&
                        CallsHerald(projection, "AfterCapture", "TryGetSharedGround"),
                        "deferred/ordinary native apply and outgoing capture follow the accepted physical bit");
                    Assert(CallsHerald(projection, "AfterNativeScroll", "ReapplyObserverPage") &&
                        CallsHerald(projection, "AfterNativeScroll", "ReleaseObserverPage") &&
                        CallsHerald(controller, "OnScrollDrop", "ClearSharedDeskIntent") &&
                        CallsHerald(controller, "OnScrollPickup", "ClearSharedDeskIntent"),
                        "native material reset/close and custody transition retire exact observer and pending reader lease");
                    var beginRoll = controller.Methods.Single(m => m.Name == "BeginRolledHeld");
                    Assert(beginRoll.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "RollClosed") &&
                        beginRoll.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "PublishHeldScrollChange") &&
                        controller.Methods.Single(m => m.Name == "TryOpenNativePage").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "PublishHeldScrollChange"),
                        "local roll and successful unroll publish the existing reliable item state only at transition");
                    Assert(CallsHerald(controller, "OwnsRolledHeld", "Contains") &&
                        CallsHerald(controller, "BeginRolledHeld", "TrySet") &&
                        CallsHerald(controller, "MaintainRolledHeld", "ItemAt") &&
                        CallsHerald(controller, "MaintainRolledHeld", "RemoveAt") &&
                        CallsHerald(controller, "ClearRolledHeld", "Remove"),
                        "controller tests and retires each exact pointer lease independently");
                    foreach (string release in new[] { "OnScrollPickup", "OnScrollDrop", "Clear" })
                        Assert(controller.Methods.Single(m => m.Name == release).Body.Instructions.Any(i =>
                            i.Operand is MethodReference called && called.Name == "ClearRolledHeld"), release + " clears obsolete lease");
                    Assert(controller.Methods.Single(m => m.Name == "LateTick").Body.Instructions.Any(i =>
                        i.Operand is MethodReference called && called.Name == "MaintainRolledHeld") &&
                        routeWheel.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "_nextContinuousWheelAt"),
                        "late-frame lease repair and bounded continuous scroll repeat are wired");
                    var recover = controller?.Methods.SingleOrDefault(x => x.Name == "EnsureNativePageOrClose");
                    var refresh = recover?.Body.Instructions.FirstOrDefault(x =>
                        x.Operand is MethodReference called && called.Name == "EnsurePresentation");
                    Assert(refresh != null && recover.Body.ExceptionHandlers.Any(h =>
                        h.HandlerType == Mono.Cecil.Cil.ExceptionHandlerType.Catch &&
                        h.CatchType?.FullName == "System.Exception" && h.TryStart.Offset <= refresh.Offset &&
                        (h.TryEnd == null || refresh.Offset < h.TryEnd.Offset)) &&
                        recover.Body.Instructions.Any(x =>
                            x.Operand is MethodReference called && called.Name == "CloseNativePage"),
                        "A failed native page update must enter the rebind/close path even if it throws");
                    var drain = controller?.Methods.SingleOrDefault(x => x.Name == "UpdatePointerDrain");
                    Assert(drain != null && drain.Body.Instructions.Any(x =>
                        x.Operand is MethodReference called && called.Name == "PublishInput"),
                        "Releasing the mouse drain must also clear the Co-op input capture");
                    var resumeCursor = controller?.Methods.SingleOrDefault(x => x.Name == "RestoreCursorAfterModalIfReady");
                    Assert(resumeCursor != null && resumeCursor.Body.Instructions.Any(x =>
                        x.Operand is MethodReference called && called.DeclaringType.Name == "MouseLook" &&
                        called.Name == "ToggleMouseLook"),
                        "Returning from a modal must be able to restore camera look without changing the cursor");
                    Assert(view != null && Calls(view, "UnityEngine.Camera", "set_targetTexture") &&
                        Calls(view, "UnityEngine.Canvas", "set_worldCamera") && Calls(view, "UnityEngine.Camera", "Render"),
                        "Herald layout must render to a local texture");
                    Assert(!Calls(nativePage, "UnityEngine.GameObject", "CreatePrimitive") &&
                        !Calls(view, "UnityEngine.GameObject", "CreatePrimitive"),
                        "Native page must not be replaced with a primitive");

                    var catalogType = FindTypeBySimpleName(modAsm, "HeraldScrollCatalog");
                    Assert(catalogType != null && Calls(catalogType, "SailwindHeraldChat.Core.HeraldScrollContent", "IsOwnPrefab") &&
                        Calls(catalogType, "SailwindCoop.ModBridge.CoopModBridge", "RegisterHeraldTemplates") &&
                        Calls(catalogType, "GPButtonInventorySlot", "InsertItem") &&
                        Calls(catalogType, "SaveablePrefab", "RegisterToSave"),
                        "stable item, official template and native Solo belt/save path must be wired");
                    Assert(!Calls(catalogType, "SailwindCoop.ModBridge.CoopModBridge", "TryRequestConsumable"),
                        "network grants must originate at the WorldServer bootstrap");
                    var starterTick = catalogType.Methods.Single(m => m.Name == "Tick");
                    var lodReady = starterTick.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "EnsureOwnLod");
                    var insertBelt = starterTick.Body.Instructions.Single(i => i.Operand is MethodReference called && called.Name == "InsertItem");
                    Assert(lodReady.Offset < insertBelt.Offset, "native LOD initialization must precede belt insertion");
                    var harmonyPatches = FindTypeBySimpleName(modAsm, "HeraldHarmonyPatches");
                    Assert(harmonyPatches.Methods.Single(m => m.Name == "PostShipItemAddLodGroup").Body.Instructions.Any(i =>
                        i.Operand is MethodReference called && called.Name == "EnsureOwnLod"), "all native reconstruction paths repair own Herald LOD");
                    var committedNotice = starterTick.Body.Instructions.Single(i =>
                        i.Operand is MethodReference called && called.Name == "NotifyAfterCommit");
                    Assert(!starterTick.Body.ExceptionHandlers.Any(h =>
                        h.TryStart.Offset <= committedNotice.Offset && (h.TryEnd == null || committedNotice.Offset < h.TryEnd.Offset)),
                        "post-commit notification is outside Solo rollback try");
                    foreach (string methodName in new[] { "OnScrollPickup", "OnScrollDrop", "TryHandleScrollAltActivate",
                        "TryHandleInkClickOnScroll", "TryHandleScrollWheel", "TryOpenNativePage", "HasOwnedScrollAvailable", "RefreshBadges" })
                    {
                        Assert(controller.Methods.Single(m => m.Name == methodName).Body.Instructions.Any(i =>
                            i.Operand is MethodReference called && called.DeclaringType.Name == "HeraldScrollCatalog" && called.Name == "IsScroll"),
                            methodName + " must distinguish Herald from normal manuals");
                    }
                    Assert(!catalogType.Methods.Any(m => m.Name == "IsChatSurface"), "no alternate vanilla scroll surface remains");
                    var geometryRoll = catalogType.Methods.Single(m => m.Name == "RollClosed");
                    Assert(geometryRoll.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsScroll") &&
                        geometryRoll.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "set_enabled") &&
                        geometryRoll.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "set_sharedMesh") &&
                        geometryRoll.Body.Instructions.Count(i => i.Operand is MethodReference called && called.Name == "SetActive") == 2,
                        "roll alters only the identified Herald mesh, page and arrows");
                    Assert(controller.Methods.Single(m => m.Name == "CanUseHeraldInCurrentMode").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "get_NetworkContentReady"), "network chat is gated on negotiated World Content even if a stale item exists");
                    var scrollIdentity = catalogType.Methods.Single(m => m.Name == "IsScroll");
                    Assert(scrollIdentity.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "IsOwnPrefab"),
                        "all scroll paths use the stable prefab plus marker identity, independent of topology");
                    var mirrorClient = FindTypeBySimpleName(modAsm, "HeraldMirrorClient");
                    var mirrorSession = FindTypeBySimpleName(modAsm, "HeraldMirrorSession");
                    var observerPages = FindTypeBySimpleName(modAsm, "HeraldPublicPageProjection");
                    var pluginEntry = FindTypeBySimpleName(modAsm, "HeraldChatPlugin");
                    var awake = pluginEntry.Methods.Single(m => m.Name == "Awake");
                    Assert(awake.Body.Instructions.Any(i => Equals(i.Operand, "EnableNearbyPageMirroring") &&
                            i.Next.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4_0) &&
                        awake.Body.Instructions.Any(i => Equals(i.Operand, "EnableNearbyPageViewing") &&
                            i.Next.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4_1),
                        "author is explicit opt-in; observing opted-in pages does not publish");
                    Assert(CallsHerald(controller,"CurrentMirrorReader","get_MirrorPublishingEnabled") &&
                        CallsHerald(controller,"CurrentMirrorReader","IsExactLocalHeld") &&
                        CallsHerald(controller,"CurrentMirrorReader","TryGetSharedGround") &&
                        CallsHerald(controller,"CurrentMirrorReader","HasEffectiveLiveTexture") &&
                        CallsHerald(nativePage,"HasEffectiveLiveTexture","GetPropertyBlock") &&
                        CallsHerald(nativePage,"HasEffectiveLiveTexture","get_mainTexture") &&
                        CallsHerald(nativePage,"HasEffectiveLiveTexture","get_isVisible") &&
                        !CallsHerald(nativePage,"HasEffectiveLiveTexture","SetPropertyBlock") &&
                        !CallsHerald(nativePage,"HasEffectiveLiveTexture","set_mainTexture") &&
                        CallsHerald(controller,"CurrentMirrorReader","get_isVisible") &&
                        CallsHerald(mirrorClient,"CurrentWatch","get_MirrorWatchingEnabled"),
                        "authors and watchers independently require active visible exact native lease");
                    foreach(string releasePath in new[]{"CloseNativePage","SuspendNativePage","TryPresentNativePage",
                        "OnOverlayTabSelected","OnOverlayFocusChanged","OnOverlayInputEscapeConsumed","OnOverlayDraftChanged","OnOverlaySubmitRequested"})
                        Assert(CallsHerald(controller,releasePath,"EndReader"),releasePath+" revokes older private view before transition");
                    foreach(string clearPath in new[]{"Clear","HandleLostFocus"})
                        Assert(controller.Methods.Single(m=>m.Name==clearPath).Body.Instructions.Any(i=>
                            i.Operand is MethodReference c && c.DeclaringType.Name=="HeraldMirrorClient" && c.Name=="Clear"),
                            clearPath+" clears all author/watcher grants and painter cache");
                    Assert(CallsHerald(controller,"ReleaseObserverPage","RemoveWatch") &&
                        CallsHerald(controller,"OnScrollDrop","RemoveWatch") && CallsHerald(controller,"OnScrollPickup","RemoveWatch") &&
                        CallsHerald(observerPages,"Tick","BeginMirrorWatchScan") && CallsHerald(observerPages,"Tick","EndMirrorWatchScan") &&
                        CallsHerald(observerPages,"Tick","ObserveMirrorWatch") &&
                        CallsHerald(observerPages,"IsVisibleMirrorCandidate","get_isVisible") &&
                        CallsHerald(observerPages,"ReapplyExisting","TryGetExistingMirrorTexture") &&
                        !CallsHerald(observerPages,"ReapplyExisting","TryGetMirrorTexture"),
                        "only visible native candidates are watched; ordinary repaint cannot recreate a hidden/private texture");
                    Assert(CallsHerald(mirrorClient,"OnPacket","TryReadResponse") &&
                        CallsHerald(mirrorClient,"OnPacket","Refresh") &&
                        CallsHerald(mirrorClient,"OnPacket","Receive") &&
                        CallsHerald(mirrorClient,"Decode","TryDecode") &&
                        CallsHerald(mirrorClient,"Refresh","PruneWatches") &&
                        CallsHerald(mirrorClient,"Tick","MayCapture") &&
                        CallsHerald(mirrorClient,"Tick","TryPublish") &&
                        CallsHerald(mirrorClient,"Tick","StopIfCaptureLost") &&
                        CallsHerald(mirrorClient,"TryGetMirrorTexture","RevalidateWatch") &&
                        CallsHerald(mirrorClient,"Capture","TryCaptureVisiblePage") &&
                        CallsHerald(mirrorClient,"Capture","TryGetReader") &&
                        CallsHerald(mirrorClient,"Capture","CanCaptureExact") &&
                        CallsHerald(mirrorClient,"Clear","ClearWithRouteWitness") &&
                        CallsHerald(mirrorClient,"Capture","EndReader") &&
                        CallsHerald(mirrorClient,"Send","Pack") &&
                        CallsHerald(mirrorClient,"Send","SendPacket"),
                        "independent transport accepts only bounded fresh grants, visible payload, exact reply/decode, and cancels unrepresentable capture");
                    var destroyMirroredPage=mirrorClient.Methods.Single(m=>m.Name=="DestroyPaint").Body.Instructions;
                    Assert(destroyMirroredPage.First(i=>i.Operand is MethodReference c && c.Name=="ReleaseMirroredLease").Offset <
                        destroyMirroredPage.First(i=>i.Operand is MethodReference c && c.Name=="Dispose").Offset &&
                        CallsHerald(observerPages,"ReleaseMirroredLease","MatchesRetiringMaterialLease") &&
                        CallsHerald(observerPages,"ReleaseMirroredLease","ReleaseId"),
                        "restore exact captured material before destroying private mirror RT, including fake-null component");
                    Assert(CallsHerald(mirrorSession,"TryPublish","MayCapture") &&
                        CallsHerald(mirrorSession,"Receive","SamePhysical") &&
                        CallsHerald(mirrorSession,"SetRoute","Clear") &&
                        CallsHerald(mirrorSession,"PruneWatches","SameCustody"),
                        "rate, freshness, custody and route fences remain in Unity-free transport");
                    // Ensure Core namespace (including nested/compiler-generated types) has zero Unity / BepInEx / HarmonyLib references.
                    foreach (TypeDefinition topType in modAsm.MainModule.Types)
                    {
                        if (topType.Namespace != "SailwindHeraldChat.Core") continue;
                        CheckCoreTypeClean(topType);
                    }
                }

                // Verify Sailwind game symbols targeted by patches & ScrollAssets.
                using (var gameAsm = AssemblyDefinition.ReadAssembly(Path.Combine(managedDir, "Assembly-CSharp.dll"), new ReaderParameters { AssemblyResolver = resolver }))
                using (var vrAsm = AssemblyDefinition.ReadAssembly(Path.Combine(managedDir, "Oculus.VR.dll"), new ReaderParameters { AssemblyResolver = resolver }))
                {
                    var needsUi = FindTypeBySimpleName(gameAsm, "PlayerNeedsUI");
                    var nativeStart = FindTypeBySimpleName(gameAsm, "StartMenu");
                    var pauseToSettings = nativeStart.Methods.Single(m => m.Name == "GameToSettings");
                    Assert(pauseToSettings.Body.Instructions.Any(i => i.Operand is MethodReference c &&
                        c.DeclaringType.Name == "PlayerNeedsUI" && c.Name == "CloseNeedsUI") &&
                        needsUi.Methods.Single(m => m.Name == "CloseNeedsUI").Body.Instructions.Any(i =>
                            i.Operand is MethodReference c && c.Name == "ToggleUI") &&
                        needsUi.Methods.Single(m => m.Name == "SwitchToInventory").Body.Instructions.Any(i =>
                            i.Operand is MethodReference c && c.Name == "ToggleInventory" &&
                            i.Previous.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4_1),
                        "actual game pause closes native belt, while SwitchToInventory opens it");
                    TypeDefinition scrollType = FindType(gameAsm, "ShipItemScroll");
                    Assert(HasMethod(scrollType, "OnLoad", 0) && HasField(scrollType, "pages") && HasField(scrollType, "pageCount") && HasField(scrollType, "currentPage") && HasField(scrollType, "tutorialScroll"), "native scroll initialization contract changed");
                    Assert(HasMethod(FindType(gameAsm, "PrefabsDirectory"), "Start", 0) && HasField(FindType(gameAsm, "PrefabsDirectory"), "directory") && HasField(FindType(gameAsm, "PrefabsDirectory"), "shipItems"), "prefab directory registration contract changed");
                    Assert(HasMethod(scrollType, "OnPickup", 0) &&
                           HasMethod(scrollType, "OnDrop", 0) &&
                           HasMethod(scrollType, "OnScroll", 1) &&
                           HasMethod(scrollType, "UpdateArrows", 0) &&
                           HasField(scrollType, "page") &&
                           HasField(scrollType, "arrowUp") &&
                           HasField(scrollType, "arrowDown") &&
                           HasField(scrollType, "filter") &&
                           HasField(scrollType, "openMesh") &&
                           HasField(scrollType, "closedMesh"),
                        "ShipItemScroll expected members changed");

                    var saveManager = FindType(gameAsm, "SaveLoadManager");
                    Assert(HasMethod(saveManager, "LoadGame", 1) && HasMethod(FindType(gameAsm,"StartMenu"), "StartNewGame", 0) &&
                        HasMethod(FindType(gameAsm, "GPButtonInventorySlot"), "InsertItem", 1) &&
                        HasMethod(FindType(gameAsm, "SaveablePrefab"), "RegisterToSave", 0),
                        "native Solo grant and load reset hook signatures");
                    Assert(saveManager.Methods.Single(m => m.Name == "LoadGame").Body.Instructions.Any(i =>
                        i.Operand is FieldReference f && f.DeclaringType.Name == "GameState" && f.Name == "modData") &&
                        saveManager.NestedTypes.SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Any(i =>
                        i.Operand is FieldReference f && f.DeclaringType.Name == "GameState" && f.Name == "modData"),
                        "native load and save both carry the starter marker via GameState.modData");
                    TypeDefinition shipItemType = FindType(gameAsm, "ShipItem");
                    Assert(HasMethod(shipItemType, "OnAltActivate", 0) &&
                           HasMethod(shipItemType, "OnItemClick", 1) &&
                           HasMethod(shipItemType, "Awake", 0) && HasMethod(shipItemType, "AddLODGroup", 0),
                        "ShipItem expected members changed");

                    TypeDefinition inkType = FindType(gameAsm, "ShipItemInkSet");
                    Assert(HasMethod(inkType, "AllowOnItemClick", 1), "ShipItemInkSet.AllowOnItemClick missing");
                    Assert(FindType(gameAsm, "InventoryHotkeys") != null, "InventoryHotkeys missing");
                    var nativeNeeds = FindType(gameAsm, "PlayerNeedsUI");
                    Assert(HasField(nativeNeeds, "inventory") && HasMethod(nativeNeeds, "IsActive", 0) &&
                        nativeNeeds.Methods.Single(m => m.Name == "Update").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "GetKeyDown") &&
                        nativeNeeds.Methods.Single(m => m.Name == "Update").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "ToggleUI") &&
                        nativeNeeds.Methods.Single(m => m.Name == "ToggleInventory").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "get_one") &&
                        nativeNeeds.Methods.Single(m => m.Name == "ToggleInventory").Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "get_zero"),
                        "installed native input opens belt via PlayerNeedsUI and toggles exact inventory scale");
                    TypeDefinition startMenuType = FindType(gameAsm, "StartMenu");
                    Assert(HasMethod(startMenuType, "LateUpdate", 0), "StartMenu.LateUpdate missing");
                    TypeDefinition mouseBtnPtrType = FindType(gameAsm, "MouseButtonPointer");
                    Assert(HasMethod(mouseBtnPtrType, "LateUpdate", 0), "MouseButtonPointer.LateUpdate missing");
                    TypeDefinition goPointerType = FindType(gameAsm, "GoPointer");
                    Assert(HasMethod(goPointerType, "MainButtonDown", 0) &&
                           HasMethod(goPointerType, "AltButtonDown", 0),
                        "GoPointer button methods missing");
                    var nativePointerUpdate = goPointerType.Methods.Single(m => m.Name == "LateUpdate");
                    Assert(nativePointerUpdate.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "AltButtonDown") &&
                        nativePointerUpdate.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "OnAltActivate") &&
                        nativePointerUpdate.Body.Instructions.Any(i => i.Operand is MethodReference called && called.Name == "OnScroll"),
                        "actual native gameplay pointer dispatches RMB and wheel through patched entry points");
                    TypeDefinition gameInputType = FindType(vrAsm, "GameInput") ?? FindType(gameAsm, "GameInput");
                    Assert(gameInputType != null &&
                           HasMethod(gameInputType, "GetKey", 1) &&
                           HasMethod(gameInputType, "GetKeyDown", 1) &&
                           HasMethod(gameInputType, "GetKeyUp", 1) &&
                           HasMethod(gameInputType, "GetScrollAxis", 0),
                        "GameInput expected methods missing");
                    TypeDefinition inputNameType = FindType(vrAsm, "InputName") ?? FindType(gameAsm, "InputName");
                    Assert(HasField(inputNameType, "Inventory"), "InputName.Inventory missing");
                }

                // Verify SailwindCoop interop symbols on disk when present.
                if (File.Exists(coopDll))
                {
                    resolver.AddSearchDirectory(Path.GetDirectoryName(coopDll));
                    using (var coopAsm = AssemblyDefinition.ReadAssembly(coopDll, new ReaderParameters { AssemblyResolver = resolver }))
                    {
                        TypeDefinition tBridgeEntry = FindType(coopAsm, "SailwindCoop.ModApi.CoopModApiBridgeEntry");
                        Assert(tBridgeEntry != null && HasMethod(tBridgeEntry, "GetApiVersion", 0) &&
                               HasMethod(tBridgeEntry, "SendPacket", 7) &&
                               HasMethod(tBridgeEntry, "RegisterPacketHandler", 4),
                            "CoopModApiBridgeEntry missing expected methods in SailwindCoop.dll");

                        TypeDefinition tModApi = FindType(coopAsm, "SailwindCoop.ModApi.CoopModApi");
                        Assert(tModApi != null && HasMethod(tModApi, "TryGetModHandle", 2),
                            "CoopModApi.TryGetModHandle missing");

                        TypeDefinition tCoop = FindType(coopAsm, "SailwindCoop.Runtime.CoopBehaviour");
                        Assert(tCoop != null && HasPropertyGetter(tCoop, "MenuTypingText") &&
                               HasPropertyGetter(tCoop, "PlayingCoop") &&
                               HasPropertyGetter(tCoop, "ModalOverlayOpen") &&
                               HasPropertyGetter(tCoop, "Players") &&
                               (HasPropertyGetter(tCoop, "Net") || HasMethod(tBridgeEntry, "GetSessionPeerNetIds", 1)) &&
                               HasField(tCoop, "_moneyHand"),
                            "CoopBehaviour reflected members missing");

                        TypeDefinition tMoneyHand = FindType(coopAsm, "SailwindCoop.Runtime.MoneyHandUI");
                        Assert(HasField(tMoneyHand, "_offering"), "MoneyHandUI._offering missing");

                        TypeDefinition tPlayerSync = FindType(coopAsm, "SailwindCoop.Sync.PlayerSync")
                            ?? FindTypeBySimpleName(coopAsm, "PlayerSync");
                        Assert(HasMethod(tPlayerSync, "TryGetRemoteVoiceRealPos", 2),
                            "PlayerSync.TryGetRemoteVoiceRealPos missing");

                        TypeDefinition tKeys = FindType(coopAsm, "SailwindCoop.Runtime.CoopKeybinds");
                        Assert(tKeys != null && HasPropertyGetter(tKeys, "SuppressGameplayInput"),
                            "CoopKeybinds.SuppressGameplayInput missing");
                    }
                }
            }

            Console.WriteLine("  [PASS] Mono.Cecil zero-SailwindCoop ref & game/interop symbol audit");
        }

        private static void RunSoloBridgeTest()
        {
            Assert(!CoopModBridge.IsCoopLoaded, "Solo process unexpectedly detected SailwindCoop");
            Assert(!CoopModBridge.IsInSession, "Solo process should not be in session");
            Assert(CoopModBridge.Topology == CoopModBridge.TopologyOffline, "Solo topology must be Offline");
            var bridge = new CoopModBridge(HeraldProtocol.ModGuid, "Sailwind Herald Chat", "1.0.0", HeraldProtocol.SchemaVersion, CoopModBridge.PolicyClientOptional);
            bridge.SendPacket(CoopModBridge.RouteToWorldServer, HeraldProtocol.MsgChatSend, new byte[] { 1, 2, 3 });
            Assert(!bridge.TryGetState(CoopModBridge.ScopeGlobal, 1, out _, out _), "TryGetState in Solo empty store should return false");
            Assert(bridge.SetState(CoopModBridge.ScopeGlobal, 1, new byte[] { 9, 8 }), "Solo SetState should succeed");
            Assert(bridge.TryGetState(CoopModBridge.ScopeGlobal, 1, out byte[] got, out _) && got.Length == 2, "Solo TryGetState mismatch");
            Console.WriteLine("  [PASS] Solo CoopModBridge loopback");
        }

        private static void RunBoundBridgeAppDomainTest(string repoRoot)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "herald_bound_smoke_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string stubV1Dll = Path.Combine(tempDir, "SailwindCoop_v1.dll");
                CompileModApiStubAssembly(stubV1Dll, includeV2: false);
                RunInBoundDomain("HeraldBoundDomainV1", stubV1Dll, repoRoot, expectV2: false);

                string stubV2Dll = Path.Combine(tempDir, "SailwindCoop_v2.dll");
                CompileModApiStubAssembly(stubV2Dll, includeV2: true);
                RunInBoundDomain("HeraldBoundDomainV2", stubV2Dll, repoRoot, expectV2: true);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
            Console.WriteLine("  [PASS] Bound AppDomain CoopModBridge v1 fallback & v2 official APIs");
        }

        private static void RunInBoundDomain(string domainName, string stubDll, string repoRoot, bool expectV2)
        {
            string domainBase = Path.GetDirectoryName(typeof(Program).Assembly.Location);
            var setup = new AppDomainSetup { ApplicationBase = domainBase };
            AppDomain dom = AppDomain.CreateDomain(domainName, null, setup);
            try
            {
                var runner = (BoundDomainRunner)dom.CreateInstanceAndUnwrap(
                    typeof(BoundDomainRunner).Assembly.FullName,
                    typeof(BoundDomainRunner).FullName);
                runner.Execute(stubDll, repoRoot, expectV2);
            }
            finally
            {
                AppDomain.Unload(dom);
            }
        }

        private static void CompileModApiStubAssembly(string outPath, bool includeV2)
        {
            string v2Members = includeV2 ? @"
        public static byte LastInputCapture;
        public static uint ExternalUiBlocks;
        public static string LastToast = """";

        public static bool IsPeerCompatible(string g, uint peerNetId) { return peerNetId == 1u || peerNetId == 7u; }
        public static uint GetLocalNetId(string g) { return 5u; }
        public static bool IsWorldAuthority(string g) { return false; }
        public static bool TryGetPlayerRealPos(string g, uint netId, out Vector3 realPos, out bool isAvatarPlaced)
        {
            if (netId == 7u) { realPos = new Vector3(123f, 4f, 567f); isAvatarPlaced = true; return true; }
            realPos = Vector3.zero; isAvatarPlaced = false; return false;
        }
        public static bool TryGetPlayerName(string g, uint netId, out string playerName)
        {
            if (netId == 7u) { playerName = ""StubCaptain""; return true; }
            playerName = """"; return false;
        }
        public static uint[] GetSessionPeerNetIds(string g) { return new uint[] { 1u, 7u }; }
        public static void SetInputCapture(string g, byte flags) { LastInputCapture = flags; }
        public static uint GetExternalUiBlocks(string g) { return ExternalUiBlocks; }
        public static void ShowToast(string g, string text, float lifetimeSeconds) { LastToast = text ?? """"; }
        public static Camera PickRenderCamera(string g) { return null; }
        public static Transform GetLocalBoat(string g) { return null; }
" : "";

            string src = @"
using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindCoop.ModApi
{
    public static class CoopModApiBridgeEntry
    {
        public static bool InSession;
        public static byte ActiveTopology;
        public static Action<byte, uint, Guid, bool, bool> OnStarted;
        public static Action<string> OnEnded;
        public static Action<float> OnTick;
        public static readonly Dictionary<string, Action<uint, ushort, bool, byte[]>> Handlers =
            new Dictionary<string, Action<uint, ushort, bool, byte[]>>();
        public static readonly List<string> SentLog = new List<string>();

        public static int GetApiVersion() { return 1; }
        public static bool IsInSession() { return InSession; }
        public static byte GetTopology() { return ActiveTopology; }

        public static uint RegisterMod(string guid, string name, string ver, ushort schema, byte req, uint fp)
        {
            return string.IsNullOrEmpty(guid) ? 0u : 12345u;
        }

        public static bool SetLifecycleCallbacks(
            string guid,
            Action<byte, uint, Guid, bool, bool> onStart,
            Action<string> onEnd,
            Action<ushort, Guid, byte, double, double> onVAcq,
            Action<ushort, Guid, string> onVRel,
            Action<ushort, Guid> onVPrewarm,
            Action<float> onTick)
        {
            OnStarted = onStart;
            OnEnded = onEnd;
            OnTick = onTick;
            return true;
        }

        public static bool RegisterPacketHandler(string guid, ushort msgId, bool reliable, Action<uint, ushort, bool, byte[]> handler)
        {
            Handlers[guid + "":"" + msgId + "":"" + reliable] = handler;
            return true;
        }

        public static void SendPacket(string guid, byte target, ushort msgId, uint targetNet, ushort scopeRef, bool reliable, byte[] raw)
        {
            SentLog.Add(target + "":"" + msgId + "":"" + targetNet + "":"" + scopeRef + "":"" + (raw != null ? raw.Length : 0));
        }

        public static bool TryGetState(string g, byte sc, ushort k, ushort b, uint i, Guid p, string sk, out byte[] v, out uint r) { v = null; r = 0; return false; }
        public static bool SetState(string g, byte sc, ushort k, ushort b, uint i, Guid p, string sk, byte[] v, byte vis) { return false; }
        public static Guid SubmitSingleCas(string g, byte sc, ushort k, ushort b, uint i, Guid p, string sk, byte[] v, uint exp, Action<Guid, ulong, byte, uint[], string> cb) { return Guid.Empty; }
        public static bool RegisterStateChangedCallback(string g, Action<byte, ushort, ushort, Guid, uint, Guid, string, uint, bool, bool, bool, byte[]> cb) { return true; }
        public static bool SimulatesBoat(string g, ushort b) { return false; }
        public static bool CanControlItem(string g, uint i) { return false; }
        public static bool TryGetBoatIndex(string g, Transform t, out ushort b) { b = 0; return false; }
        public static bool TryGetBoatBody(string g, ushort b, out Transform t) { t = null; return false; }
        public static bool TryGetItemId(string g, Component c, out uint i) { i = 0; return false; }
        public static bool TryGetItem(string g, uint i, out GameObject go) { go = null; return false; }
        public static bool TrySetItemPoseSafe(string g, uint i, Vector3 p, Quaternion r, bool kin) { return false; }
        public static Transform GetLocalPlayerRenderBody(string g) { return null; }
        public static Vector3 ToRealPos(Vector3 v) { return v; }
        public static Vector3 ToLocalPos(Vector3 v) { return v; }
        public static void ToBoatLocal(string g, ushort b, Vector3 wp, Quaternion wr, out Vector3 lp, out Quaternion lr) { lp = wp; lr = wr; }
        public static bool TryToBoatWorld(string g, ushort b, Vector3 lp, Quaternion lr, out Vector3 wp, out Quaternion wr) { wp = lp; wr = lr; return false; }
        public static uint AcquireVesselLink(string g, ushort a, ushort b, string reason, float ttl) { return 0u; }
        public static void ReleaseVesselLink(uint lease) { }
        public static uint SendMediaStream(string g, uint target, byte kind, byte[] data) { return 0u; }
        public static bool RegisterStreamHandler(string g, byte kind, Action<uint, uint, byte, byte[]> h) { return true; }
        public static void RunGuarded(string g, Action body) { if (body != null) body(); }
" + v2Members + @"
        public static void SimulateSessionStart(byte topo, uint netId, Guid pid, bool leader, bool auth)
        {
            InSession = true;
            ActiveTopology = topo;
            if (OnStarted != null) OnStarted(topo, netId, pid, leader, auth);
        }

        public static void DeliverInbound(string guid, uint senderNet, ushort msgId, bool reliable, byte[] payload)
        {
            Action<uint, ushort, bool, byte[]> h;
            if (Handlers.TryGetValue(guid + "":"" + msgId + "":"" + reliable, out h))
                h(senderNet, msgId, reliable, payload);
        }
    }
}
";
            using (var provider = new CSharpCodeProvider())
            {
                var cp = new CompilerParameters
                {
                    GenerateExecutable = false,
                    OutputAssembly = outPath,
                };
                cp.ReferencedAssemblies.Add("System.dll");
                cp.ReferencedAssemblies.Add("System.Core.dll");
                cp.ReferencedAssemblies.Add(typeof(UnityEngine.Vector3).Assembly.Location);
                cp.ReferencedAssemblies.Add(typeof(UnityEngine.Component).Assembly.Location);
                CompilerResults res = provider.CompileAssemblyFromSource(cp, src);
                if (res.Errors.HasErrors)
                {
                    var sb = new StringBuilder();
                    foreach (CompilerError err in res.Errors) sb.AppendLine(err.ToString());
                    throw new Exception("Failed to compile ModApi stub:\n" + sb);
                }
            }
        }

        public sealed class BoundDomainRunner : MarshalByRefObject
        {
            public void Execute(string stubDllPath, string repoRoot, bool expectV2)
            {
                _ = repoRoot;
                Assembly stubAsm = Assembly.LoadFrom(stubDllPath);
                Type entry = stubAsm.GetType("SailwindCoop.ModApi.CoopModApiBridgeEntry");

                if (!CoopModBridge.IsCoopLoaded)
                    throw new Exception("Bound domain did not detect CoopModBridge stub");
                if (CoopModBridge.HasBridgeV2 != expectV2)
                    throw new Exception("HasBridgeV2 mismatch: expected " + expectV2 + ", got " + CoopModBridge.HasBridgeV2);

                var bridge = new CoopModBridge(
                    HeraldProtocol.ModGuid,
                    "Sailwind Herald Chat",
                    "1.0.0",
                    HeraldProtocol.SchemaVersion,
                    CoopModBridge.PolicyClientOptional);

                bool startedSeen = false;
                byte seenTopo = 0;
                uint seenNet = 0;
                bridge.SessionStarted += (topo, netId, pid, leader, auth) =>
                {
                    startedSeen = true;
                    seenTopo = topo;
                    seenNet = netId;
                };

                ChatDeliverMsg delivered = null;
                bridge.RegisterPacketHandler(HeraldProtocol.MsgChatDeliver, true, (sender, msgId, rel, bytes) =>
                {
                    delivered = HeraldProtocol.DecodeChatDeliver(bytes);
                });

                entry.GetMethod("SimulateSessionStart").Invoke(null, new object[]
                {
                    CoopModBridge.TopologyDedicated, 5u, Guid.NewGuid(), false, false
                });
                if (!startedSeen || seenTopo != CoopModBridge.TopologyDedicated || seenNet != 5u)
                    throw new Exception("SessionStarted callback not raised cleanly in bound domain");

                byte[] reqBytes = HeraldProtocol.EncodeChatSend(new ChatSendMsg
                {
                    Channel = (byte)ChatChannel.Global,
                    MediumKind = (byte)ChatMediumKind.Scroll,
                    ClientNonce = 1u,
                    Text = "Smoke Ahoy",
                });
                bridge.SendPacket(CoopModBridge.RouteToWorldServer, HeraldProtocol.MsgChatSend, reqBytes, reliable: true);

                var sent = (List<string>)entry.GetField("SentLog").GetValue(null);
                if (sent.Count != 1 || !sent[0].StartsWith("0:" + HeraldProtocol.MsgChatSend + ":"))
                    throw new Exception("Expected outbound RouteToWorldServer log entry, got: " + string.Join(",", sent));

                byte[] deliverBytes = HeraldProtocol.EncodeChatDeliver(new ChatDeliverMsg
                {
                    IsNotice = false,
                    Entry = new ChatEntryDto
                    {
                        MessageId = 99UL,
                        GameDay = 4,
                        GameTimeOfDay = 8.25f,
                        SenderNetId = 1u,
                        SenderName = "Server",
                        SenderRegion = (byte)ChatRegionKind.Aestrin,
                        Channel = (byte)ChatChannel.Global,
                        MediumKind = (byte)ChatMediumKind.Scroll,
                        Text = "Bound packet OK",
                    }
                });
                entry.GetMethod("DeliverInbound").Invoke(null, new object[]
                {
                    HeraldProtocol.ModGuid, 1u, HeraldProtocol.MsgChatDeliver, true, deliverBytes
                });
                if (delivered == null || delivered.Entry.Text != "Bound packet OK")
                    throw new Exception("Inbound MsgChatDeliver did not decode cleanly in bound domain");

                if (expectV2)
                {
                    if (!bridge.IsPeerCompatible(1u) || !bridge.IsPeerCompatible(7u) || bridge.IsPeerCompatible(99u))
                        throw new Exception("Bridge v2 IsPeerCompatible mismatch");
                    if (bridge.GetLocalNetId() != 5u)
                        throw new Exception("Bridge v2 GetLocalNetId mismatch");
                    if (bridge.IsWorldAuthority())
                        throw new Exception("Bridge v2 IsWorldAuthority mismatch");
                    if (!bridge.TryGetPlayerRealPos(7u, out UnityEngine.Vector3 rp, out bool placed) || !placed || Math.Abs(rp.x - 123f) > 0.01f)
                        throw new Exception("Bridge v2 TryGetPlayerRealPos mismatch");
                    if (!bridge.TryGetPlayerName(7u, out string pName) || pName != "StubCaptain")
                        throw new Exception("Bridge v2 TryGetPlayerName mismatch");
                    uint[] peers = bridge.GetSessionPeerNetIds();
                    if (peers == null || peers.Length != 2 || peers[1] != 7u)
                        throw new Exception("Bridge v2 GetSessionPeerNetIds mismatch");

                    bridge.SetInputCapture((byte)(CoopModBridge.CaptureTypingText | CoopModBridge.CaptureSuppressGameplayInput));
                    byte cap = (byte)entry.GetField("LastInputCapture").GetValue(null);
                    if (cap != (byte)(CoopModBridge.CaptureTypingText | CoopModBridge.CaptureSuppressGameplayInput))
                        throw new Exception("Bridge v2 SetInputCapture did not propagate");

                    entry.GetField("ExternalUiBlocks").SetValue(null, CoopModBridge.UiBlockModalOverlay | CoopModBridge.UiBlockWorldMenuOpen);
                    uint ext = bridge.GetExternalUiBlocks();
                    if ((ext & CoopModBridge.UiBlockModalOverlay) == 0u || (ext & CoopModBridge.UiBlockWorldMenuOpen) == 0u)
                        throw new Exception("Bridge v2 GetExternalUiBlocks mismatch");

                    bridge.ShowToast("Ahoy Toast", 3f);
                    string toast = (string)entry.GetField("LastToast").GetValue(null);
                    if (toast != "Ahoy Toast")
                        throw new Exception("Bridge v2 ShowToast did not propagate");
                }
            }
        }

        private static void CheckCoreTypeClean(TypeDefinition td)
        {
            Assert(td.BaseType == null || !td.BaseType.FullName.StartsWith("UnityEngine."),
                "Core type inherits UnityEngine: " + td.FullName);
            foreach (MethodDefinition m in td.Methods)
            {
                if (!m.HasBody) continue;
                foreach (var ins in m.Body.Instructions)
                {
                    if (ins.Operand is MemberReference mr && mr.DeclaringType != null)
                    {
                        string ns = mr.DeclaringType.Namespace ?? "";
                        Assert(!ns.StartsWith("UnityEngine") &&
                               !ns.StartsWith("BepInEx") &&
                               !ns.StartsWith("HarmonyLib") &&
                               !ns.StartsWith("Harmony"),
                            "Core method " + td.FullName + "." + m.Name + " references " + mr.DeclaringType.FullName);
                    }
                }
            }
            if (td.HasNestedTypes)
            {
                foreach (TypeDefinition nt in td.NestedTypes)
                    CheckCoreTypeClean(nt);
            }
        }

        private static TypeDefinition FindType(AssemblyDefinition asm, string fullName)
        {
            foreach (TypeDefinition t in asm.MainModule.Types)
            {
                if (t.FullName == fullName) return t;
            }
            return null;
        }

        private static TypeDefinition FindTypeBySimpleName(AssemblyDefinition asm, string name)
        {
            foreach (TypeDefinition t in asm.MainModule.Types)
            {
                if (t.Name == name) return t;
            }
            return null;
        }

        private static bool HasMethod(TypeDefinition t, string name, int paramCount)
        {
            if (t == null) return false;
            foreach (MethodDefinition m in t.Methods)
            {
                if (m.Name == name && m.Parameters.Count == paramCount)
                    return true;
            }
            return false;
        }

        private static bool HasField(TypeDefinition t, string name)
        {
            if (t == null) return false;
            foreach (FieldDefinition f in t.Fields)
            {
                if (f.Name == name) return true;
            }
            return false;
        }

        private static bool HasPropertyGetter(TypeDefinition t, string propName)
            => HasMethod(t, "get_" + propName, 0);
    }
}
