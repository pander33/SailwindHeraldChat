using System;
using System.Collections.Generic;
using SailwindHeraldChat.Core;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Passive reconstruction of a validated visible display list. One disabled
    /// offscreen camera; canvas active only while baking. No interactive UI,
    /// pointer, input, event system, model, item geometry or network.
    /// </summary>
    internal sealed class HeraldMirroredPageTexture : IDisposable
    {
        private sealed class Slot
        {
            public RectTransform Clip;
            public Text Text;
            public Image Image;
        }

        private readonly HeraldParchmentUi _assets;
        private readonly List<Slot> _slots = new List<Slot>(64);
        private GameObject _canvasRoot, _cameraRoot;
        private RectTransform _page;
        private Camera _camera;
        private RenderTexture _texture;
        private HeraldViewDisplayList _last;
        private bool _disposed;
        private float _nextBuildAt;

        internal HeraldMirroredPageTexture(HeraldParchmentUi assets)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        }

        // C owns proximity/lease validation and calls this only for an
        // accepted visible snapshot. An unchanged list does not rebake.
        internal Texture EnsureRendered(HeraldViewDisplayList list)
        {
            if (_disposed || list == null || Time.unscaledTime < _nextBuildAt) return null;
            if (ReferenceEquals(list, _last) && _texture != null && _texture.IsCreated()) return _texture;
            try
            {
                EnsureBuilt();
                if (!_texture.IsCreated() && !_texture.Create()) throw new InvalidOperationException("Mirror texture allocation failed.");
                _canvasRoot.SetActive(true);
                for (int i = 0; i < list.Count; i++)
                {
                    if (i == _slots.Count) _slots.Add(NewSlot());
                    PaintSlot(_slots[i], list[i]);
                }
                for (int i = list.Count; i < _slots.Count; i++)
                {
                    if (_slots[i].Text != null) _slots[i].Text.text = "";
                    _slots[i].Clip.gameObject.SetActive(false);
                }
                Canvas.ForceUpdateCanvases();
                _camera.Render();
                _last = list;
                _nextBuildAt = 0f;
                return _texture;
            }
            catch (Exception)
            {
                // A failed new view cannot be represented by an older reader's
                // private page. Invalidate the RT immediately; C drops lease.
                ReleaseBuildResources();
                _nextBuildAt = Time.unscaledTime + 0.25f;
                return null;
            }
            finally
            {
                if (_canvasRoot != null) _canvasRoot.SetActive(false);
            }
        }

        private void EnsureBuilt()
        {
            if (_cameraRoot != null && _camera != null && _canvasRoot != null && _page != null && _texture != null) return;
            // Do not overwrite any half-built object on retry. Roots are
            // tracked immediately even if AddComponent or subsequent setup fails.
            ReleaseBuildResources();
            _assets.EnsureMirrorAssets();
            _cameraRoot = new GameObject("SailwindHeraldChat_MirrorBaker");
            _cameraRoot.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(_cameraRoot);
            _cameraRoot.transform.position = new Vector3(0f, -12000f, 0f);
            _camera = _cameraRoot.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.stereoTargetEye = StereoTargetEyeMask.None;
            _camera.orthographic = true;
            _camera.nearClipPlane = 0.9f;
            _camera.farClipPlane = 1.1f;
            _camera.cullingMask = 1 << 5;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(.14f, .08f, .04f, 0f);
            _texture = new RenderTexture(HeraldViewDisplayList.CanvasSize, HeraldViewDisplayList.CanvasSize, 0,
                RenderTextureFormat.ARGB32)
            {
                name = "SailwindHeraldChat_MirroredPageTexture",
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            _camera.targetTexture = _texture;

            _canvasRoot = new GameObject("SailwindHeraldChat_MirrorCanvas", typeof(RectTransform));
            _canvasRoot.SetActive(false);
            _canvasRoot.hideFlags = HideFlags.HideAndDontSave;
            _canvasRoot.layer = 5;
            UnityEngine.Object.DontDestroyOnLoad(_canvasRoot);
            var canvas = _canvasRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _camera;
            canvas.planeDistance = 1f;
            _page = NewRect("MirrorSheet", _canvasRoot.transform);
            _page.anchorMin = _page.anchorMax = new Vector2(.5f, .5f);
            _page.pivot = new Vector2(.5f, .5f);
            _page.anchoredPosition = Vector2.zero;
            _page.sizeDelta = new Vector2(HeraldViewDisplayList.CanvasSize, HeraldViewDisplayList.CanvasSize);
            _canvasRoot.SetActive(false);
        }

        private Slot NewSlot()
        {
            RectTransform root = NewRect("DrawClip", _page);
            root.gameObject.AddComponent<RectMask2D>();
            return new Slot { Clip = root };
        }

        private void PaintSlot(Slot slot, HeraldViewCommand c)
        {
            slot.Clip.gameObject.SetActive(true);
            SetRect(slot.Clip, c.Clip.X, c.Clip.Y, c.Clip.Width, c.Clip.Height);
            int x = c.Rect.X - c.Clip.X, y = c.Rect.Y - c.Clip.Y;
            Color32 tint = new Color32((byte)c.Rgba, (byte)(c.Rgba >> 8), (byte)(c.Rgba >> 16), (byte)(c.Rgba >> 24));
            if (c.Role == HeraldViewRole.Text)
            {
                if (slot.Image != null) slot.Image.gameObject.SetActive(false);
                if (slot.Text == null)
                {
                    var r = NewRect("TextInk", slot.Clip);
                    slot.Text = r.gameObject.AddComponent<Text>();
                    slot.Text.supportRichText = false;
                    slot.Text.raycastTarget = false;
                    // Line runs are already wrapped by the sender's rendered
                    // viewport. Never reflow private text into other rows.
                    slot.Text.horizontalOverflow = HorizontalWrapMode.Overflow;
                    slot.Text.verticalOverflow = VerticalWrapMode.Overflow;
                }
                slot.Text.gameObject.SetActive(true);
                SetRect(slot.Text.rectTransform, x, y, c.Rect.Width, c.Rect.Height);
                slot.Text.font = _assets.MirrorFont(c.Font);
                slot.Text.fontSize = c.Size;
                slot.Text.fontStyle = (FontStyle)c.Style;
                slot.Text.alignment = (TextAnchor)c.Anchor;
                slot.Text.color = tint;
                slot.Text.text = c.Text;
            }
            else
            {
                if (slot.Text != null)
                {
                    slot.Text.text = "";
                    slot.Text.gameObject.SetActive(false);
                }
                if (slot.Image == null)
                {
                    var r = NewRect("ImageInk", slot.Clip);
                    slot.Image = r.gameObject.AddComponent<Image>();
                    slot.Image.raycastTarget = false;
                }
                slot.Image.gameObject.SetActive(true);
                SetRect(slot.Image.rectTransform, x, y, c.Rect.Width, c.Rect.Height);
                slot.Image.sprite = _assets.MirrorSprite(c.Role);
                if (slot.Image.sprite == null) throw new InvalidOperationException("Mirror sprite is unavailable.");
                slot.Image.type = IsSliced(c.Role) ? Image.Type.Sliced : Image.Type.Simple;
                slot.Image.color = tint;
            }
        }

        private static bool IsSliced(HeraldViewRole role)
            => role == HeraldViewRole.Pill || role == HeraldViewRole.TabActive || role == HeraldViewRole.TabInactive ||
               role == HeraldViewRole.ComposerIdle || role == HeraldViewRole.ComposerActive || role == HeraldViewRole.SystemBanner;

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            try
            {
                go.layer = 5;
                var rect = go.GetComponent<RectTransform>();
                rect.SetParent(parent, false);
                return rect;
            }
            catch
            {
                UnityEngine.Object.Destroy(go);
                throw;
            }
        }

        private static void SetRect(RectTransform rect, int x, int y, int width, int height)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private void ClearSlotStrings()
        {
            foreach (Slot slot in _slots)
                if (slot.Text != null) slot.Text.text = "";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseBuildResources();
        }

        private void ReleaseBuildResources()
        {
            _last = null;
            ClearSlotStrings();
            _slots.Clear();
            if (_camera != null) _camera.targetTexture = null;
            _camera = null;
            if (_cameraRoot != null)
            {
                UnityEngine.Object.Destroy(_cameraRoot);
                _cameraRoot = null;
            }
            if (_texture != null)
            {
                _texture.Release();
                UnityEngine.Object.Destroy(_texture);
                _texture = null;
            }
            if (_canvasRoot != null)
            {
                UnityEngine.Object.Destroy(_canvasRoot);
                _canvasRoot = null;
            }
            _page = null;
        }
    }
}
