#nullable disable

using System;
using System.IO;
using System.Text;

namespace SailwindHeraldChat.Core
{
    /// <summary>
    /// Binary wire codec for SailwindHeraldChat packets exchanged over SailwindCoop ModApi.
    /// Zero Unity, BepInEx, SailwindCoop, or LiteNetLib dependencies.
    /// </summary>
    public static class HeraldProtocol
    {
        public const string ModGuid = "com.pander33.sailwind.heraldchat";
        public const ushort SchemaVersion = 1;
        public const byte WireVersion = 1;

        public const ushort MsgChatSend = 1;
        public const ushort MsgChatDeliver = 2;
        public const ushort MsgChatHistory = 3;
        public const ushort MsgHistoryRequest = 4;
        public const ushort MsgSoundCue = 5;
        public const ushort MsgPeerRelay = 6;

        // Strictly inside ModPacketReliableMsg.MaxPayloadBytes (16384) and ModPacketUnreliableMsg.MaxPayloadBytes (900).
        public const int MaxReliablePayloadBytes = 16000;
        public const int MaxUnreliablePayloadBytes = 256;

        private static readonly UTF8Encoding Utf8Strict =
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        public static byte[] EncodeChatSend(ChatSendMsg msg)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            if (!ChatEntryDto.IsValidChannel(msg.Channel) || msg.Channel == (byte)ChatChannel.System)
                throw new InvalidDataException("Invalid ChatSend channel.");
            if (!ChatEntryDto.IsValidMediumKind(msg.MediumKind) || msg.MediumKind == (byte)ChatMediumKind.ServerConsole)
                throw new InvalidDataException("Invalid ChatSend medium.");

            using (var ms = new MemoryStream(128))
            using (var w = new BinaryWriter(ms, Utf8Strict, leaveOpen: true))
            {
                w.Write(WireVersion);
                w.Write(msg.Channel);
                w.Write(msg.MediumKind);
                w.Write(msg.ClientNonce);
                WriteBoundedString(w, msg.Text, ChatEntryDto.MaxTextChars, ChatEntryDto.MaxTextUtf8Bytes);
                if (msg.InkItemId != 0u || msg.TotemItemId != 0u)
                {
                    w.Write(msg.InkItemId);
                    w.Write(msg.TotemItemId);
                }
                w.Flush();
                byte[] bytes = ms.ToArray();
                EnsureBudget(bytes.Length);
                return bytes;
            }
        }

        public static ChatSendMsg DecodeChatSend(byte[] payload)
        {
            using (var r = OpenReader(payload, minBytes: 9))
            {
                ReadAndCheckVersion(r);
                byte channel = r.ReadByte();
                byte medium = r.ReadByte();
                uint nonce = r.ReadUInt32();
                string text = ReadBoundedString(r, ChatEntryDto.MaxTextChars, ChatEntryDto.MaxTextUtf8Bytes);
                uint inkItemId = 0u;
                uint totemItemId = 0u;
                long rem = RemainingBytes(r);
                if (rem == 8)
                {
                    inkItemId = r.ReadUInt32();
                    totemItemId = r.ReadUInt32();
                }
                else if (rem != 0)
                {
                    throw new InvalidDataException("Unexpected trailing bytes in ChatSend payload.");
                }
                if (!ChatEntryDto.IsValidChannel(channel) || channel == (byte)ChatChannel.System ||
                    !ChatEntryDto.IsValidMediumKind(medium) || medium == (byte)ChatMediumKind.ServerConsole)
                    throw new InvalidDataException("Invalid ChatSend header.");

                return new ChatSendMsg
                {
                    Channel = channel,
                    MediumKind = medium,
                    ClientNonce = nonce,
                    Text = text,
                    InkItemId = inkItemId,
                    TotemItemId = totemItemId,
                };
            }
        }

        public static byte[] EncodeChatDeliver(ChatDeliverMsg msg)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            using (var ms = new MemoryStream(160))
            using (var w = new BinaryWriter(ms, Utf8Strict, leaveOpen: true))
            {
                w.Write(WireVersion);
                w.Write(msg.IsNotice ? (byte)1 : (byte)0);
                WriteEntry(w, msg.Entry);
                w.Flush();
                byte[] bytes = ms.ToArray();
                EnsureBudget(bytes.Length);
                return bytes;
            }
        }

        public static ChatDeliverMsg DecodeChatDeliver(byte[] payload)
        {
            using (var r = OpenReader(payload, minBytes: 2 + ChatEntryDto.MinSerializedBytes))
            {
                ReadAndCheckVersion(r);
                bool isNotice = r.ReadByte() != 0;
                ChatEntryDto entry = ReadEntry(r);
                return new ChatDeliverMsg
                {
                    IsNotice = isNotice,
                    Entry = entry,
                };
            }
        }

        public static byte[] EncodeChatHistory(ChatHistoryMsg msg)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            ChatEntryDto[] source = msg.Entries ?? Array.Empty<ChatEntryDto>();

            // Trim oldest entries first so the serialized packet never exceeds the 16 KB ModApi reliable ceiling.
            const int headerBytes = 15;
            int totalBytes = headerBytes;
            int firstIncluded = source.Length;
            int includedCount = 0;

            for (int i = source.Length - 1; i >= 0 && includedCount < ChatHistoryMsg.MaxEntries; i--)
            {
                int entrySize = MeasureEntryBytes(source[i]);
                if (totalBytes + entrySize > MaxReliablePayloadBytes)
                    break;
                totalBytes += entrySize;
                firstIncluded = i;
                includedCount++;
            }

            using (var ms = new MemoryStream(totalBytes))
            using (var w = new BinaryWriter(ms, Utf8Strict, leaveOpen: true))
            {
                w.Write(WireVersion);
                w.Write(msg.ChatEnabled ? (byte)1 : (byte)0);
                w.Write(msg.PolicyFlags);
                w.Write(msg.LatestMessageId);
                w.Write(msg.MaxMessageChars);
                w.Write((ushort)includedCount);
                for (int i = firstIncluded; i < firstIncluded + includedCount; i++)
                    WriteEntry(w, source[i]);
                w.Flush();
                byte[] bytes = ms.ToArray();
                EnsureBudget(bytes.Length);
                return bytes;
            }
        }

        public static ChatHistoryMsg DecodeChatHistory(byte[] payload)
        {
            using (var r = OpenReader(payload, minBytes: 15))
            {
                ReadAndCheckVersion(r);
                bool enabled = r.ReadByte() != 0;
                byte policyFlags = r.ReadByte();
                ulong latestId = r.ReadUInt64();
                ushort maxChars = r.ReadUInt16();
                int count = ReadCheckedCount(r, ChatHistoryMsg.MaxEntries, ChatEntryDto.MinSerializedBytes);
                ChatEntryDto[] entries = count == 0 ? Array.Empty<ChatEntryDto>() : new ChatEntryDto[count];
                for (int i = 0; i < count; i++)
                    entries[i] = ReadEntry(r);

                return new ChatHistoryMsg
                {
                    ChatEnabled = enabled,
                    PolicyFlags = policyFlags,
                    LatestMessageId = latestId,
                    MaxMessageChars = maxChars,
                    Entries = entries,
                };
            }
        }

        public static byte[] EncodeHistoryRequest(HistoryRequestMsg msg)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            bool hasPos = msg.HasViewerPos && msg.ViewerPos.IsFiniteXZ;
            using (var ms = new MemoryStream(24))
            using (var w = new BinaryWriter(ms, Utf8Strict, leaveOpen: true))
            {
                w.Write(WireVersion);
                w.Write(msg.LastKnownMessageId);
                w.Write(hasPos ? (byte)1 : (byte)0);
                if (hasPos)
                {
                    w.Write(msg.ViewerPos.X);
                    w.Write(float.IsNaN(msg.ViewerPos.Y) || float.IsInfinity(msg.ViewerPos.Y) ? 0f : msg.ViewerPos.Y);
                    w.Write(msg.ViewerPos.Z);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static HistoryRequestMsg DecodeHistoryRequest(byte[] payload)
        {
            using (var r = OpenReader(payload, minBytes: 10))
            {
                ReadAndCheckVersion(r);
                ulong lastKnown = r.ReadUInt64();
                bool hasPos = r.ReadByte() != 0;
                Pos3D pos = Pos3D.Zero;
                if (hasPos)
                {
                    if (RemainingBytes(r) < 12)
                        throw new InvalidDataException("Truncated HistoryRequest position.");
                    float x = r.ReadSingle();
                    float y = r.ReadSingle();
                    float z = r.ReadSingle();
                    pos = new Pos3D(x, float.IsNaN(y) || float.IsInfinity(y) ? 0f : y, z);
                    if (!pos.IsFiniteXZ)
                    {
                        hasPos = false;
                        pos = Pos3D.Zero;
                    }
                }
                return new HistoryRequestMsg
                {
                    LastKnownMessageId = lastKnown,
                    HasViewerPos = hasPos,
                    ViewerPos = pos,
                };
            }
        }

        public static byte[] EncodeSoundCue(HeraldSoundCueKind cue)
        {
            return new byte[] { WireVersion, (byte)cue };
        }

        public static bool TryDecodeSoundCue(byte[] payload, out HeraldSoundCueKind cue)
        {
            cue = HeraldSoundCueKind.None;
            if (payload == null || payload.Length < 2 || payload.Length > MaxUnreliablePayloadBytes)
                return false;
            if (payload[0] != WireVersion)
                return false;
            if (payload[1] != (byte)HeraldSoundCueKind.ParchmentRustle &&
                payload[1] != (byte)HeraldSoundCueKind.ChartWrite)
                return false;
            cue = (HeraldSoundCueKind)payload[1];
            return true;
        }

        public static byte[] EncodePeerRelay(PeerRelayMsg msg)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            bool hasPos = msg.HasSenderPos && msg.SenderPos.IsFiniteXZ;
            using (var ms = new MemoryStream(192))
            using (var w = new BinaryWriter(ms, Utf8Strict, leaveOpen: true))
            {
                w.Write(WireVersion);
                byte[] guidBytes = (msg.EventId == Guid.Empty ? Guid.NewGuid() : msg.EventId).ToByteArray();
                w.Write(guidBytes, 0, 16);
                w.Write(hasPos ? (byte)1 : (byte)0);
                if (hasPos)
                {
                    w.Write(msg.SenderPos.X);
                    w.Write(float.IsNaN(msg.SenderPos.Y) || float.IsInfinity(msg.SenderPos.Y) ? 0f : msg.SenderPos.Y);
                    w.Write(msg.SenderPos.Z);
                }
                WriteEntry(w, msg.Entry);
                w.Flush();
                byte[] bytes = ms.ToArray();
                EnsureBudget(bytes.Length);
                return bytes;
            }
        }

        public static PeerRelayMsg DecodePeerRelay(byte[] payload)
        {
            using (var r = OpenReader(payload, minBytes: 18 + ChatEntryDto.MinSerializedBytes))
            {
                ReadAndCheckVersion(r);
                byte[] guidBytes = r.ReadBytes(16);
                if (guidBytes.Length != 16)
                    throw new InvalidDataException("Truncated PeerRelay EventId.");
                Guid eventId = new Guid(guidBytes);

                bool hasPos = r.ReadByte() != 0;
                Pos3D pos = Pos3D.Zero;
                if (hasPos)
                {
                    if (RemainingBytes(r) < 12 + ChatEntryDto.MinSerializedBytes)
                        throw new InvalidDataException("Truncated PeerRelay position.");
                    float x = r.ReadSingle();
                    float y = r.ReadSingle();
                    float z = r.ReadSingle();
                    pos = new Pos3D(x, float.IsNaN(y) || float.IsInfinity(y) ? 0f : y, z);
                    if (!pos.IsFiniteXZ)
                    {
                        hasPos = false;
                        pos = Pos3D.Zero;
                    }
                }

                ChatEntryDto entry = ReadEntry(r);
                return new PeerRelayMsg
                {
                    EventId = eventId,
                    HasSenderPos = hasPos,
                    SenderPos = pos,
                    Entry = entry,
                };
            }
        }

        private static int MeasureEntryBytes(ChatEntryDto e)
        {
            string sender = e.SenderName ?? "";
            string text = e.Text ?? "";
            if (sender.Length > ChatEntryDto.MaxSenderNameChars)
                throw new InvalidDataException("SenderName exceeds max char limit.");
            if (text.Length > ChatEntryDto.MaxTextChars)
                throw new InvalidDataException("Chat text exceeds max char limit.");
            int senderBytes = Utf8Strict.GetByteCount(sender);
            int textBytes = Utf8Strict.GetByteCount(text);
            if (senderBytes > ChatEntryDto.MaxSenderNameUtf8Bytes)
                throw new InvalidDataException("SenderName exceeds UTF-8 limit.");
            if (textBytes > ChatEntryDto.MaxTextUtf8Bytes)
                throw new InvalidDataException("Chat text exceeds UTF-8 byte limit.");
            return ChatEntryDto.MinSerializedBytes + senderBytes + textBytes;
        }

        private static void WriteEntry(BinaryWriter w, ChatEntryDto e)
        {
            if (e.GameDay < 0 || !ChatEntryDto.IsValidTimeOfDay(e.GameTimeOfDay) ||
                !ChatEntryDto.IsValidRegionKind(e.SenderRegion) ||
                !ChatEntryDto.IsValidChannel(e.Channel) ||
                !ChatEntryDto.IsValidMediumKind(e.MediumKind))
            {
                throw new InvalidDataException("Invalid ChatEntryDto header field.");
            }

            w.Write(e.MessageId);
            w.Write(e.ServerUtcMs);
            w.Write(e.GameDay);
            w.Write(e.GameTimeOfDay);
            w.Write(e.SenderNetId);
            WriteBoundedString(w, e.SenderName, ChatEntryDto.MaxSenderNameChars, ChatEntryDto.MaxSenderNameUtf8Bytes);
            w.Write(e.SenderRegion);
            w.Write(e.Channel);
            w.Write(e.MediumKind);
            WriteBoundedString(w, e.Text, ChatEntryDto.MaxTextChars, ChatEntryDto.MaxTextUtf8Bytes);
        }

        private static ChatEntryDto ReadEntry(BinaryReader r)
        {
            if (RemainingBytes(r) < ChatEntryDto.MinSerializedBytes)
                throw new InvalidDataException("Truncated ChatEntryDto.");

            ulong messageId = r.ReadUInt64();
            long serverUtcMs = r.ReadInt64();
            int gameDay = r.ReadInt32();
            float gameTimeOfDay = r.ReadSingle();
            uint senderNetId = r.ReadUInt32();
            string senderName = ReadBoundedString(r, ChatEntryDto.MaxSenderNameChars, ChatEntryDto.MaxSenderNameUtf8Bytes);

            if (RemainingBytes(r) < 5)
                throw new InvalidDataException("Truncated ChatEntryDto flags.");

            byte senderRegion = r.ReadByte();
            byte channel = r.ReadByte();
            byte mediumKind = r.ReadByte();
            string text = ReadBoundedString(r, ChatEntryDto.MaxTextChars, ChatEntryDto.MaxTextUtf8Bytes);

            if (gameDay < 0 || !ChatEntryDto.IsValidTimeOfDay(gameTimeOfDay) ||
                !ChatEntryDto.IsValidRegionKind(senderRegion) ||
                !ChatEntryDto.IsValidChannel(channel) ||
                !ChatEntryDto.IsValidMediumKind(mediumKind))
            {
                throw new InvalidDataException("Invalid ChatEntryDto header field.");
            }

            return new ChatEntryDto
            {
                MessageId = messageId,
                ServerUtcMs = serverUtcMs,
                GameDay = gameDay,
                GameTimeOfDay = gameTimeOfDay,
                SenderNetId = senderNetId,
                SenderName = senderName,
                SenderRegion = senderRegion,
                Channel = channel,
                MediumKind = mediumKind,
                Text = text,
            };
        }

        private static BinaryReader OpenReader(byte[] payload, int minBytes)
        {
            if (payload == null)
                throw new InvalidDataException("Null payload.");
            if (payload.Length > MaxReliablePayloadBytes)
                throw new InvalidDataException("Payload exceeds reliable size ceiling.");
            if (payload.Length < minBytes)
                throw new InvalidDataException("Truncated Herald payload.");
            var ms = new MemoryStream(payload, writable: false);
            return new BinaryReader(ms, Utf8Strict, leaveOpen: false);
        }

        private static void ReadAndCheckVersion(BinaryReader r)
        {
            byte v = r.ReadByte();
            if (v != WireVersion)
                throw new InvalidDataException("Unsupported Herald wire version " + v);
        }

        private static void EnsureBudget(int length)
        {
            if (length > MaxReliablePayloadBytes)
                throw new InvalidDataException("Serialized Herald payload exceeds ceiling (" + length + " > " + MaxReliablePayloadBytes + ").");
        }

        private static long RemainingBytes(BinaryReader r)
        {
            Stream s = r.BaseStream;
            return s.Length - s.Position;
        }

        private static void WriteBoundedString(BinaryWriter w, string value, int maxChars, int maxUtf8Bytes)
        {
            string s = value ?? "";
            if (s.Length > maxChars)
                throw new InvalidDataException("String exceeds char limit " + maxChars);
            byte[] utf8 = Utf8Strict.GetBytes(s);
            if (utf8.Length > maxUtf8Bytes || utf8.Length > ushort.MaxValue)
                throw new InvalidDataException("String exceeds UTF-8 byte limit " + maxUtf8Bytes);
            w.Write((ushort)utf8.Length);
            if (utf8.Length > 0)
                w.Write(utf8, 0, utf8.Length);
        }

        private static string ReadBoundedString(BinaryReader r, int maxChars, int maxUtf8Bytes)
        {
            if (RemainingBytes(r) < sizeof(ushort))
                throw new InvalidDataException("Truncated string length prefix.");
            int byteLen = r.ReadUInt16();
            if (byteLen > maxUtf8Bytes || byteLen > RemainingBytes(r))
                throw new InvalidDataException("String byte length exceeds limit or remaining payload.");
            if (byteLen == 0)
                return "";
            byte[] utf8 = r.ReadBytes(byteLen);
            if (utf8.Length != byteLen)
                throw new InvalidDataException("Truncated UTF-8 string bytes.");
            string value = Utf8Strict.GetString(utf8);
            if (value.Length > maxChars)
                throw new InvalidDataException("Decoded string exceeds char limit " + maxChars);
            return value;
        }

        private static int ReadCheckedCount(BinaryReader r, int maxCount, int minBytesPerEntry)
        {
            if (RemainingBytes(r) < sizeof(ushort))
                throw new InvalidDataException("Truncated item count.");
            int count = r.ReadUInt16();
            if (count > maxCount || (minBytesPerEntry > 0 && count > RemainingBytes(r) / minBytesPerEntry))
                throw new InvalidDataException("Item count exceeds limit or remaining payload.");
            return count;
        }
    }
}
