#nullable disable

using System;

namespace SailwindHeraldChat.Core
{
    public enum ChatChannel : byte
    {
        Global = 0,
        Region = 1,
        Crew = 2,
        System = 3,
    }

    public enum ChatMediumKind : byte
    {
        Scroll = 0,
        ScrollWithInk = 1,
        ScrollWithTotem = 2,
        ServerConsole = 3,
        ScrollWithInkAndTotem = 4,
    }

    public enum ChatRegionKind : byte
    {
        OpenSea = 0,
        AlAnkh = 1,
        Emerald = 2,
        Aestrin = 3,
        Unknown = 255,
    }

    [Flags]
    public enum ChatPolicyFlags : byte
    {
        None = 0,
        RequireInkSet = 1 << 0,
        RegionRangeWithoutTotem = 1 << 1,
        ShowSenderRegion = 1 << 2,
        AllowCrewChannel = 1 << 3,
    }

    public enum HeraldSoundCueKind : byte
    {
        None = 0,
        ParchmentRustle = 1,
        ChartWrite = 2,
    }

    /// <summary>Lightweight Unity-free 3D position shared between Core, Client, and ServerPlugin.</summary>
    public struct Pos3D
    {
        public float X;
        public float Y;
        public float Z;

        public Pos3D(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static Pos3D Zero => new Pos3D(0f, 0f, 0f);
        public static Pos3D Invalid => new Pos3D(float.NaN, 0f, float.NaN);

        public bool IsFiniteXZ =>
            !float.IsNaN(X) && !float.IsInfinity(X) &&
            !float.IsNaN(Z) && !float.IsInfinity(Z);
    }

    public struct ChatEntryDto
    {
        public const int MaxSenderNameChars = 64;
        public const int MaxSenderNameUtf8Bytes = 256;
        public const int DefaultMaxTextChars = 240;
        public const int MaxTextChars = 400;
        public const int MaxTextUtf8Bytes = 1600;
        public const int MinSerializedBytes = 35;

        public ulong MessageId;
        public long ServerUtcMs;
        public int GameDay;
        public float GameTimeOfDay;
        public uint SenderNetId;
        public string SenderName;
        public byte SenderRegion;
        public byte Channel;
        public byte MediumKind;
        public string Text;

        public static bool IsValidChannel(byte v) => v <= (byte)ChatChannel.System;

        public static bool IsValidMediumKind(byte v) => v <= (byte)ChatMediumKind.ScrollWithInkAndTotem;

        public static bool IsValidRegionKind(byte v) => v <= (byte)ChatRegionKind.Aestrin || v == (byte)ChatRegionKind.Unknown;

        public static bool IsValidTimeOfDay(float tod) => !float.IsNaN(tod) && !float.IsInfinity(tod) && tod >= 0f && tod < 24f;
    }

    public sealed class ChatSendMsg
    {
        public byte Channel;
        public byte MediumKind;
        public uint ClientNonce;
        public string Text;
        public uint InkItemId;
        public uint TotemItemId;
    }

    public sealed class ChatDeliverMsg
    {
        public bool IsNotice;
        public ChatEntryDto Entry;
    }

    public sealed class ChatHistoryMsg
    {
        public const int MaxEntries = 60;

        public bool ChatEnabled = true;
        public byte PolicyFlags;
        public ulong LatestMessageId;
        public ushort MaxMessageChars = ChatEntryDto.DefaultMaxTextChars;
        public ChatEntryDto[] Entries = Array.Empty<ChatEntryDto>();
    }

    public sealed class HistoryRequestMsg
    {
        public ulong LastKnownMessageId;
        public bool HasViewerPos;
        public Pos3D ViewerPos;
    }

    public sealed class PeerRelayMsg
    {
        public Guid EventId;
        public bool HasSenderPos;
        public Pos3D SenderPos;
        public ChatEntryDto Entry;
    }
}
