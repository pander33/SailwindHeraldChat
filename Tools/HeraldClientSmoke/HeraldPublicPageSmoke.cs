using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using SailwindHeraldChat.Core;

namespace HeraldClientSmoke
{
    internal static class HeraldPublicPageSmoke
    {
        private static void Check(bool value, string reason)
        {
            if (!value) throw new Exception("Public Herald page: " + reason);
        }

        private static ChatEntryDto Entry(ulong id, ChatChannel channel, string text) => new ChatEntryDto {
            MessageId = id, Channel = (byte)channel, SenderName = "Sailor", SenderNetId = 12,
            SenderRegion = (byte)ChatRegionKind.Aestrin, GameDay = 3, GameTimeOfDay = 12.5f, Text = text
        };

        internal static void Run()
        {
            var model = new HeraldChatModel();
            var body = typeof(HeraldChatModel).GetMethod("BuildPublicFeedText", BindingFlags.Public | BindingFlags.Instance);
            var generation = typeof(HeraldChatModel).GetProperty("PublicFeedRevision", BindingFlags.Public | BindingFlags.Instance);
            Check(body != null && generation != null, "missing observer-only public feed and revision");
            string Text(int lines = 18) => (string)body.Invoke(model, new object[] { 48, lines });
            ulong Revision() => (ulong)generation.GetValue(model, null);
            model.ApplyHistory(true, (byte)(ChatPolicyFlags.ShowSenderRegion | ChatPolicyFlags.AllowCrewChannel), 4, 240,
                new[] { Entry(1, ChatChannel.Global, "WORLD-DISPATCH"), Entry(2, ChatChannel.Crew, "SECRET-CREW"),
                    Entry(3, ChatChannel.Region, "REGION-DISPATCH"), Entry(4, ChatChannel.System, "SYSTEM-PRIVATE"),
                    Entry(0, ChatChannel.Global, "INVALID-ZERO-ID") }, false);
            ulong before = Revision();
            model.BeginCompose(); model.Paste("DRAFT-PRIVATE");
            model.ApplyIncoming(true, Entry(0, ChatChannel.System, "NOTICE-PRIVATE"), 1, false, 1);
            int unread = model.UnreadCount;
            string feed = Text();
            Check(feed.Contains("WORLD-DISPATCH") && feed.Contains("REGION-DISPATCH") &&
                !feed.Contains("SECRET-CREW") && !feed.Contains("SYSTEM-PRIVATE") && !feed.Contains("DRAFT-PRIVATE") &&
                !feed.Contains("NOTICE-PRIVATE") && !feed.Contains("INVALID-ZERO-ID"), "only accepted observer Global/Region reach the passive feed");
            Check(Revision() == before && model.UnreadCount == unread && model.DraftText == "DRAFT-PRIVATE",
                "observer read must not change draft, unread, or feed revision for private activity");
            model.ApplyIncoming(false, Entry(5, ChatChannel.Crew, "OTHER-PRIVATE"), 1, false, 1);
            Check(Revision() == before && Text() == feed, "private Crew entry dirtied public cache");
            model.ApplyIncoming(false, Entry(6, ChatChannel.Global, "NEW-PUBLIC"), 1, false, 1);
            Check(Revision() != before && Text().Contains("NEW-PUBLIC"), "new public dispatch must update cached feed");
            ulong after = Revision();
            model.ApplyHistory(true, 0, 6, 240, new[] { Entry(6, ChatChannel.Region, "REPLACED-HISTORY") }, false);
            Check(after != Revision() && Text().Contains("REPLACED-HISTORY") && !Text().Contains("NEW-PUBLIC"),
                "same latest ID history replacement must invalidate old visible material");
            model.Reset();
            Check(!Text().Contains("REPLACED-HISTORY"), "reset cannot reveal a previous session");
            model.ApplyHistory(true, 0, 12, 240, Enumerable.Range(1,12).Select(i => Entry((ulong)i,ChatChannel.Global,"P"+i)).ToArray(), false);
            Check(Text(3).Split('\n').Length <= 3 && Text(3).Contains("P12"), "bounded page retains newest dispatches");
            ulong backfillBefore = Revision();
            model.MergePeerMeshHistory(new[] { Entry(9, ChatChannel.Region, "DUPLICATE-9"),
                Entry(0, ChatChannel.Global, "INVALID-BACKFILL") }, false);
            Check(Revision() == backfillBefore, "duplicate or invalid history did not change the public feed");
            model.ApplyHistory(true, 0, 100, 240, new[] { Entry(100, ChatChannel.Global, "LAST-100") }, false);
            backfillBefore = Revision();
            model.MergePeerMeshHistory(new[] { Entry(99, ChatChannel.Region,"BACKFILLED-99") }, false);
            Check(Revision() != backfillBefore && model.LatestMessageId == 100 && Text().Contains("BACKFILLED-99"),
                "public backfill at the same latest ID invalidates render cache");
            model.ApplyHistory(true, 0, 120, 240, Enumerable.Range(1,120).Select(i =>
                Entry((ulong)i, i==1 ? ChatChannel.Global : ChatChannel.Crew, i==1 ? "EVICTED-PUBLIC" : "CREW")).ToArray(), false);
            backfillBefore = Revision();
            model.ApplyIncoming(false, Entry(121, ChatChannel.Crew,"ANOTHER-CREW"), 1, false, 1);
            Check(Revision() != backfillBefore && !Text().Contains("EVICTED-PUBLIC"), "private activity that evicts a public row invalidates cache");
            Console.WriteLine("  [PASS] observer feed privacy, cache revision, latest bounds and reset");

            var policy = typeof(HeraldChatModel).Assembly.GetType("SailwindHeraldChat.Core.HeraldPublicPagePolicy");
            var canBorrow = policy?.GetMethod("CanBorrowMaterial", BindingFlags.NonPublic | BindingFlags.Static);
            var ownsTexture = policy?.GetMethod("OwnsObserverTexture", BindingFlags.NonPublic | BindingFlags.Static);
            var mayBake = policy?.GetMethod("MayBake", BindingFlags.NonPublic | BindingFlags.Static);
            Check(canBorrow != null && ownsTexture != null && mayBake != null, "missing material ownership policy");
            bool Borrow(object recordedPage, object page, object recordedMat, object mat, bool foreign) =>
                (bool)canBorrow.Invoke(null, new object[] { recordedPage, page, recordedMat, mat, foreign });
            bool Owns(object issued, object actual) => (bool)ownsTexture.Invoke(null, new object[] { issued, actual });
            object pageA = new object(), pageB = new object(), matA = new object(), matB = new object();
            object baseTexture = new object(), publicTexture = new object(), foreignTexture = new object(), foreignMat = new object();
            object texA = baseTexture, texB = baseTexture;
            Check(Borrow(pageA,pageA,matA,matA,false) && Borrow(pageB,pageB,matB,matB,false) &&
                !Borrow(pageA,pageB,matA,matB,false) && !Borrow(pageA,pageA,matA,foreignMat,false) &&
                !Borrow(pageA,pageA,matA,matA,true), "only exact recorded individual material can be borrowed; foreign overrides win");
            if (Borrow(pageA,pageA,matA,matA,false)) texA = publicTexture;
            Check(ReferenceEquals(texB, baseTexture), "another scroll sharing original texture must stay native");
            if (Owns(publicTexture,texA)) texA = baseTexture;
            Check(ReferenceEquals(texA,baseTexture), "closed lease restores native texture");
            texA = foreignTexture;
            if (Owns(publicTexture,texA)) texA = baseTexture;
            Check(ReferenceEquals(texA,foreignTexture), "foreign texture replacement must never be restored or cleared");
            Check(!(bool)mayBake.Invoke(null,new object[]{false}) && (bool)mayBake.Invoke(null,new object[]{true}),
                "hidden cached leases do not authorize a render");
            Console.WriteLine("  [PASS] two exact native page instances, material replacement, close and hidden render fence");


            using (var asm = AssemblyDefinition.ReadAssembly(typeof(HeraldChatModel).Assembly.Location))
            {
                var projection = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldPublicPageProjection");
                var baker = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldPublicPageTexture");
                var controller = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldChatController");
                Check(projection != null && baker != null && controller != null, "missing actual passive observer renderer");
                MethodDefinition Method(TypeDefinition t, string n) => t.Methods.Single(m => m.Name == n);
                bool Calls(MethodDefinition m, string n) => m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference c && c.Name == n);
                bool AnyCall(TypeDefinition t, Func<MethodReference,bool> f) => t.Methods.Where(m => m.HasBody)
                    .SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference c && f(c));
                Check(Calls(Method(controller,"Tick"),"TickPublicPages") && Calls(Method(controller,"Clear"),"Clear") &&
                      Calls(Method(controller,"TryPresentNativePage"),"Release"), "regular tick, reset, and local reader handoff must be wired");
                var bind = Method(controller,"TryPresentNativePage").Body.Instructions.ToList();
                Check(bind.FindIndex(i=>i.Operand is MethodReference c && c.Name=="Release") <
                      bind.FindIndex(i=>i.Operand is MethodReference c && c.Name=="Bind"), "release observer block before reader's lease");
                var catalog = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldScrollCatalog");
                var marker = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldScrollMarker");
                Check(Calls(Method(catalog,"ConfigureNative"),"get_material") &&
                      marker.Fields.Any(f=>f.Name=="NativePageMaterial" && f.IsNotSerialized) &&
                      marker.Fields.Any(f=>f.Name=="NativePageRenderer" && f.IsNotSerialized),
                    "only live catalog initialization may prove and record a native instance");
                Check(AnyCall(projection,c=>c.Name=="SnapshotRelevant") && !AnyCall(projection,c=>c.Name.StartsWith("FindObjectsOfType")) &&
                      AnyCall(projection,c=>c.Name=="set_mainTexture") && !AnyCall(projection,c=>c.Name=="SetPropertyBlock" ||
                        c.Name=="get_material" || c.Name=="set_sharedMaterial" || c.Name=="set_sharedMesh" ||
                        c.Name=="set_enabled" || c.Name=="SendPacket"),
                    "observer may lease only exact native material property, never clone, alter opaque MPB/geometry or wire");
                Check(Calls(Method(controller,"ReleaseObserverPage"),"Release") &&
                      Calls(Method(controller,"ReapplyObserverPage"),"ReapplyExisting") &&
                      Calls(Method(projection,"TryGetBorrowableMaterial"),"CanBorrowMaterial") &&
                      Calls(Method(projection,"HasForeignTextureOverride"),"GetTexture") &&
                      Calls(Method(projection,"ReleaseLease"),"OwnsObserverTexture") && Calls(Method(projection,"ReleaseLease"),"set_mainTexture"),
                    "exact property restore and local/foreign ownership fences are wired");
                Check(Calls(Method(projection,"Tick"),"MayBake") && Calls(Method(projection,"Tick"),"EnsureRendered") &&
                      Calls(Method(projection,"ReapplyExisting"),"TryBind") && !Calls(Method(projection,"ReapplyExisting"),"EnsureRendered") &&
                      !Calls(Method(projection,"ReapplyExisting"),"SnapshotRelevant"),
                    "hidden pages never bake and the accepted native repaint repairs only one cached existing page");
                var handoff = projection.Methods.SingleOrDefault(m => m.Name == "RestoreAfterReader");
                var releaseReader = controller.Methods.SingleOrDefault(m => m.Name == "RestoreObserverAfterReader");
                Check(handoff != null && releaseReader != null, "missing same-frame reader-to-observer handoff");
                var handoffCalls = handoff.Body.Instructions.ToList();
                int eligibleBefore = handoffCalls.FindIndex(i => i.Operand is MethodReference c && c.Name == "TryGetEligiblePage");
                int visibilityBefore = handoffCalls.FindIndex(i => i.Operand is MethodReference c && c.Name == "MayBake");
                int render = handoffCalls.FindIndex(i => i.Operand is MethodReference c && c.Name == "EnsureRendered");
                int eligibleAfter = handoffCalls.FindIndex(Math.Max(0, render + 1), i => i.Operand is MethodReference c && c.Name == "TryGetEligiblePage");
                int bindAfter = handoffCalls.FindIndex(Math.Max(0, render + 1), i => i.Operand is MethodReference c && c.Name == "TryBind");
                Check(eligibleBefore >= 0 && visibilityBefore > eligibleBefore && render > visibilityBefore &&
                      eligibleAfter > render && bindAfter > eligibleAfter && Calls(handoff, "TryGetBorrowableMaterial") &&
                      Calls(handoff, "Clear") && !Calls(handoff, "SnapshotRelevant"),
                    "same-frame handoff must recheck exact identity, eligibility and visibility around public bake, failing to static fallback without scanning");
                Check(Calls(releaseReader, "RestoreAfterReader") && Calls(releaseReader, "TryGetSharedGround") &&
                      !Calls(releaseReader, "Bind") && !Calls(releaseReader, "get_PageTexture"),
                    "reader release transfers to public observer only for accepted open shared ground");
                Check(handoffCalls.Count(i => i.Operand is MethodReference c && c.Name == "IsAcceptedOpenGround") == 2 &&
                      Calls(Method(projection, "IsAcceptedOpenGround"), "TryGetSharedGround") &&
                      Calls(Method(projection, "IsAcceptedOpenGround"), "IsRemoteInHand") &&
                      Calls(Method(projection, "TryGetEligiblePage"), "IsBoundTo") &&
                      Calls(Method(projection, "TryGetEligiblePage"), "IsExactLocalHeld") &&
                      handoffCalls.Count(i => i.Operand is MethodReference c && c.Name == "MayBake") == 2,
                    "private reader, held/retired/hidden or closed shared pages cannot borrow a new observer texture");
                Check(!Calls(handoff, "get_PageTexture") && !Calls(handoff, "SetPropertyBlock") &&
                      Calls(handoff, "ReleaseId"),
                    "ineligible or failed handoff never copies or writes any reader texture");
                var fallback = asm.MainModule.Resources.OfType<EmbeddedResource>().SingleOrDefault(r => r.Name == "SailwindHeraldChat.HeraldFallback.png");
                Check(fallback != null && fallback.GetResourceData().Length >= 4096,
                    "fallback must be an embedded designed page rather than a 1x1 blank texture");
                var fallbackBytes = fallback.GetResourceData();
                Check(fallbackBytes.Take(8).SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }) &&
                      fallbackBytes[16] == 0 && fallbackBytes[17] == 0 && fallbackBytes[18] == 2 && fallbackBytes[19] == 128 &&
                      fallbackBytes[20] == 0 && fallbackBytes[21] == 0 && fallbackBytes[22] == 2 && fallbackBytes[23] == 128,
                    "static parchment has a real 640×640 PNG with typography");
                Check(Calls(Method(catalog, "PrepareDirectory"), "CreateFallbackPaper") &&
                      Calls(Method(catalog, "CreateFallbackPaper"), "LoadImage") && !Calls(Method(catalog, "PrepareDirectory"), "SetPixel"),
                    "the catalog's existing native paper identity must use the static fallback image without creating a blank sheet");

                var coopProjection = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldScrollCoopProjection");
                var patch = Method(coopProjection, "TryInstall").Body.Instructions.ToList();
                int native = patch.FindIndex(i => Equals(i.Operand, "ApplyNativeScroll"));
                int afterNative = patch.FindIndex(i => Equals(i.Operand, "AfterNativeScroll"));
                int patchCall = patch.FindIndex(Math.Max(0, afterNative + 1), i => i.Operand is MethodReference c && c.Name == "Patch");
                Check(native >= 0 && afterNative > native && patchCall > afterNative &&
                      Calls(Method(coopProjection,"AfterNativeScroll"),"ReapplyObserverPage") &&
                      Calls(Method(coopProjection,"AfterNativeScroll"),"ReleaseObserverPage"),
                    "the exact native-scroll postfix, including delayed native load, must synchronously restore cached open texture or retire closed lease");
                Check(AnyCall(baker,c=>c.Name=="BuildPublicFeedText") && AnyCall(baker,c=>c.Name=="Render") &&
                      !AnyCall(baker,c=>c.DeclaringType.Name=="HeraldParchmentUi" || c.DeclaringType.Name=="HeraldInputField" || c.Name=="SendPacket"),
                    "bake only public model content with separate passive texture, never local reader screen or network");
            }
            Console.WriteLine("  [PASS] observer renderer actual lifecycle and isolated texture-only wiring");
        }
    }
}
