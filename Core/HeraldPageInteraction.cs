using System;
using System.Globalization;

namespace SailwindHeraldChat.Core
{
    // Geometry and input decisions separate from Unity so the edge cases can be tested offline.
    public static class HeraldPageInteraction
    {
        public static bool TryPageUv(float localX, float localY, float minX, float minY, float width, float height,
            float scaleX, float scaleY, float offsetX, float offsetY, out float u, out float v)
        {
            u = v = 0f;
            if (!(width > 0f && height > 0f)) return false;
            float x = (localX - minX) / width;
            float y = (localY - minY) / height;
            if (!(x >= 0f && x <= 1f && y >= 0f && y <= 1f)) return false;
            u = x * scaleX + offsetX;
            v = y * scaleY + offsetY;
            return u >= 0f && u <= 1f && v >= 0f && v <= 1f;
        }

        public static string DeleteTextElement(string value, int anchor, int focus, bool forward, out int caret)
        {
            value = value ?? "";
            int start = Math.Max(0, Math.Min(value.Length, Math.Min(anchor, focus)));
            int end = Math.Max(0, Math.Min(value.Length, Math.Max(anchor, focus)));
            if (start == end && (forward ? end == value.Length : start == 0))
            {
                caret = start;
                return value;
            }

            int[] elements = StringInfo.ParseCombiningCharacters(value);
            for (int i = 0; i < elements.Length; i++)
            {
                int left = elements[i];
                int right = i + 1 < elements.Length ? elements[i + 1] : value.Length;
                if (start == end &&
                    ((left < start && start < right) || (forward && left == start) || (!forward && right == start)))
                {
                    start = left;
                    end = right;
                    break;
                }

                if (left < start && start < right) start = left;
                if (left < end && end < right) end = right;
            }
            caret = start;
            return value.Remove(start, end - start);
        }
    }

    public sealed class HeraldImeGuard
    {
        private int _lastCompositionFrame = int.MinValue;
        private bool _requiresSubmitRelease;

        public void Observe(int frame, bool composing, bool submitHeld)
        {
            if (composing) _lastCompositionFrame = frame;
            if (!submitHeld) _requiresSubmitRelease = false;
            else if (IsCompositionBoundary(frame)) _requiresSubmitRelease = true;
        }

        // A commit can clear compositionString before the same key event reaches InputField.
        public bool IsCompositionBoundary(int frame)
            => _lastCompositionFrame == frame || _lastCompositionFrame == frame - 1;

        public bool BlocksSubmit(int frame) => IsCompositionBoundary(frame) || _requiresSubmitRelease;

        public void Reset()
        {
            _lastCompositionFrame = int.MinValue;
            _requiresSubmitRelease = false;
        }
    }
}
