#nullable disable
using System;
using System.IO;

namespace SailwindHeraldChat.Core
{
    // Private application envelope. No native item state or chat packet is
    // repurposed. The server independently validates this exact 60-byte wire.
    public enum HeraldMirrorKind : byte
    { Probe, Ready, Begin, ReaderGrant, Watch, WatchGrant, Snapshot, Touch, Ack, End, Unwatch, Revoke, Demand }

    public readonly struct HeraldMirrorRoute
    {
        public readonly ulong World;
        public readonly uint Bubble, Epoch;
        public HeraldMirrorRoute(ulong world, uint bubble, uint epoch) { World=world; Bubble=bubble; Epoch=epoch; }
        public bool Valid => World!=0 && Bubble!=0 && Epoch!=0;
        public bool Matches(HeraldMirrorRoute other) => World==other.World && Bubble==other.Bubble && Epoch==other.Epoch;
    }

    public readonly struct HeraldMirrorItem
    {
        public readonly uint Id, Revision, Holder;
        public readonly int Prefab;
        // Holder is a local read-only custody witness, not a wire field.
        public HeraldMirrorItem(uint id,int prefab,uint revision,uint holder=0)
        { Id=id; Prefab=prefab; Revision=revision; Holder=holder; }
        public bool Valid => Id>0 && Id<=int.MaxValue && Prefab>0 && Revision>0;
        public bool SameItem(HeraldMirrorItem other) => Id==other.Id && Prefab==other.Prefab;
        public bool SameCustody(HeraldMirrorItem other) => SameItem(other) && Holder==other.Holder;
        public bool AllowsActor(uint actor) => actor!=0 && (Holder==0 || Holder==actor);
    }

    public sealed class HeraldMirrorFrame
    {
        public const string ModGuid = "com.pander33.sailwind.heraldchat.page-view";
        public const ushort Schema=1, RequestId=1, ResponseId=2;
        public const int Header=60, MaxBody=12288;
        public HeraldMirrorKind Kind;
        public HeraldMirrorRoute Route;
        public HeraldMirrorItem Item;
        public ulong Challenge, Token;
        public uint Life, Seq, Actor;
        public byte[] Body=Array.Empty<byte>();

        public byte[] Pack()
        {
            if (Body==null || Body.Length>MaxBody) throw new InvalidDataException("Invalid mirror body size.");
            using(var ms=new MemoryStream(Header+Body.Length))
            using(var w=new BinaryWriter(ms))
            {
                w.Write((byte)1); w.Write((byte)Kind); w.Write((ushort)Body.Length);
                w.Write(Route.World); w.Write(Challenge); w.Write(Route.Bubble); w.Write(Route.Epoch);
                w.Write(Item.Id); w.Write(Item.Prefab); w.Write(Item.Revision); w.Write(Life);
                w.Write(Token); w.Write(Seq); w.Write(Actor); w.Write(Body);
                return ms.ToArray();
            }
        }

        public static bool TryReadResponse(byte[] data,out HeraldMirrorFrame frame)
        {
            frame=null;
            if(data==null || data.Length<Header || data.Length>Header+MaxBody) return false;
            using(var ms=new MemoryStream(data,false))
            using(var r=new BinaryReader(ms))
            {
                if(r.ReadByte()!=1) return false;
                var f=new HeraldMirrorFrame { Kind=(HeraldMirrorKind)r.ReadByte() };
                int len=r.ReadUInt16();
                if(len>MaxBody || data.Length!=Header+len) return false;
                ulong world=r.ReadUInt64(); f.Challenge=r.ReadUInt64();
                f.Route=new HeraldMirrorRoute(world,r.ReadUInt32(),r.ReadUInt32());
                f.Item=new HeraldMirrorItem(r.ReadUInt32(),r.ReadInt32(),r.ReadUInt32());
                f.Life=r.ReadUInt32(); f.Token=r.ReadUInt64(); f.Seq=r.ReadUInt32(); f.Actor=r.ReadUInt32();
                if(!f.Route.Valid || f.Challenge==0 || f.Token==0) return false;
                if(f.Kind==HeraldMirrorKind.Ready)
                {
                    if(len!=0 || f.Item.Id!=0 || f.Item.Prefab!=0 || f.Item.Revision!=0 || f.Life!=0 || f.Seq!=0 || f.Actor!=0) return false;
                }
                else
                {
                    if(!f.Item.Valid || f.Life==0 || f.Actor==0) return false;
                    switch(f.Kind)
                    {
                        case HeraldMirrorKind.ReaderGrant: case HeraldMirrorKind.WatchGrant:
                            if(len!=0 || f.Seq==0) return false;
                            break;
                        case HeraldMirrorKind.Demand:
                            if(len!=0 || f.Seq>1) return false;
                            break;
                        case HeraldMirrorKind.Revoke:
                            if(len!=0 || f.Seq!=0) return false;
                            break;
                        case HeraldMirrorKind.Snapshot:
                            if(len==0 || f.Seq==0) return false;
                            break;
                        default: return false;
                    }
                }
                f.Body=len==0?Array.Empty<byte>():r.ReadBytes(len);
                frame=f; return true;
            }
        }
    }
}
