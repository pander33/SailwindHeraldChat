#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SailwindHeraldChat.Core
{
    // Bounded, inert display list. Coordinates are page pixels with top-left origin.
    // No model, item identity, input, URLs, resources by name or textures on the wire.
    public enum HeraldViewRole : byte
    {
        Text = 1, Flat = 2, Parchment = 3, WaxSeal = 4, Circle = 5, Pill = 6,
        TabActive = 7, TabInactive = 8, ComposerIdle = 9, ComposerActive = 10, SystemBanner = 11
    }

    public readonly struct HeraldViewRect
    {
        public readonly int X, Y, Width, Height;
        public HeraldViewRect(int x, int y, int width, int height)
        { X = x; Y = y; Width = width; Height = height; }
        public int Right => X + Width;
        public int Bottom => Y + Height;
        public bool HasArea => Width > 0 && Height > 0;
        public bool Contains(HeraldViewRect other) => other.HasArea && other.X >= X && other.Y >= Y &&
            other.Right <= Right && other.Bottom <= Bottom;
        public HeraldViewRect Intersect(HeraldViewRect other)
        {
            int x = Math.Max(X, other.X), y = Math.Max(Y, other.Y);
            return new HeraldViewRect(x, y, Math.Max(0, Math.Min(Right, other.Right) - x),
                Math.Max(0, Math.Min(Bottom, other.Bottom) - y));
        }
    }

    public readonly struct HeraldViewCommand
    {
        public readonly HeraldViewRole Role;
        public readonly HeraldViewRect Rect, Clip;
        // RGBA byte channels, packed red in lowest byte; no arbitrary shader.
        public readonly uint Rgba;
        // font=0 body, 1 display; Unity font-style values 0..3, anchor=0 top-left.
        public readonly byte Font, Size, Style, Anchor;
        public readonly string Text;

        public HeraldViewCommand(HeraldViewRole role, HeraldViewRect rect, HeraldViewRect clip, uint rgba,
            byte font = 0, byte size = 0, byte style = 0, byte anchor = 0, string text = null)
        {
            Role = role; Rect = rect; Clip = clip; Rgba = rgba;
            Font = font; Size = size; Style = style; Anchor = anchor; Text = text ?? "";
        }
    }

    public sealed class HeraldViewDisplayList
    {
        public const byte Schema = 1;
        public const int CanvasSize = 860, MaxCommands = 128, MaxPayload = 12 * 1024, MaxTextBytes = 1024;
        private const int HeaderBytes = 3, CommandBytes = 27;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly HeraldViewRect Canvas = new HeraldViewRect(0, 0, CanvasSize, CanvasSize);
        private readonly HeraldViewCommand[] _commands;
        private HeraldViewDisplayList(HeraldViewCommand[] commands) { _commands = commands; }
        public int Count => _commands.Length;
        public HeraldViewCommand this[int i] => _commands[i];

        public static bool TryEncode(IReadOnlyList<HeraldViewCommand> commands, out byte[] payload)
        {
            payload = null;
            if (commands == null || commands.Count < 1 || commands.Count > MaxCommands) return false;
            try
            {
                using var buffer = new MemoryStream(2048);
                using var writer = new BinaryWriter(buffer, StrictUtf8, true);
                writer.Write(Schema);
                writer.Write((ushort)commands.Count);
                bool hasVisibleText = false;
                for (int i = 0; i < commands.Count; i++)
                {
                    HeraldViewCommand c = commands[i];
                    if (!Validate(c, out int textBytes) || buffer.Length + CommandBytes + textBytes > MaxPayload)
                        return false;
                    if (!hasVisibleText) hasVisibleText = HasMeaningfulText(c);
                    writer.Write((byte)c.Role);
                    WriteRect(writer, c.Rect);
                    WriteRect(writer, c.Clip);
                    writer.Write(c.Rgba);
                    writer.Write(c.Font); writer.Write(c.Size); writer.Write(c.Style); writer.Write(c.Anchor);
                    writer.Write((ushort)textBytes);
                    if (textBytes > 0) writer.Write(StrictUtf8.GetBytes(c.Text));
                }
                // The native branded leaf is preferable to a blank drawing
                // composed solely of decoration when all text maps fail.
                if (!hasVisibleText) return false;
                writer.Flush();
                payload = buffer.ToArray();
                return true;
            }
            catch (Exception e) when (e is ArgumentException || e is IOException) { return false; }
        }

        public static bool TryDecode(byte[] payload, out HeraldViewDisplayList list)
        {
            list = null;
            if (payload == null || payload.Length < HeaderBytes + CommandBytes || payload.Length > MaxPayload) return false;
            try
            {
                using var buffer = new MemoryStream(payload, false);
                using var reader = new BinaryReader(buffer, StrictUtf8, false);
                if (reader.ReadByte() != Schema) return false;
                int count = reader.ReadUInt16();
                if (count < 1 || count > MaxCommands || count * CommandBytes > payload.Length - HeaderBytes) return false;
                var commands = new HeraldViewCommand[count];
                bool hasVisibleText = false;
                for (int i = 0; i < count; i++)
                {
                    if (buffer.Length - buffer.Position < CommandBytes) return false;
                    var role = (HeraldViewRole)reader.ReadByte();
                    var rect = ReadRect(reader);
                    var clip = ReadRect(reader);
                    uint color = reader.ReadUInt32();
                    byte font = reader.ReadByte(), size = reader.ReadByte(), style = reader.ReadByte(), anchor = reader.ReadByte();
                    int textBytes = reader.ReadUInt16();
                    if (textBytes > MaxTextBytes || textBytes > buffer.Length - buffer.Position) return false;
                    string text = textBytes == 0 ? "" : StrictUtf8.GetString(reader.ReadBytes(textBytes));
                    var c = new HeraldViewCommand(role, rect, clip, color, font, size, style, anchor, text);
                    if (!Validate(c, out int actual) || actual != textBytes) return false;
                    if (!hasVisibleText) hasVisibleText = HasMeaningfulText(c);
                    commands[i] = c;
                }
                if (!hasVisibleText || buffer.Position != buffer.Length) return false;
                list = new HeraldViewDisplayList(commands);
                return true;
            }
            catch (Exception e) when (e is ArgumentException || e is IOException) { return false; }
        }

        private static bool Validate(HeraldViewCommand c, out int textBytes)
        {
            textBytes = 0;
            if (c.Role < HeraldViewRole.Text || c.Role > HeraldViewRole.SystemBanner ||
                c.Rect.X < -CanvasSize || c.Rect.Y < -CanvasSize ||
                c.Rect.X > CanvasSize || c.Rect.Y > CanvasSize ||
                c.Rect.Width < 1 || c.Rect.Height < 1 ||
                c.Rect.Width > 2 * CanvasSize || c.Rect.Height > 2 * CanvasSize ||
                c.Clip.X < 0 || c.Clip.Y < 0 || c.Clip.X > CanvasSize || c.Clip.Y > CanvasSize ||
                c.Clip.Width < 1 || c.Clip.Height < 1 || c.Clip.Width > CanvasSize || c.Clip.Height > CanvasSize ||
                !Canvas.Contains(c.Clip) || !c.Rect.Contains(c.Clip) || (c.Rgba >> 24) == 0)
                return false;
            if (c.Role != HeraldViewRole.Text)
                return c.Font == 0 && c.Size == 0 && c.Style == 0 && c.Anchor == 0 && c.Text.Length == 0;
            if (c.Font > 1 || c.Size < 11 || c.Size > 34 || c.Style > 3 || c.Anchor > 8 ||
                c.Text.Length == 0 || c.Text.Length > MaxTextBytes) return false;
            // Literal text only. No embedded control commands; Unicode/IME text is allowed.
            foreach (char ch in c.Text)
                if (char.IsControl(ch) && ch != '\n' && ch != '\t') return false;
            textBytes = StrictUtf8.GetByteCount(c.Text);
            return textBytes > 0 && textBytes <= MaxTextBytes;
        }

        private static bool HasMeaningfulText(HeraldViewCommand c)
        {
            if (c.Role != HeraldViewRole.Text) return false;
            for (int i = 0; i < c.Text.Length; i++)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c.Text, i);
                // No standalone whitespace, format/joiner/variation marks,
                // or combining marks can make an otherwise blank view valid.
                switch (category)
                {
                    case UnicodeCategory.SpaceSeparator:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.NonSpacingMark:
                    case UnicodeCategory.SpacingCombiningMark:
                    case UnicodeCategory.EnclosingMark:
                    case UnicodeCategory.Surrogate:
                    case UnicodeCategory.OtherNotAssigned:
                        break;
                    default:
                        return true;
                }
                if (char.IsHighSurrogate(c.Text[i])) i++; // strict UTF8 validation already proved the pair
            }
            return false;
        }

        private static void WriteRect(BinaryWriter writer, HeraldViewRect r)
        {
            writer.Write((short)r.X); writer.Write((short)r.Y);
            writer.Write((ushort)r.Width); writer.Write((ushort)r.Height);
        }
        private static HeraldViewRect ReadRect(BinaryReader reader) =>
            new HeraldViewRect(reader.ReadInt16(), reader.ReadInt16(), reader.ReadUInt16(), reader.ReadUInt16());
    }

    public readonly struct HeraldViewTextElement
    {
        public readonly int SourceStart, SourceLength, GlyphStart, GlyphLength;
        public HeraldViewTextElement(int sourceStart, int sourceLength, int glyphStart, int glyphLength)
        { SourceStart = sourceStart; SourceLength = sourceLength; GlyphStart = glyphStart; GlyphLength = glyphLength; }
    }

    public readonly struct HeraldViewGlyph
    {
        public readonly int Line;
        public readonly HeraldViewRect Ink;
        public HeraldViewGlyph(int line, HeraldViewRect ink) { Line = line; Ink = ink; }
    }

    public readonly struct HeraldViewTextRun
    {
        public readonly int SourceStart, SourceLength, FirstGlyph, LastGlyph, Line;
        public readonly HeraldViewRect Ink;
        public HeraldViewTextRun(int start, int length, int firstGlyph, int lastGlyph, int line, HeraldViewRect ink)
        { SourceStart = start; SourceLength = length; FirstGlyph = firstGlyph; LastGlyph = lastGlyph; Line = line; Ink = ink; }
    }

    // Source mapping is accepted only when the generator proves a complete
    // UTF-16 or Unicode-scalar stream. Ambiguous truncation/invalid surrogates
    // cannot reveal characters from outside the rendered view. Combining marks,
    // surrogate pairs and joiner sequences are indivisible elements.
    public static class HeraldViewTextFragments
    {
        public static bool TryMap(string text, int generatedCount, List<HeraldViewTextElement> output)
        {
            output.Clear();
            if (string.IsNullOrEmpty(text) || generatedCount <= 0) return false;
            int scalars = 0;
            for (int i = 0; i < text.Length; i++, scalars++)
            {
                if (char.IsHighSurrogate(text[i]))
                {
                    if (++i >= text.Length || !char.IsLowSurrogate(text[i])) return false;
                }
                else if (char.IsLowSurrogate(text[i])) return false;
            }
            bool utf16 = generatedCount == text.Length;
            if (!utf16 && generatedCount != scalars) return false;
            int glyph = 0;
            var elements = StringInfo.GetTextElementEnumerator(text);
            int start = -1, length = 0, glyphLength = 0;
            bool joinNext = false;
            while (elements.MoveNext())
            {
                int at = elements.ElementIndex;
                string element = elements.GetTextElement();
                int n = utf16 ? element.Length : CountScalars(element);
                bool merge = start >= 0 && (joinNext || element[0] == '\u200d' || IsVariationSelector(element[0]));
                if (!merge && start >= 0)
                {
                    output.Add(new HeraldViewTextElement(start, length, glyph - glyphLength, glyphLength));
                    start = -1; length = glyphLength = 0;
                }
                if (start < 0) start = at;
                length += element.Length; glyphLength += n; glyph += n;
                joinNext = element[element.Length - 1] == '\u200d';
            }
            if (start >= 0) output.Add(new HeraldViewTextElement(start, length, glyph - glyphLength, glyphLength));
            if (glyph == generatedCount) return true;
            output.Clear(); return false;
        }

        public static bool SameSource(string expected, string generated)
            => expected != null && generated != null && string.Equals(expected, generated, StringComparison.Ordinal);

        public static bool HasGeneratedSource(string expected, string generated, bool generationSucceeded)
            => generationSucceeded && SameSource(expected, generated);

        public static bool Visible(HeraldViewRect ink, HeraldViewRect clip, HeraldViewRect occluder)
            => clip.Contains(ink) && (!occluder.HasArea || !occluder.Intersect(ink).HasArea);

        // Only complete graphemes with their actual generated ink entirely
        // inside the visible mask are eligible. No hidden prefix/suffix or
        // characters behind an opaque overlay can survive in a run.
        public static bool TrySelectRuns(string source, IReadOnlyList<HeraldViewTextElement> elements,
            IReadOnlyList<HeraldViewGlyph> glyphs, HeraldViewRect clip, HeraldViewRect occluder, List<HeraldViewTextRun> output)
        {
            output.Clear();
            if (string.IsNullOrEmpty(source) || elements == null || glyphs == null) return false;
            int start = -1, end = -1, first = -1, last = -1, runLine = -1;
            HeraldViewRect runInk = default(HeraldViewRect);
            int nextSource = 0, nextGlyph = 0;
            for (int i = 0; i < elements.Count; i++)
            {
                HeraldViewTextElement element = elements[i];
                if (element.SourceStart != nextSource || element.GlyphStart != nextGlyph || element.SourceLength <= 0 ||
                    element.GlyphLength <= 0 || element.SourceLength > source.Length - nextSource ||
                    element.GlyphLength > glyphs.Count - nextGlyph)
                { output.Clear(); return false; }
                nextSource += element.SourceLength; nextGlyph += element.GlyphLength;
                int line = glyphs[element.GlyphStart].Line;
                bool sameLine = line >= 0;
                bool whitespace = true, control = false;
                for (int j = element.SourceStart; j < nextSource; j++)
                {
                    if (!char.IsWhiteSpace(source[j])) whitespace = false;
                    if (char.IsControl(source[j]) && source[j] != '\t') control = true;
                }
                HeraldViewRect ink = default(HeraldViewRect);
                for (int j = element.GlyphStart; j < nextGlyph; j++)
                {
                    if (glyphs[j].Line != line) sameLine = false;
                    ink = Union(ink, glyphs[j].Ink);
                }
                bool visible = sameLine && !control && Visible(ink, clip, occluder);
                if (!visible || line != runLine)
                {
                    // An invisible space can bridge adjacent visible ink
                    // within one line, but cannot export leading/trailing,
                    // newline or any non-whitespace hidden character.
                    if (!visible && whitespace && !control && sameLine && line == runLine && start >= 0)
                        continue;
                    if (start >= 0) output.Add(new HeraldViewTextRun(start, end - start, first, last, runLine, runInk));
                    start = end = first = last = runLine = -1;
                    runInk = default(HeraldViewRect);
                }
                if (!visible) continue;
                if (start < 0)
                { start = element.SourceStart; first = element.GlyphStart; runLine = line; }
                end = nextSource; last = nextGlyph - 1; runInk = Union(runInk, ink);
            }
            if (nextSource != source.Length || nextGlyph != glyphs.Count)
            { output.Clear(); return false; }
            if (start >= 0) output.Add(new HeraldViewTextRun(start, end - start, first, last, runLine, runInk));
            return true;
        }

        private static HeraldViewRect Union(HeraldViewRect a, HeraldViewRect b)
        {
            if (!a.HasArea) return b;
            if (!b.HasArea) return a;
            int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            return new HeraldViewRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
        }

        private static int CountScalars(string value)
        {
            int count = 0;
            foreach (char ch in value) if (!char.IsLowSurrogate(ch)) count++;
            return count;
        }
        private static bool IsVariationSelector(char ch) => ch >= '\ufe00' && ch <= '\ufe0f';
    }
}
