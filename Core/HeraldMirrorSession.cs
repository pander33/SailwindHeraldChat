#nullable disable
using System;
using System.Collections.Generic;

namespace SailwindHeraldChat.Core
{
    // Unity-free local lease state machine. The caller must supply the live
    // authenticated route and exact native item/reader or visible watcher.
    // Send and decode are injected; no chat data is persisted or logged.
    public sealed class HeraldMirrorSession
    {
        public const int MaxWatchers=8;
        private const float ProbeRetry=1f, RequestRetry=.75f, GrantRefresh=1.25f, TouchInterval=.75f, LeaseSeconds=2.5f, CaptureInterval=.2f;

        private sealed class Lease
        {
            internal object Identity, Custody, View;
            internal HeraldMirrorItem Item;
            internal uint Intent, Life, Actor, LastSeq, Scan;
            internal ulong Token;
            internal float NextRequest, NextTouch, Until;
            internal bool Demand;
        }

        private readonly Action<HeraldMirrorFrame> _send;
        private readonly Func<ulong> _nonceFactory;
        private readonly Dictionary<uint,Lease> _watches=new Dictionary<uint,Lease>();
        private readonly List<uint> _scratch=new List<uint>(MaxWatchers);
        private Lease _author;
        private HeraldMirrorRoute _route;
        private uint _local, _nextIntent, _nextSnapshot, _scan;
        private ulong _nonce, _challenge;
        private float _nextProbe, _nextCapture;
        private byte[] _lastBody;

        public event Action<object> WatchRetired;
        public HeraldMirrorSession(Action<HeraldMirrorFrame> send,Func<ulong> nonceFactory)
        { _send=send ?? throw new ArgumentNullException(nameof(send)); _nonceFactory=nonceFactory ?? throw new ArgumentNullException(nameof(nonceFactory)); }
        public bool Ready => _route.Valid && _local!=0 && _challenge!=0;
        public bool MatchesRoute(HeraldMirrorRoute route,uint local) => _route.Valid && _route.Matches(route) && _local==local;
        public bool HasPublishedFrame => _lastBody!=null;
        // A structural/render failure between 5Hz capture slots must not keep
        // the previously published private display alive on the server.
        public bool StopIfCaptureLost(bool cachedPayloadAvailable)
        {
            if(cachedPayloadAvailable || _lastBody==null) return false;
            EndAuthor();
            return true;
        }
        public bool MayCapture(float now) => Ready && _author!=null && _author.Token!=0 && _author.Demand && now<_author.Until;
        public bool CanCaptureExact(object identity,object custody,HeraldMirrorItem item,float now)
            => MayCapture(now) && ReferenceEquals(_author.Identity,identity) &&
               ReferenceEquals(_author.Custody,custody) && _author.Item.SameCustody(item);

        // A live RenderTexture alone does not prove that the renderer samples
        // it. Foreign indexed or renderer-wide overrides defeat authorship.
        // Reference identities survive a Unity component's fake-null state.
        // Never retire a replacement item/material/texture on a recycled ID.
        public static bool MatchesRetiringMaterialLease(int capturedId,int leaseId,object capturedItem,object leasedItem,
            object capturedTexture,object leasedTexture,bool isMirror)
            => isMirror && capturedId==leaseId && !ReferenceEquals(capturedItem,null) &&
               ReferenceEquals(capturedItem,leasedItem) && !ReferenceEquals(capturedTexture,null) &&
               ReferenceEquals(capturedTexture,leasedTexture);

        public static bool IsEffectiveTexture(bool indexed,bool indexedOwned,bool indexSamplesTexture,
            bool otherOverride,bool sameMaterial,bool materialSamplesTexture)
            => sameMaterial && (indexed ? indexedOwned && indexSamplesTexture : !otherOverride && materialSamplesTexture);

        public void ClearWithRouteWitness(bool notifyCurrent,Func<bool> current)
        {
            bool notify=false;
            try { if(notifyCurrent && current!=null) notify=current(); }
            catch { }
            finally { Clear(notify); }
        }

        public void SetRoute(HeraldMirrorRoute route,uint local,float now)
        {
            if(!route.Valid || local==0)
            {
                if(_route.Valid || _author!=null || _watches.Count!=0) Clear(false);
                return;
            }
            if(_route.Matches(route) && _local==local) return;
            Clear(false);
            _route=route; _local=local; _nonce=_nonceFactory(); _nextProbe=now;
            // A failed nonce supplier must not make an old Ready reusable.
            if(_nonce==0) Clear(false);
        }

        public void Clear(bool notifyCurrent)
        {
            EndAuthor(notifyCurrent);
            _scratch.Clear();
            foreach(uint id in _watches.Keys) _scratch.Add(id);
            foreach(uint id in _scratch) RetireWatch(id,notifyCurrent);
            _scratch.Clear();
            _route=default; _local=0; _nonce=_challenge=0; _nextIntent=_nextSnapshot=_scan=0;
            _nextProbe=_nextCapture=0; _lastBody=null;
        }

        private uint NextIntent()
        {
            // Never reuse a pending request ID on a route.
            if(_nextIntent==uint.MaxValue) return 0;
            return ++_nextIntent;
        }

        private HeraldMirrorFrame Frame(HeraldMirrorKind kind,Lease l,uint seq=0,byte[] body=null)
            => new HeraldMirrorFrame { Kind=kind, Route=_route, Challenge=_challenge,
                Item=l.Item, Life=l.Life, Token=l.Token, Seq=seq, Body=body??Array.Empty<byte>() };

        private void Emit(HeraldMirrorKind kind,Lease l,uint seq=0,byte[] body=null)
        {
            if(Ready) _send(Frame(kind,l,seq,body));
        }

        public void SetAuthor(object identity,object custody,HeraldMirrorItem item,float now)
        {
            if(identity==null || custody==null || !item.Valid || !_route.Valid ||
                item.Holder!=0 && item.Holder!=_local) { EndAuthor(); return; }
            if(_author!=null && ReferenceEquals(_author.Identity,identity) &&
                ReferenceEquals(_author.Custody,custody) && _author.Item.SameCustody(item))
            { _author.Item=item; return; }
            EndAuthor();
            uint intent=NextIntent(); if(intent==0) return;
            _author=new Lease { Identity=identity,Custody=custody,Item=item,Intent=intent,NextRequest=now };
        }

        public void EndAuthor(bool notifyCurrent=true)
        {
            Lease old=_author;
            _author=null; _lastBody=null;
            if(notifyCurrent && old!=null && old.Token!=0)
                try { Emit(HeraldMirrorKind.End,old); } catch { } // local teardown cannot depend on delivery
        }

        public void BeginWatchScan()
        {
            if(++_scan==0)
            {
                foreach(var l in _watches.Values) l.Scan=0;
                _scan=1;
            }
        }

        public void MarkWatch(object identity,HeraldMirrorItem item,float now)
        {
            if(!Ready || identity==null || !item.Valid || item.Holder!=0 && item.Holder==_local) return;
            if(_watches.TryGetValue(item.Id,out var prior))
            {
                if(ReferenceEquals(prior.Identity,identity) && prior.Item.SameCustody(item))
                { prior.Item=item; prior.Scan=_scan; return; }
                RetireWatch(item.Id,true);
            }
            if(_watches.Count>=MaxWatchers) return;
            uint intent=NextIntent(); if(intent==0) return;
            _watches.Add(item.Id,new Lease { Identity=identity,Item=item,Intent=intent,Scan=_scan,NextRequest=now });
        }

        public void EndWatchScan()
        {
            _scratch.Clear();
            foreach(var pair in _watches) if(pair.Value.Scan!=_scan) _scratch.Add(pair.Key);
            foreach(uint id in _scratch) RetireWatch(id,true);
            _scratch.Clear();
        }

        // Revalidate at every frame/receipt, without discovering global items.
        public void PruneWatches(Func<object,HeraldMirrorItem?> current)
        {
            if(current==null) return;
            _scratch.Clear();
            foreach(var pair in _watches)
            {
                HeraldMirrorItem? item=current(pair.Value.Identity);
                if(!item.HasValue || !item.Value.Valid || !pair.Value.Item.SameCustody(item.Value)) _scratch.Add(pair.Key);
                else pair.Value.Item=item.Value;
            }
            foreach(uint id in _scratch) RetireWatch(id,true);
            _scratch.Clear();
        }

        public bool RevalidateWatch(object identity,HeraldMirrorItem? current,float now)
        {
            uint id=0; Lease watch=null;
            foreach(var pair in _watches)
                if(ReferenceEquals(pair.Value.Identity,identity)) { id=pair.Key; watch=pair.Value; break; }
            if(watch==null) return false;
            if(!current.HasValue || !current.Value.Valid || !watch.Item.SameCustody(current.Value) ||
                watch.Token!=0 && now>=watch.Until)
            { RetireWatch(id,true); return false; }
            watch.Item=current.Value;
            return true;
        }

        public void RemoveWatch(object identity)
        {
            uint remove=0;
            foreach(var pair in _watches) if(ReferenceEquals(pair.Value.Identity,identity)) { remove=pair.Key; break; }
            if(remove!=0) RetireWatch(remove,true);
        }

        private void RetireWatch(uint id,bool notifyCurrent)
        {
            if(!_watches.TryGetValue(id,out var old)) return;
            _watches.Remove(id); old.View=null;
            // Immediate local texture/cache removal takes priority over wire.
            try { WatchRetired?.Invoke(old.Identity); } catch { }
            if(notifyCurrent && old.Token!=0)
                try { Emit(HeraldMirrorKind.Unwatch,old); } catch { }
        }

        private void Request(Lease l,HeraldMirrorKind kind,float now)
        {
            // Begin/Watch always have zero physical token/life and the exact
            // latest accepted item revision. Refresh is idempotent on a lease.
            var f=Frame(kind,l,l.Intent); f.Token=0; f.Life=0;
            l.NextRequest=now+(l.Token==0?RequestRetry:GrantRefresh);
            _send(f);
        }

        private void PumpLease(Lease l,HeraldMirrorKind kind,float now)
        {
            if(now>=l.NextRequest) Request(l,kind,now);
            if(l.Token!=0 && now>=l.NextTouch)
            { l.NextTouch=now+TouchInterval; Emit(HeraldMirrorKind.Touch,l); }
        }

        public void Pump(float now)
        {
            if(!_route.Valid || _nonce==0) return;
            if(!Ready)
            {
                if(now>=_nextProbe)
                { _nextProbe=now+ProbeRetry; _send(new HeraldMirrorFrame { Kind=HeraldMirrorKind.Probe,Challenge=_nonce }); }
                return;
            }
            if(_author!=null)
            {
                if(_author.Token!=0 && now>=_author.Until) EndAuthor();
                else PumpLease(_author,HeraldMirrorKind.Begin,now);
            }
            _scratch.Clear();
            foreach(var pair in _watches)
            {
                var l=pair.Value;
                if(l.Token!=0 && now>=l.Until) _scratch.Add(pair.Key);
                else PumpLease(l,HeraldMirrorKind.Watch,now);
            }
            foreach(uint id in _scratch) RetireWatch(id,true);
            _scratch.Clear();
        }

        private static bool SamePhysical(Lease l,HeraldMirrorFrame f)
            => l!=null && l.Item.SameItem(f.Item) && l.Item.AllowsActor(f.Actor) && l.Token!=0 && l.Token==f.Token && l.Life==f.Life && l.Actor==f.Actor;

        private bool ApplyGrant(Lease l,HeraldMirrorFrame f,bool author,float now)
        {
            if(l==null || !l.Item.SameItem(f.Item) || l.Intent!=f.Seq || f.Token==0 || f.Life==0 ||
                !l.Item.AllowsActor(f.Actor) || (author ? f.Actor!=_local : f.Actor==_local)) return false;
            if(l.Token!=0 && (f.Token<l.Token || l.Token==f.Token &&
                (l.Life!=f.Life || l.Actor!=f.Actor))) return false;
            if(l.Token!=f.Token)
            {
                bool retireView=!author && l.Token!=0;
                l.View=null; l.LastSeq=0; l.Demand=false;
                if(author) _lastBody=null;
                l.Token=f.Token; l.Life=f.Life; l.Actor=f.Actor;
                if(retireView) try { WatchRetired?.Invoke(l.Identity); } catch { }
            }
            l.Until=now+LeaseSeconds; l.NextTouch=now+TouchInterval; l.NextRequest=now+GrantRefresh;
            return true;
        }

        private void RetireAbandonedGrant(HeraldMirrorFrame f,HeraldMirrorKind kind)
        {
            // An authenticated delayed grant has a token we can finally
            // retire. Never do this if a new intent for that same item exists:
            // a server may idempotently reuse the token across requests.
            if(!Ready || f.Seq==0) return;
            try
            {
                _send(new HeraldMirrorFrame { Kind=kind, Route=_route, Challenge=_challenge,
                    Item=f.Item, Life=f.Life, Token=f.Token });
            }
            catch { } // no private bytes; server TTL remains the backstop
        }

        public bool Receive(HeraldMirrorFrame f,float now,Func<byte[],object> decode)
        {
            if(f==null || !_route.Valid || !_route.Matches(f.Route)) return false;
            if(f.Kind==HeraldMirrorKind.Ready)
            {
                if(f.Challenge!=_nonce || f.Token==0 || (_challenge!=0 && _challenge!=f.Token)) return false;
                _challenge=f.Token;
                return true;
            }
            if(!Ready || f.Challenge!=_challenge || !f.Item.Valid || f.Token==0 || f.Life==0) return false;
            if(f.Kind==HeraldMirrorKind.ReaderGrant)
            {
                if(_author==null || !_author.Item.SameItem(f.Item))
                {
                    if(f.Actor==_local) RetireAbandonedGrant(f,HeraldMirrorKind.End);
                    return false;
                }
                return ApplyGrant(_author,f,true,now);
            }
            if(f.Kind==HeraldMirrorKind.Demand)
            {
                if(!SamePhysical(_author,f) || now>=_author.Until || f.Seq>1) return false;
                bool demand=f.Seq==1;
                if(demand!=_author.Demand) _lastBody=null;
                _author.Demand=demand;
                return true;
            }
            if(f.Kind==HeraldMirrorKind.Revoke && SamePhysical(_author,f))
            { EndAuthor(false); return true; }
            if(!_watches.TryGetValue(f.Item.Id,out var watch))
            {
                if(f.Kind==HeraldMirrorKind.WatchGrant && f.Actor!=_local)
                    RetireAbandonedGrant(f,HeraldMirrorKind.Unwatch);
                return false;
            }
            if(f.Kind==HeraldMirrorKind.WatchGrant) return ApplyGrant(watch,f,false,now);
            if(!SamePhysical(watch,f) || now>=watch.Until) return false;
            if(f.Kind==HeraldMirrorKind.Revoke) { RetireWatch(f.Item.Id,false); return true; }
            if(f.Kind!=HeraldMirrorKind.Snapshot || f.Seq<=watch.LastSeq || f.Body==null ||
                f.Body.Length==0 || f.Body.Length>HeraldMirrorFrame.MaxBody || decode==null) return false;
            object view=decode(f.Body);
            if(!_watches.TryGetValue(f.Item.Id,out var current) || !ReferenceEquals(watch,current) ||
                !SamePhysical(watch,f) || !Ready || f.Challenge!=_challenge) return false;
            if(view==null) { RetireWatch(f.Item.Id,true); return false; }
            watch.LastSeq=f.Seq; watch.View=view;
            Emit(HeraldMirrorKind.Ack,watch,f.Seq);  // only bounded validated exact viewer snapshot
            return true;
        }

        public bool TryGetWatchIdentity(uint itemId,out object identity)
        {
            identity=null;
            if(!Ready || !_watches.TryGetValue(itemId,out var w) || w.Token==0) return false;
            identity=w.Identity; return identity!=null;
        }

        public bool TryGetView(object identity,HeraldMirrorItem item,float now,out object view,out ulong token,out uint seq)
        {
            view=null; token=0; seq=0;
            if(!Ready || !_watches.TryGetValue(item.Id,out var w) || !ReferenceEquals(w.Identity,identity) ||
                !w.Item.SameCustody(item) || w.Token==0 || now>=w.Until || w.View==null) return false;
            view=w.View; token=w.Token; seq=w.LastSeq; return true;
        }

        private static bool SameBytes(byte[] a,byte[] b)
        {
            if(ReferenceEquals(a,b)) return true;
            if(a==null || b==null || a.Length!=b.Length) return false;
            for(int i=0;i<a.Length;i++) if(a[i]!=b[i]) return false;
            return true;
        }

        public bool TryPublish(float now,Func<byte[]> capture)
        {
            if(!MayCapture(now) || capture==null || now<_nextCapture || _nextSnapshot==uint.MaxValue) return false;
            _nextCapture=now+CaptureInterval;
            Lease author=_author; ulong token=author.Token;
            byte[] body=capture(); // after grant AND demand, never for a hidden or legacy page
            if(!ReferenceEquals(author,_author) || token!=author.Token || !MayCapture(now) ||
                body==null || body.Length==0 || body.Length>HeraldMirrorFrame.MaxBody || SameBytes(_lastBody,body)) return false;
            Emit(HeraldMirrorKind.Snapshot,author,++_nextSnapshot,body);
            if(ReferenceEquals(author,_author) && author.Token==token && MayCapture(now))
                _lastBody=body; // immutable display bytes, released on demand/lease loss
            return true;
        }
    }
}
