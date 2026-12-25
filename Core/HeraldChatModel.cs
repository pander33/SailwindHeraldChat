#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SailwindHeraldChat.Core
{
    /// <summary>
    /// Pure-C# client state model, Cyrillic/Latin word wrapper, UTF-16-safe composer,
    /// Peer-Mesh event deduplicator, and 3D scroll-surface basis math for the diegetic Herald UI.
    /// Zero UnityEngine references so ClientSmoke verifies every curve and edge case directly.
    /// </summary>
    public sealed class HeraldChatModel
    {
        public const int MaxStoredEntries = 120;
        public const int MaxSafeUtf8Bytes = 1500;
        public const int DefaultMaxChars = 240;
        private const int MaxSeenPeerEvents = 256;

        public enum IncomingOutcome : byte
        {
            None = 0,
            Notice = 1,
            SelfEcho = 2,
            NewRemoteMessage = 3,
        }

        public struct FormattedHeraldPage
        {
            public string HeaderLeft;
            public string HeaderRight;
            public string BodyText;
            public string ComposerLine;
            public string FooterLine;
            public bool CanScrollOlder;
            public bool CanScrollNewer;
            public int CurrentPage;
            public int TotalPages;
        }

        private readonly List<ChatEntryDto> _entries = new List<ChatEntryDto>();
        private readonly HashSet<ulong> _seenIds = new HashSet<ulong>();
        private readonly HashSet<ulong> _unreadIds = new HashSet<ulong>();
        private readonly HashSet<ulong> _readInChannel = new HashSet<ulong>();
        private readonly HashSet<Guid> _seenPeerEventSet = new HashSet<Guid>();
        private readonly Queue<Guid> _seenPeerEventQueue = new Queue<Guid>();
        private bool _receivedFirstHistory;
        private ulong _historyFloorId;
        private int _effectiveMaxChars = DefaultMaxChars;
        private ulong _lastMeshTickSlot;

        public bool ChatEnabled { get; private set; } = true;
        public ChatPolicyFlags PolicyFlags { get; private set; } = ChatPolicyFlags.ShowSenderRegion;
        public bool HasHistory { get; private set; }
        public ulong LatestMessageId { get; private set; }
        public ulong LastReadMessageId { get; private set; }
        public int UnreadCount { get; private set; }
        public int EntryCount => _entries.Count;
        // Independent of unread state and drafts; observer textures advance only
        // when their authorized public content or formatting can change.
        public ulong PublicFeedRevision { get; private set; }

        public bool RequireInkSet => (PolicyFlags & ChatPolicyFlags.RequireInkSet) != 0;
        public bool RegionRangeWithoutTotem => (PolicyFlags & ChatPolicyFlags.RegionRangeWithoutTotem) != 0;
        public bool ShowSenderRegion => (PolicyFlags & ChatPolicyFlags.ShowSenderRegion) != 0;
        public bool AllowCrewChannel => (PolicyFlags & ChatPolicyFlags.AllowCrewChannel) != 0;

        public ChatChannel ActiveChannel { get; private set; } = ChatChannel.Global;
        public bool FilterCrewOnly { get; private set; }
        public int PageOffset { get; private set; }
        public bool IsComposing { get; private set; }
        public string DraftText { get; private set; } = "";
        public string NoticeText { get; private set; } = "";
        public float NoticeUntilSec { get; private set; }

        public int MaxComposeChars
        {
            get => _effectiveMaxChars;
            set => _effectiveMaxChars = Math.Max(40, Math.Min(ChatEntryDto.MaxTextChars, value));
        }

        public void Reset()
        {
            PublicFeedRevision++;
            _entries.Clear();
            _seenIds.Clear();
            _unreadIds.Clear();
            _readInChannel.Clear();
            _seenPeerEventSet.Clear();
            _seenPeerEventQueue.Clear();
            _receivedFirstHistory = false;
            _historyFloorId = 0UL;
            _lastMeshTickSlot = 0UL;
            ChatEnabled = true;
            PolicyFlags = ChatPolicyFlags.ShowSenderRegion;
            HasHistory = false;
            LatestMessageId = 0UL;
            LastReadMessageId = 0UL;
            UnreadCount = 0;
            ActiveChannel = ChatChannel.Global;
            FilterCrewOnly = false;
            PageOffset = 0;
            IsComposing = false;
            DraftText = "";
            NoticeText = "";
            NoticeUntilSec = 0f;
            _effectiveMaxChars = DefaultMaxChars;
        }

        public void ConfigureLocalFallback(bool chatEnabled, ChatPolicyFlags flags)
        {
            if ((PolicyFlags & ChatPolicyFlags.ShowSenderRegion) != (flags & ChatPolicyFlags.ShowSenderRegion)) PublicFeedRevision++;
            ChatEnabled = chatEnabled;
            PolicyFlags = flags;
            if (ActiveChannel == ChatChannel.Crew && !AllowCrewChannel)
                ActiveChannel = ChatChannel.Global;
            if (!AllowCrewChannel && FilterCrewOnly)
            {
                FilterCrewOnly = false;
                PageOffset = 0;
            }
        }

        public void SetNotice(string text, float nowSec, float durationSec = 4.5f)
        {
            NoticeText = text ?? "";
            NoticeUntilSec = nowSec + Math.Max(0.5f, durationSec);
        }

        public bool TryAcceptPeerRelayEvent(Guid eventId)
        {
            if (eventId == Guid.Empty)
                return true;
            if (!_seenPeerEventSet.Add(eventId))
                return false;
            _seenPeerEventQueue.Enqueue(eventId);
            while (_seenPeerEventQueue.Count > MaxSeenPeerEvents)
            {
                Guid oldest = _seenPeerEventQueue.Dequeue();
                _seenPeerEventSet.Remove(oldest);
            }
            return true;
        }

        public ulong AllocatePeerMeshMessageId(uint senderNetId, long utcMs)
        {
            ulong slot = utcMs > 0L ? (ulong)utcMs : 1UL;
            if (slot <= _lastMeshTickSlot)
                slot = _lastMeshTickSlot + 1UL;
            ulong minFloorSlot = (_historyFloorId >> 16) + 1UL;
            if (slot < minFloorSlot)
                slot = minFloorSlot;
            ulong minLatestSlot = (LatestMessageId >> 16) + 1UL;
            if (slot < minLatestSlot)
                slot = minLatestSlot;
            _lastMeshTickSlot = slot;
            ulong candidate = ((slot & 0x00007FFFFFFFFFFFUL) << 16) | (senderNetId & 0xFFFFUL);
            if (candidate == 0UL) candidate = 1UL;
            return candidate;
        }

        public ChatEntryDto[] SnapshotEntries(int maxCount = ChatHistoryMsg.MaxEntries)
        {
            int cap = Math.Max(0, Math.Min(MaxStoredEntries, maxCount));
            if (cap == 0 || _entries.Count == 0)
                return Array.Empty<ChatEntryDto>();
            int skip = _entries.Count > cap ? _entries.Count - cap : 0;
            int n = _entries.Count - skip;
            var arr = new ChatEntryDto[n];
            for (int i = 0; i < n; i++)
                arr[i] = _entries[skip + i];
            return arr;
        }

        private static bool IsPublicDispatch(ChatEntryDto entry) =>
            entry.MessageId != 0 && (entry.Channel == (byte)ChatChannel.Global || entry.Channel == (byte)ChatChannel.Region);

        /// <summary>Latest public dispatches already delivered to this observer's
        /// model. No other player's view, private channel, notice, compose state,
        /// or read marker participates. Work is bounded by the displayed lines.</summary>
        public string BuildPublicFeedText(int maxCols, int maxLines)
        {
            int cols = Math.Max(8, Math.Min(80, maxCols));
            int limit = Math.Max(1, Math.Min(32, maxLines));
            var reversed = new List<string>(limit);
            var wrapped = new List<string>();
            // Gather newest whole messages first; the newest alone may be
            // clipped if it is longer than the small observer sheet.
            for (int i = _entries.Count - 1; i >= 0 && reversed.Count < limit; i--)
            {
                ChatEntryDto entry = _entries[i];
                if (!IsPublicDispatch(entry)) continue;
                wrapped.Clear();
                WrapInto(FormatEntry(entry), cols, wrapped);
                int remaining = limit - reversed.Count;
                if (wrapped.Count > remaining && reversed.Count > 0) break;
                for (int j = Math.Min(remaining, wrapped.Count) - 1; j >= 0; j--)
                    reversed.Add(wrapped[j]);
            }
            reversed.Reverse();
            return string.Join("\n", reversed.ToArray());
        }

        public void ApplyHistory(
            bool chatEnabled,
            byte policyFlags,
            ulong latestMessageId,
            ushort maxMessageChars,
            ChatEntryDto[] entries,
            bool currentlyReadingHerald)
        {
            PublicFeedRevision++; // a replacement can revoke or change history even at the same latest ID
            ChatEnabled = chatEnabled;
            PolicyFlags = (ChatPolicyFlags)policyFlags;
            MaxComposeChars = maxMessageChars == 0 ? DefaultMaxChars : maxMessageChars;
            HasHistory = true;
            if (ActiveChannel == ChatChannel.Crew && !AllowCrewChannel)
                ActiveChannel = ChatChannel.Global;
            if (!AllowCrewChannel && FilterCrewOnly)
            {
                FilterCrewOnly = false;
                PageOffset = 0;
            }

            _entries.Clear();
            _seenIds.Clear();

            ChatEntryDto[] incoming = entries ?? Array.Empty<ChatEntryDto>();
            ulong maxSeen = latestMessageId;
            for (int i = 0; i < incoming.Length; i++)
            {
                ChatEntryDto e = incoming[i];
                if (e.MessageId != 0UL)
                {
                    if (!_seenIds.Add(e.MessageId)) continue;
                    if (e.MessageId > maxSeen) maxSeen = e.MessageId;
                }
                _entries.Add(e);
            }

            _entries.Sort((a, b) => a.MessageId.CompareTo(b.MessageId));
            while (_entries.Count > MaxStoredEntries)
            {
                ulong removedId = _entries[0].MessageId;
                _entries.RemoveAt(0);
                if (removedId != 0UL)
                {
                    _seenIds.Remove(removedId);
                    _unreadIds.Remove(removedId);
                    _readInChannel.Remove(removedId);
                }
            }

            _readInChannel.RemoveWhere(id => !_seenIds.Contains(id));
            LatestMessageId = maxSeen;
            if (maxSeen > _historyFloorId)
                _historyFloorId = maxSeen;

            if (!_receivedFirstHistory)
            {
                _receivedFirstHistory = true;
                LastReadMessageId = maxSeen;
                _unreadIds.RemoveWhere(id => id <= maxSeen);
                UnreadCount = _unreadIds.Count;
                PageOffset = 0;
            }
            else if (incoming.Length == 0)
            {
                if (maxSeen > LastReadMessageId)
                    LastReadMessageId = maxSeen;
                if (maxSeen == 0UL)
                    LastReadMessageId = 0UL;
                _unreadIds.Clear();
                UnreadCount = 0;
                PageOffset = 0;
            }
            else if (currentlyReadingHerald)
            {
                if (maxSeen > LastReadMessageId)
                    LastReadMessageId = maxSeen;
                _unreadIds.Clear();
                UnreadCount = 0;
            }
            else
                RefreshUnreadCountsFromLastRead(evictBelowLastRead: true);
        }

        public void MergePeerMeshHistory(ChatEntryDto[] filteredEntries, bool currentlyReadingHerald)
        {
            HasHistory = true;
            bool publicChanged = false;

            ChatEntryDto[] incoming = filteredEntries ?? Array.Empty<ChatEntryDto>();
            ulong maxSeen = LatestMessageId;
            for (int i = 0; i < incoming.Length; i++)
            {
                ChatEntryDto e = incoming[i];
                if (e.MessageId == 0UL)
                    continue;
                if (!_seenIds.Add(e.MessageId))
                    continue;
                _entries.Add(e);
                publicChanged |= IsPublicDispatch(e);
                if (e.MessageId > maxSeen) maxSeen = e.MessageId;
            }

            _entries.Sort((a, b) => a.MessageId.CompareTo(b.MessageId));
            while (_entries.Count > MaxStoredEntries)
            {
                publicChanged |= IsPublicDispatch(_entries[0]);
                ulong removedId = _entries[0].MessageId;
                _entries.RemoveAt(0);
                if (removedId != 0UL)
                {
                    _seenIds.Remove(removedId);
                    _unreadIds.Remove(removedId);
                    _readInChannel.Remove(removedId);
                }
            }

            if (publicChanged) PublicFeedRevision++;
            LatestMessageId = maxSeen;
            if (!_receivedFirstHistory)
            {
                _receivedFirstHistory = true;
                LastReadMessageId = maxSeen;
                _unreadIds.RemoveWhere(id => id <= maxSeen);
                UnreadCount = _unreadIds.Count;
                PageOffset = 0;
            }
            else if (currentlyReadingHerald)
            {
                if (maxSeen > LastReadMessageId)
                    LastReadMessageId = maxSeen;
                _unreadIds.Clear();
                UnreadCount = 0;
            }
            else
                RefreshUnreadCountsFromLastRead(evictBelowLastRead: false);
        }

        private void RefreshUnreadCountsFromLastRead(bool evictBelowLastRead)
        {
            if (evictBelowLastRead)
                _unreadIds.RemoveWhere(id => !_seenIds.Contains(id) || id <= LastReadMessageId);
            else
                _unreadIds.RemoveWhere(id => !_seenIds.Contains(id));
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].MessageId > LastReadMessageId && !_readInChannel.Contains(_entries[i].MessageId))
                    _unreadIds.Add(_entries[i].MessageId);
            }
            UnreadCount = _unreadIds.Count;
        }

        public IncomingOutcome ApplyIncoming(
            bool isNotice,
            ChatEntryDto entry,
            uint localNetId,
            bool currentlyReadingHerald,
            float nowSec)
        {
            if (isNotice)
            {
                SetNotice(entry.Text ?? "", nowSec, 5f);
                return IncomingOutcome.Notice;
            }

            ChatEntryDto e = entry;
            if (e.MessageId == 0UL)
                return IncomingOutcome.None;
            if (e.MessageId <= _historyFloorId)
                return IncomingOutcome.None;
            if (!_seenIds.Add(e.MessageId))
                return IncomingOutcome.None;

            int insertAt = _entries.Count;
            while (insertAt > 0 && _entries[insertAt - 1].MessageId > e.MessageId)
                insertAt--;
            _entries.Insert(insertAt, e);
            bool publicChanged = IsPublicDispatch(e);
            if (e.MessageId > LatestMessageId)
                LatestMessageId = e.MessageId;

            while (_entries.Count > MaxStoredEntries)
            {
                publicChanged |= IsPublicDispatch(_entries[0]);
                ulong removedId = _entries[0].MessageId;
                _entries.RemoveAt(0);
                if (removedId != 0UL)
                {
                    _seenIds.Remove(removedId);
                    _unreadIds.Remove(removedId);
                    _readInChannel.Remove(removedId);
                }
            }

            if (publicChanged) PublicFeedRevision++;
            bool isSelfEcho = localNetId != 0u && e.SenderNetId == localNetId;
            if (currentlyReadingHerald)
            {
                if (e.MessageId > LastReadMessageId)
                    LastReadMessageId = e.MessageId;
                _unreadIds.Clear();
                UnreadCount = 0;
                return isSelfEcho ? IncomingOutcome.SelfEcho : IncomingOutcome.NewRemoteMessage;
            }

            if (isSelfEcho)
            {
                if (e.MessageId > LastReadMessageId)
                    LastReadMessageId = e.MessageId;
                _unreadIds.Remove(e.MessageId);
                UnreadCount = _unreadIds.Count;
                return IncomingOutcome.SelfEcho;
            }

            _unreadIds.Add(e.MessageId);
            UnreadCount = _unreadIds.Count;
            return IncomingOutcome.NewRemoteMessage;
        }

        public void MarkChannelRead(ChatChannel channel)
        {
            foreach (ChatEntryDto entry in _entries)
            {
                if (InViewChannel(entry, channel) && _unreadIds.Remove(entry.MessageId))
                    _readInChannel.Add(entry.MessageId);
            }
            UnreadCount = _unreadIds.Count;
        }

        public int CountUnread(ChatChannel channel)
        {
            int count = 0;
            foreach (ChatEntryDto entry in _entries)
                if (InViewChannel(entry, channel) && _unreadIds.Contains(entry.MessageId))
                    count++;
            return count;
        }

        public static bool InViewChannel(ChatEntryDto entry, ChatChannel channel)
            => entry.Channel == (byte)channel ||
               (channel == ChatChannel.Global && entry.Channel == (byte)ChatChannel.System);

        public void MarkAllRead()
        {
            if (LatestMessageId > LastReadMessageId)
                LastReadMessageId = LatestMessageId;
            _unreadIds.Clear();
            UnreadCount = 0;
        }

        public ChatChannel EffectiveSendChannel(bool hasTotem)
        {
            if (ActiveChannel == ChatChannel.Crew && AllowCrewChannel)
                return ChatChannel.Crew;
            if (RegionRangeWithoutTotem && !hasTotem)
                return ChatChannel.Region;
            return ChatChannel.Global;
        }

        public bool CycleChannel(bool hasTotem)
        {
            if (!AllowCrewChannel)
            {
                ChatChannel singleTarget = (RegionRangeWithoutTotem && !hasTotem)
                    ? ChatChannel.Region
                    : ChatChannel.Global;
                bool changed = ActiveChannel != singleTarget;
                ActiveChannel = singleTarget;
                return changed;
            }

            if (ActiveChannel == ChatChannel.Crew)
                ActiveChannel = (RegionRangeWithoutTotem && !hasTotem) ? ChatChannel.Region : ChatChannel.Global;
            else
                ActiveChannel = ChatChannel.Crew;
            return true;
        }

        public bool ToggleViewFilter()
        {
            if (!AllowCrewChannel)
            {
                if (FilterCrewOnly)
                {
                    FilterCrewOnly = false;
                    PageOffset = 0;
                }
                return false;
            }
            FilterCrewOnly = !FilterCrewOnly;
            PageOffset = 0;
            return FilterCrewOnly;
        }

        public bool ScrollPages(int delta, int maxCols, int maxLines)
        {
            List<string> lines = BuildWrappedLines(maxCols);
            int totalPages = ComputeTotalPages(lines.Count, maxLines);
            int next = Math.Max(0, Math.Min(totalPages - 1, PageOffset + delta));
            if (next == PageOffset)
                return false;
            PageOffset = next;
            return true;
        }

        public void SnapToLatest()
        {
            PageOffset = 0;
        }

        public void BeginCompose()
        {
            IsComposing = true;
        }

        public void CancelCompose()
        {
            IsComposing = false;
            DraftText = "";
        }

        public void AppendChar(char c) => AppendChar(c, _effectiveMaxChars);

        public void AppendChar(char c, int maxChars)
        {
            if (!IsComposing) return;
            if (char.IsControl(c)) return;

            bool endsWithHigh = DraftText.Length > 0 && char.IsHighSurrogate(DraftText[DraftText.Length - 1]);
            if (char.IsLowSurrogate(c))
            {
                if (!endsWithHigh)
                    return;
            }
            else if (endsWithHigh)
            {
                // Replace dangling high surrogate cleanly before appending non-surrogate char.
                DraftText = DraftText.Substring(0, DraftText.Length - 1);
            }

            int cap = Math.Max(1, Math.Min(ChatEntryDto.MaxTextChars, maxChars));
            if (char.IsHighSurrogate(c))
            {
                if (DraftText.Length + 2 > cap)
                    return;
                if (Encoding.UTF8.GetByteCount(DraftText) + 4 > MaxSafeUtf8Bytes)
                    return;
                DraftText += c;
                return;
            }

            string candidate = DraftText + c;
            if (candidate.Length > cap)
                return;
            if (Encoding.UTF8.GetByteCount(candidate) > MaxSafeUtf8Bytes)
                return;

            DraftText = candidate;
        }

        public void Backspace()
        {
            if (!IsComposing || string.IsNullOrEmpty(DraftText))
                return;
            if (DraftText.Length >= 2 && char.IsLowSurrogate(DraftText[DraftText.Length - 1]) &&
                char.IsHighSurrogate(DraftText[DraftText.Length - 2]))
            {
                DraftText = DraftText.Substring(0, DraftText.Length - 2);
            }
            else
            {
                DraftText = DraftText.Substring(0, DraftText.Length - 1);
            }
        }

        public void Paste(string clip) => Paste(clip, _effectiveMaxChars);

        public void Paste(string clip, int maxChars)
        {
            if (!IsComposing || string.IsNullOrEmpty(clip))
                return;
            int cap = Math.Max(1, Math.Min(ChatEntryDto.MaxTextChars, maxChars));
            for (int i = 0; i < clip.Length; i++)
            {
                char c = clip[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    if (DraftText.Length == 0 || DraftText[DraftText.Length - 1] == ' ')
                        continue;
                    c = ' ';
                }
                AppendChar(c, cap);
            }
        }

        public bool TakeSubmitDraft(out string text)
        {
            string clean = HeraldChatEngine.SanitizeText(DraftText ?? "", _effectiveMaxChars);
            IsComposing = false;
            DraftText = "";
            if (clean.Length == 0)
            {
                text = "";
                return false;
            }
            text = clean;
            return true;
        }

        public FormattedHeraldPage FormatPage(int maxCols, int maxLines, float nowSec, bool hasInk, bool hasTotem)
        {
            int safeCols = Math.Max(16, maxCols);
            int safeLines = Math.Max(3, maxLines);

            List<string> wrapped = BuildWrappedLines(safeCols);
            int totalPages = ComputeTotalPages(wrapped.Count, safeLines);
            if (PageOffset >= totalPages)
                PageOffset = totalPages - 1;
            if (PageOffset < 0)
                PageOffset = 0;

            string body;
            if (!ChatEnabled && wrapped.Count == 0)
            {
                body = "(Herald disabled by server)";
            }
            else if (wrapped.Count == 0)
            {
                body = (FilterCrewOnly && AllowCrewChannel)
                    ? "No crew dispatches yet.\n\nSwitch to World for all\nor Enter to write."
                    : "No dispatches yet.\n\nHold scroll + Enter\nor click with Ink Set\nto send a message.";
            }
            else
            {
                int endExclusive = wrapped.Count - PageOffset * safeLines;
                if (endExclusive < 0) endExclusive = 0;
                int start = Math.Max(0, endExclusive - safeLines);
                var sb = new StringBuilder();
                for (int i = start; i < endExclusive; i++)
                {
                    if (i > start) sb.Append('\n');
                    sb.Append(wrapped[i]);
                }
                body = sb.ToString();
            }

            ChatChannel sendCh = EffectiveSendChannel(hasTotem);
            string chLabel = sendCh == ChatChannel.Crew ? "Crew"
                : sendCh == ChatChannel.Region ? "Region"
                : "All";

            string headerRight = (FilterCrewOnly && AllowCrewChannel ? "[Crew] " : "") + "Pg " + (totalPages - PageOffset) + "/" + totalPages;
            string headerLeft = "HERALD [" + chLabel + "]";

            bool showNotice = !string.IsNullOrEmpty(NoticeText) && nowSec <= NoticeUntilSec;
            string composer;
            if (showNotice)
            {
                composer = "! " + TruncateHeadSafe(NoticeText, Math.Max(4, safeCols - 2));
            }
            else if (IsComposing)
            {
                string prefix = "> ";
                string tail = TruncateTailSafe(DraftText, Math.Max(4, safeCols - prefix.Length - 1));
                bool blink = ((int)(nowSec * 2.2f) & 1) == 0;
                composer = prefix + tail + (blink ? "|" : " ");
            }
            else if (!ChatEnabled)
            {
                composer = TruncateHeadSafe("Herald disabled.", safeCols);
            }
            else if (RequireInkSet && !hasInk)
            {
                composer = TruncateHeadSafe("Need Ink Set to write.", safeCols);
            }
            else
            {
                composer = TruncateHeadSafe("[Enter] Write [RMB] Close", safeCols);
            }

            string footer;
            if (IsComposing)
            {
                string rawFooter = AllowCrewChannel
                    ? "[Enter] Send " + chLabel + " [Esc]"
                    : "[Enter] Send [Esc] Cancel";
                if (rawFooter.Length > safeCols && AllowCrewChannel)
                    rawFooter = "[Enter] Send [Esc]";
                footer = TruncateHeadSafe(rawFooter, safeCols);
            }
            else
            {
                string rawFooter = AllowCrewChannel
                    ? "[Wheel] Channel " + chLabel + (RegionRangeWithoutTotem && !hasTotem ? " (Reg)" : "")
                    : "[Wheel] Channel" + (RegionRangeWithoutTotem && !hasTotem ? " (Region)" : "");
                if (rawFooter.Length > safeCols && AllowCrewChannel)
                    rawFooter = "[Wheel] Channel " + chLabel;
                footer = TruncateHeadSafe(rawFooter, safeCols);
            }

            return new FormattedHeraldPage
            {
                HeaderLeft = headerLeft,
                HeaderRight = headerRight,
                BodyText = body,
                ComposerLine = composer,
                FooterLine = footer,
                CanScrollOlder = PageOffset < totalPages - 1,
                CanScrollNewer = PageOffset > 0,
                CurrentPage = totalPages - PageOffset,
                TotalPages = totalPages,
            };
        }

        private List<string> BuildWrappedLines(int maxCols)
        {
            bool crewOnly = FilterCrewOnly && AllowCrewChannel;
            var result = new List<string>(_entries.Count * 2);
            for (int i = 0; i < _entries.Count; i++)
            {
                if (crewOnly && _entries[i].Channel != (byte)ChatChannel.Crew)
                    continue;
                string formatted = FormatEntry(_entries[i]);
                WrapInto(formatted, maxCols, result);
            }
            return result;
        }

        public string FormatEntry(ChatEntryDto e)
        {
            int hour = (int)Math.Floor(e.GameTimeOfDay);
            int minute = (int)Math.Floor((e.GameTimeOfDay - hour) * 60f);
            if (hour < 0) hour = 0;
            if (hour > 23) hour %= 24;
            if (minute < 0) minute = 0;
            if (minute > 59) minute = 59;

            var sb = new StringBuilder(96);
            sb.Append('D').Append(e.GameDay.ToString(CultureInfo.InvariantCulture))
              .Append(' ')
              .Append(hour.ToString("D2", CultureInfo.InvariantCulture))
              .Append(':')
              .Append(minute.ToString("D2", CultureInfo.InvariantCulture));

            ChatChannel ch = (ChatChannel)e.Channel;
            if (ch == ChatChannel.System)
            {
                sb.Append(" [Server]");
            }
            else if (ch == ChatChannel.Crew)
            {
                sb.Append(" [Crew]");
            }
            else if (ch == ChatChannel.Region)
            {
                string reg = FormatRegionShort((ChatRegionKind)e.SenderRegion);
                sb.Append(reg.Length > 0 ? (" [" + reg + "]") : " [Region]");
            }
            else if (ShowSenderRegion)
            {
                string reg = FormatRegionShort((ChatRegionKind)e.SenderRegion);
                if (reg.Length > 0)
                    sb.Append(" [").Append(reg).Append(']');
            }

            sb.Append(' ').Append(string.IsNullOrEmpty(e.SenderName) ? "Sailor" : e.SenderName)
              .Append(": ").Append(e.Text ?? "");
            return sb.ToString();
        }

        public static string FormatRegionShort(ChatRegionKind region)
        {
            switch (region)
            {
                case ChatRegionKind.AlAnkh: return "Al'Ankh";
                case ChatRegionKind.Emerald: return "Emerald";
                case ChatRegionKind.Aestrin: return "Aestrin";
                case ChatRegionKind.OpenSea: return "Sea";
                default: return "";
            }
        }

        public static void WrapInto(string text, int maxCols, List<string> dest)
        {
            if (dest == null) return;
            if (string.IsNullOrEmpty(text))
            {
                dest.Add("");
                return;
            }

            int cols = Math.Max(8, maxCols);
            int idx = 0;
            int n = text.Length;
            while (idx < n)
            {
                if (n - idx <= cols)
                {
                    dest.Add(text.Substring(idx));
                    break;
                }

                int end = idx + cols;
                if (end < n && char.IsLowSurrogate(text[end]) && char.IsHighSurrogate(text[end - 1]))
                    end--;
                if (end <= idx) end = Math.Min(n, idx + 1);

                int split = -1;
                for (int k = end; k > idx; k--)
                {
                    if (k < n && text[k] == ' ')
                    {
                        split = k;
                        break;
                    }
                }

                if (split > idx)
                {
                    dest.Add(text.Substring(idx, split - idx));
                    idx = split + 1;
                    while (idx < n && text[idx] == ' ') idx++;
                }
                else
                {
                    dest.Add(text.Substring(idx, end - idx));
                    idx = end;
                }
            }
        }

        public static string TruncateHeadSafe(string text, int maxCols)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int cols = Math.Max(1, maxCols);
            if (text.Length <= cols) return text;
            if (cols <= 3)
            {
                int cut = cols;
                if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
                    cut--;
                return cut > 0 ? text.Substring(0, cut) : "";
            }
            int keep = cols - 3;
            if (keep > 0 && char.IsHighSurrogate(text[keep - 1]))
                keep--;
            return keep > 0 ? (text.Substring(0, keep) + "...") : "...";
        }

        private static string TruncateTailSafe(string text, int maxCols)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int cols = Math.Max(4, maxCols);
            if (text.Length <= cols) return text;
            int start = text.Length - cols;
            if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1]))
                start++;
            return text.Substring(start);
        }

        private static int ComputeTotalPages(int lineCount, int maxLines)
        {
            if (lineCount <= 0) return 1;
            int perPage = Math.Max(1, maxLines);
            return (lineCount + perPage - 1) / perPage;
        }
    }

    /// <summary>
    /// Self-calibrating local coordinate frame math for projecting a readable 3D chat page
    /// onto any Unity MeshFilter bounds without hardcoding prefab mesh orientation.
    /// Zero UnityEngine references so ClientSmoke tests all plane orientations directly.
    /// </summary>
    public static class HeraldScrollLayoutMath
    {
        public struct Vec3
        {
            public float X, Y, Z;

            public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }

            public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
            public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);

            public float LengthSq => X * X + Y * Y + Z * Z;
            public float Length => (float)Math.Sqrt(LengthSq);

            public Vec3 Normalized
            {
                get
                {
                    float len = Length;
                    return len > 1e-6f ? new Vec3(X / len, Y / len, Z / len) : new Vec3(0f, 0f, 1f);
                }
            }

            public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

            public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X);
        }

        public struct PageBasis
        {
            public Vec3 Center;
            public Vec3 Right;
            public Vec3 Up;
            public Vec3 FrontNormal;
            public float Width;
            public float Height;
        }

        public struct VerticalMetrics
        {
            public float BodyLineH;
            public int MaxLines;
            public float HeaderY;
            public float BodyY;
            public float ComposerY;
            public float FooterY;
            public float HeaderCharSize;
            public float BodyCharSize;
            public float ComposerCharSize;
            public float FooterCharSize;
        }

        public static VerticalMetrics ComputeVerticalMetrics(float usableH)
        {
            float h = usableH > 1e-4f ? usableH : 0.35f;
            float bodyLineH = Math.Max(0.008f, Math.Min(0.045f, h / 15.5f));
            float bodyCharSize = bodyLineH / 3.2f;
            float headerY = h * 0.50f;
            float bodyY = h * 0.39f;
            float composerY = -h * 0.38f;
            float footerY = -h * 0.50f;

            float composerTop = composerY + bodyLineH * 0.95f;
            float availBodyH = bodyY - composerTop - bodyLineH * 0.6f;
            int lines = 4;
            if (availBodyH >= bodyLineH)
                lines = (int)Math.Floor((availBodyH - bodyLineH) / (bodyLineH * 1.05f)) + 1;
            if (lines < 4) lines = 4;
            if (lines > 9) lines = 9;

            return new VerticalMetrics
            {
                BodyLineH = bodyLineH,
                MaxLines = lines,
                HeaderY = headerY,
                BodyY = bodyY,
                ComposerY = composerY,
                FooterY = footerY,
                HeaderCharSize = bodyCharSize * 1.05f,
                BodyCharSize = bodyCharSize,
                ComposerCharSize = bodyCharSize * 0.95f,
                FooterCharSize = bodyCharSize * 0.88f,
            };
        }

        public static PageBasis ComputePageBasis(
            Vec3 boundsCenter,
            Vec3 boundsSize,
            Vec3 arrowUpLocal,
            Vec3 arrowDownLocal,
            bool hasArrows,
            Vec3 viewerLocal)
        {
            float sx = Math.Abs(boundsSize.X);
            float sy = Math.Abs(boundsSize.Y);
            float sz = Math.Abs(boundsSize.Z);

            Vec3 normalAxis;
            if (sz <= sx && sz <= sy)
                normalAxis = new Vec3(0f, 0f, 1f);
            else if (sy <= sx && sy <= sz)
                normalAxis = new Vec3(0f, 1f, 0f);
            else
                normalAxis = new Vec3(1f, 0f, 0f);

            Vec3 toViewer = viewerLocal - boundsCenter;
            float viewerDot = Vec3.Dot(normalAxis, toViewer);
            Vec3 frontNormal = viewerDot < -1e-4f ? -normalAxis : normalAxis;

            Vec3 up = default(Vec3);
            bool foundUp = false;
            if (hasArrows)
            {
                Vec3 delta = arrowUpLocal - arrowDownLocal;
                Vec3 proj = delta - frontNormal * Vec3.Dot(delta, frontNormal);
                if (proj.LengthSq > 1e-6f)
                {
                    up = proj.Normalized;
                    foundUp = true;
                }
            }

            if (!foundUp)
            {
                Vec3 candidate = Math.Abs(frontNormal.Y) < 0.9f
                    ? new Vec3(0f, 1f, 0f)
                    : new Vec3(0f, 0f, 1f);
                Vec3 proj = candidate - frontNormal * Vec3.Dot(candidate, frontNormal);
                if (proj.LengthSq <= 1e-6f)
                    proj = new Vec3(1f, 0f, 0f) - frontNormal * frontNormal.X;
                up = proj.Normalized;
            }

            Vec3 forward = -frontNormal;
            Vec3 right = Vec3.Cross(up, forward).Normalized;
            up = Vec3.Cross(forward, right).Normalized;

            float width = Math.Abs(right.X) * sx + Math.Abs(right.Y) * sy + Math.Abs(right.Z) * sz;
            float height = Math.Abs(up.X) * sx + Math.Abs(up.Y) * sy + Math.Abs(up.Z) * sz;

            return new PageBasis
            {
                Center = boundsCenter,
                Right = right,
                Up = up,
                FrontNormal = frontNormal,
                Width = width > 1e-4f ? width : 0.25f,
                Height = height > 1e-4f ? height : 0.35f,
            };
        }
    }
}
