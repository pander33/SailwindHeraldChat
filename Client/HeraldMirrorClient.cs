using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ModBridge;
using UnityEngine;

namespace SailwindHeraldChat.Client
{
    // Bridge between the Unity-free grant machine, the exact locally rendered
    // reader and the existing passive native-material projection. No private
    // display bytes ever travel through the regular Herald chat transport.
    internal sealed class HeraldMirrorClient : IDisposable
    {
        private delegate bool RouteDelegate(out ulong world,out uint bubble,out uint epoch);
        private delegate bool ItemDelegate(Component item,out uint id,out int prefab,out uint revision);
        private delegate bool CustodyDelegate(Component item,out uint holder);
        private readonly CoopModBridge _bridge, _chatBridge;
        private readonly HeraldParchmentUi _ui;
        private readonly HeraldChatController _controller;
        private readonly HeraldPublicPageProjection _pages;
        private readonly ManualLogSource _log;
        private readonly HeraldMirrorSession _session;
        private RouteDelegate _route;
        private ItemDelegate _item;
        private CustodyDelegate _custody;
        private bool _registered,_disposed,_disclosure,_warned,_faulted;
        private Transform _observer;

        private sealed class Paint
        {
            internal ShipItemScroll Scroll;
            internal int InstanceId;
            internal ulong Token;
            internal uint Seq;
            internal HeraldMirroredPageTexture Baker;
            internal Texture Texture;
        }
        private readonly List<Paint> _paints=new List<Paint>(HeraldMirrorSession.MaxWatchers);

        internal HeraldMirrorClient(CoopModBridge bridge,CoopModBridge chatBridge,HeraldParchmentUi ui,
            HeraldChatController controller,HeraldPublicPageProjection pages,ManualLogSource log)
        {
            _bridge=bridge; _chatBridge=chatBridge; _ui=ui; _controller=controller; _pages=pages; _log=log;
            _session=new HeraldMirrorSession(Send,NewNonce);
            _session.WatchRetired += OnWatchRetired;
            if(bridge==null || bridge.ModId==0) return;
            try
            {
                if(!Chainloader.PluginInfos.TryGetValue("com.sailwind.coop",out var coop) || coop.Instance==null) return;
                Type entry=coop.Instance.GetType().Assembly.GetType("SailwindCoop.ModApi.CoopModApiBridgeEntry",false);
                const BindingFlags flags=BindingFlags.Public|BindingFlags.Static;
                MethodInfo route=entry?.GetMethod("TryGetHeraldMirrorRoute",flags,null,new[] {
                    typeof(ulong).MakeByRefType(),typeof(uint).MakeByRefType(),typeof(uint).MakeByRefType()},null);
                MethodInfo item=entry?.GetMethod("TryGetHeraldMirrorItem",flags,null,new[] {
                    typeof(Component),typeof(uint).MakeByRefType(),typeof(int).MakeByRefType(),typeof(uint).MakeByRefType()},null);
                MethodInfo custody=entry?.GetMethod("TryGetHeraldMirrorCustody",flags,null,new[] {
                    typeof(Component),typeof(uint).MakeByRefType()},null);
                if(route?.ReturnType!=typeof(bool) || item?.ReturnType!=typeof(bool) || custody?.ReturnType!=typeof(bool)) return;
                _route=(RouteDelegate)Delegate.CreateDelegate(typeof(RouteDelegate),route);
                _item=(ItemDelegate)Delegate.CreateDelegate(typeof(ItemDelegate),item);
                _custody=(CustodyDelegate)Delegate.CreateDelegate(typeof(CustodyDelegate),custody);
                _registered=bridge.RegisterPacketHandler(HeraldMirrorFrame.ResponseId,reliable:true,OnPacket);
                if(_registered) { bridge.SessionStarted+=OnSessionStarted; bridge.SessionEnded+=OnSessionEnded; }
            }
            catch { FailClosed(); }
        }

        private static ulong NewNonce()
        {
            byte[] bytes=new byte[8];
            using(var rng=new RNGCryptoServiceProvider()) rng.GetBytes(bytes);
            return BitConverter.ToUInt64(bytes,0);
        }

        private bool TryGetRoute(out HeraldMirrorRoute route,out uint local)
        {
            route=default; local=0;
            if(_disposed || !_registered || _route==null || _item==null || _custody==null ||
                !CoopModBridge.IsInSession || !GameState.playing || GameState.currentlyLoading) return false;
            if(!_route(out ulong world,out uint bubble,out uint epoch)) return false;
            route=new HeraldMirrorRoute(world,bubble,epoch);
            local=_bridge.GetLocalNetId();
            return route.Valid && local!=0;
        }

        private bool TryItem(ShipItemScroll scroll,out HeraldMirrorItem item)
        {
            item=default;
            if(scroll==null || !HeraldScrollCatalog.IsScroll(scroll) || _item==null || _custody==null ||
                !_item(scroll,out uint id,out int prefab,out uint revision) || !_custody(scroll,out uint holder)) return false;
            item=new HeraldMirrorItem(id,prefab,revision,holder);
            return item.Valid;
        }

        private static readonly object GroundReader=new object();
        private bool TryGetReader(out ShipItemScroll scroll,out object custody,out HeraldMirrorItem item)
        {
            scroll=_controller.CurrentMirrorReader(); custody=null; item=default;
            if(scroll==null || !TryItem(scroll,out item)) return false;
            if(_controller.IsExactLocalHeld(scroll) && item.Holder!=0 && item.Holder==_bridge.GetLocalNetId()) custody=scroll.held;
            else if(item.Holder==0 && scroll.held==null && !HeraldScrollCoopProjection.IsRemoteInHand(scroll) &&
                HeraldScrollCoopProjection.TryGetSharedGround(scroll,out bool open) && open) custody=GroundReader;
            return custody!=null;
        }

        private void RevalidateReader(float now)
        {
            if(!TryGetReader(out var scroll,out object custody,out var item)) { EndReader(); return; }
            _session.SetAuthor(scroll,custody,item,now);
        }

        private HeraldMirrorItem? CurrentWatch(object identity)
        {
            if(!_controller.MirrorWatchingEnabled || !(identity is ShipItemScroll scroll) || _observer==null || !Application.isFocused ||
                GameState.sleeping || GameState.inBed!=null || BoatCamera.on || GameState.currentShipyard!=null ||
                Time.timeScale<=0f || GameState.inCursorMenu || CoopRuntimeInterop.IsExternalCoopUiBlockingContinue() ||
                !_pages.IsVisibleMirrorCandidate(scroll,_observer.position,_controller,_controller.NativePageForCoopProjection) ||
                !TryItem(scroll,out var item) || item.Holder!=0 && item.Holder==_bridge.GetLocalNetId()) return null;
            return item;
        }

        private bool LiveRoute(float now)
        {
            bool valid=TryGetRoute(out var route,out uint local);
            if(!valid || _faulted || !_controller.MirrorEnabled || !_controller.CanUseHeraldInCurrentMode() || !Application.isFocused)
            {
                _session.Clear(valid && _session.MatchesRoute(route,local));
                SetDisclosure(false);
                _observer=null;
                return false;
            }
            _session.SetRoute(route,local,now);
            return true;
        }

        private bool Refresh(float now)
        {
            if(!LiveRoute(now)) return false;
            _observer=CoopRuntimeInterop.ResolveLocalObserverTransform(_chatBridge);
            RevalidateReader(now);
            _session.PruneWatches(CurrentWatch);
            _session.Pump(now);
            return true;
        }

        internal void Tick(float now)
        {
            if(_disposed) return;
            try
            {
                if(!Refresh(now)) return;
                bool disclosure=_session.MayCapture(now);
                SetDisclosure(disclosure);
                // Only a cached validity check after a real publication. No
                // serialization or extra render, and no extra network frame
                // between capture slots. A lost page withdraws immediately.
                if(disclosure && _session.HasPublishedFrame &&
                    _session.StopIfCaptureLost(_ui.TryCaptureVisiblePage(out _)))
                { SetDisclosure(false); return; }
                if(disclosure) _session.TryPublish(now,Capture);
            }
            catch { FailClosed(); }
        }

        private byte[] Capture()
        {
            // SetMirrorDisclosure clears prior capture until the warning has
            // itself been rendered into the visible display list.
            // A callback between Refresh and capture may replace a page,
            // hand or actual effective texture; withdraw immediately.
            if(!_disclosure || !TryGetReader(out var scroll,out object custody,out var item) ||
                !_session.CanCaptureExact(scroll,custody,item,Time.unscaledTime))
            { EndReader(); return null; }
            if(_ui.TryCaptureVisiblePage(out byte[] body)) return body;
            // Do not renew/leave a previously published private display if
            // the newly rendered page is no longer representable.
            if(_session.HasPublishedFrame) EndReader();
            return null;
        }

        private void SetDisclosure(bool enabled)
        {
            if(_disclosure==enabled) return;
            if(!enabled) _disclosure=false;
            _ui.SetMirrorDisclosure(enabled);
            _disclosure=enabled;
        }

        private void Send(HeraldMirrorFrame f)
        {
            if(_disposed || !_registered || _bridge==null) return;
            _bridge.SendPacket(CoopModBridge.RouteToWorldServer,HeraldMirrorFrame.RequestId,f.Pack(),reliable:true);
        }

        private void OnPacket(uint sender,ushort messageId,bool reliable,byte[] payload)
        {
            if(_disposed || !_registered || sender!=1 || messageId!=HeraldMirrorFrame.ResponseId || !reliable) return;
            try
            {
                if(!HeraldMirrorFrame.TryReadResponse(payload,out var frame)) return;
                float now=Time.unscaledTime;
                // Do not admit a delayed packet while an object, route, hand
                // or visibility has already changed before the next Update.
                if(!Refresh(now)) return;
                bool accepted=_session.Receive(frame,now,Decode);
                if(!_session.MayCapture(now)) SetDisclosure(false);
                if(accepted && frame.Kind==HeraldMirrorKind.Snapshot &&
                    _session.TryGetWatchIdentity(frame.Item.Id,out object identity) && identity is ShipItemScroll scroll)
                    _pages.ApplyMirrorFrame(scroll,_chatBridge,_controller,_controller.NativePageForCoopProjection);
            }
            catch { FailClosed(); }
        }

        private static object Decode(byte[] body)
            => HeraldViewDisplayList.TryDecode(body,out var list) ? list : null;

        internal void BeginWatchScan() => _session.BeginWatchScan();

        internal void ObserveVisible(ShipItemScroll scroll)
        {
            if(_disposed || !_session.Ready) return;
            try
            {
                HeraldMirrorItem? item=CurrentWatch(scroll);
                if(item.HasValue) _session.MarkWatch(scroll,item.Value,Time.unscaledTime);
            }
            catch { FailClosed(); }
        }

        internal void EndWatchScan()
        {
            try { _session.EndWatchScan(); } catch { FailClosed(); }
        }

        internal void RemoveWatch(ShipItemScroll scroll)
        {
            if(ReferenceEquals(scroll,null)) return;
            try { _session.RemoveWatch(scroll); } catch { FailClosed(); }
        }

        internal bool TryGetMirrorTexture(ShipItemScroll scroll,out Texture texture,bool allowBake=true)
        {
            texture=null;
            if(_disposed) return false;
            try
            {
                if(!LiveRoute(Time.unscaledTime)) return false;
                _observer=CoopRuntimeInterop.ResolveLocalObserverTransform(_chatBridge);
                HeraldMirrorItem? item=CurrentWatch(scroll);
                // Direct native repaint can beat the next Update. Retire
                // exact invalid custody/range immediately rather than just
                // skipping the old material on this frame.
                if(!_session.RevalidateWatch(scroll,item,Time.unscaledTime) || !item.HasValue ||
                    !_session.TryGetView(scroll,item.Value,Time.unscaledTime,
                    out object display,out ulong token,out uint seq) || !(display is HeraldViewDisplayList list))
                    return false;
                Paint p=null;
                for(int i=0;i<_paints.Count;i++)
                    if(ReferenceEquals(_paints[i].Scroll,scroll)) { p=_paints[i]; break; }
                if(p!=null && p.Token!=token) { DestroyPaint(p); p=null; }
                if(p==null)
                {
                    if(!allowBake || _paints.Count>=HeraldMirrorSession.MaxWatchers) return false;
                    p=new Paint { Scroll=scroll,InstanceId=scroll.GetInstanceID(),Token=token,Baker=new HeraldMirroredPageTexture(_ui) };
                    _paints.Add(p);
                }
                if(p.Seq!=seq || p.Texture==null || p.Texture is RenderTexture rt && !rt.IsCreated())
                {
                    if(!allowBake) return false;
                    Texture previous=p.Texture;
                    if(previous is RenderTexture lost && !lost.IsCreated())
                        _pages.ReleaseMirroredLease(p.InstanceId,p.Scroll,previous);
                    Texture rendered=p.Baker.EnsureRendered(list);
                    if(rendered==null)
                    {
                        // Retain the old reference for exact material release
                        // even if the baker just destroyed its native RT.
                        DestroyPaint(p); RemoveWatch(scroll); return false;
                    }
                    if(!ReferenceEquals(previous,rendered))
                        _pages.ReleaseMirroredLease(p.InstanceId,p.Scroll,previous);
                    p.Texture=rendered;
                    p.Seq=seq;
                }
                // Baking can trigger callbacks and a local reader/route change.
                bool live=LiveRoute(Time.unscaledTime);
                HeraldMirrorItem? after=live?CurrentWatch(scroll):null;
                if(p.Texture==null || !after.HasValue ||
                    !_session.TryGetView(scroll,after.Value,Time.unscaledTime,out _,out ulong currentToken,out uint currentSeq) ||
                    currentToken!=token || currentSeq!=seq || !_paints.Contains(p))
                {
                    DestroyPaint(p);
                    RemoveWatch(scroll);
                    return false;
                }
                texture=p.Texture;
                return true;
            }
            catch { RemoveWatch(scroll); return false; }
        }

        private void DestroyPaint(Paint paint)
        {
            if(!_paints.Remove(paint)) return;
            // Release native material before destroying the texture occupying it.
            try { _pages.ReleaseMirroredLease(paint.InstanceId,paint.Scroll,paint.Texture); }
            finally
            {
                try { paint.Baker?.Dispose(); } catch { }
                paint.Texture=null;
            }
        }

        private void OnWatchRetired(object identity)
        {
            for(int i=_paints.Count-1;i>=0;i--)
                if(ReferenceEquals(_paints[i].Scroll,identity)) DestroyPaint(_paints[i]);
        }

        internal void EndReader()
        {
            try { _session.EndAuthor(); SetDisclosure(false); }
            catch { FailClosed(); }
        }

        private void OnSessionStarted(byte topology,uint net,Guid player,bool leader,bool authority)
        { Clear(false); _faulted=false; }
        private void OnSessionEnded(string reason) => Clear(false);

        internal void Clear(bool notifyCurrent=true)
        {
            try
            {
                // A departed route must never receive old End/Unwatch tokens.
                _session.ClearWithRouteWitness(notifyCurrent,() =>
                    TryGetRoute(out var route,out uint local) && _session.MatchesRoute(route,local));
            }
            finally
            {
                for(int i=_paints.Count-1;i>=0;i--) DestroyPaint(_paints[i]);
                _observer=null;
                SetDisclosure(false);
            }
        }

        private void FailClosed()
        {
            _faulted=true;
            try { Clear(false); } catch { }
            if(!_warned) { _warned=true; _log?.LogWarning("[HeraldChat] Nearby page mirror unavailable; using public page fallback."); }
        }

        public void Dispose()
        {
            if(_disposed) return;
            try { Clear(true); }
            finally
            {
                _disposed=true;
                _session.WatchRetired-=OnWatchRetired;
                if(_registered && _bridge!=null)
                { _bridge.SessionStarted-=OnSessionStarted; _bridge.SessionEnded-=OnSessionEnded; }
            }
        }
    }
}
