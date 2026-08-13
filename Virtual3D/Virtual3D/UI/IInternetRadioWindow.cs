using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.UI;
using Virtual3D.Draw;
using ManagedBass;
using Font = Virtual3D.Draw.Font;
using StbImageSharp;

namespace VirtualEditor.UI
{
    public record RadioStation(
        string name,
        string url_resolved,
        string tags,
        string favicon
    );

    // ─────────────────────────────────────────────────────────────────────────────
    // Custom list view with per-item icon support
    // ─────────────────────────────────────────────────────────────────────────────
    public class RadioListView : UIControl
    {
        public struct Item
        {
            public string  Label;
            public string  Url;
            public Tex2D?  Icon;
        }

        private readonly IScrollContainer _scroller;
        private readonly RadioListContent _content;
        private readonly List<Item>       _items = new();

        public int SelectedIndex { get; private set; } = -1;
        public Action<int, string>? OnItemDoubleClicked;
        public float ItemHeight { get; set; } = 80f;

        public string ActiveUrl      { get; set; } = "";
        public string ActiveSongInfo { get; set; } = "";

        public RadioListView()
        {
            AcceptsChildren = true;
            BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 1.0f);
            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
            _content  = new RadioListContent(this);
            _scroller.SetContent(_content);
            AddChild(_scroller);
        }

        public void AddItem(string label, string url, Tex2D? icon = null)
        {
            _items.Add(new Item { Label = label, Url = url, Icon = icon });
            _content.UpdateHeight();
        }

        /// <summary>Set an icon on an item matched by URL (URL-stable across reorderings).</summary>
        public void SetIconByUrl(string url, Tex2D? icon)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Url == url)
                {
                    var it = _items[i]; it.Icon = icon; _items[i] = it;
                    return;
                }
            }
        }

        /// <summary>Remove an item by URL. Returns true if removed.</summary>
        public bool RemoveItemByUrl(string url)
        {
            int idx = _items.FindIndex(i => i.Url == url);
            if (idx < 0) return false;
            _items.RemoveAt(idx);
            if (SelectedIndex == idx)       SelectedIndex = -1;
            else if (SelectedIndex > idx)   SelectedIndex--;
            _content.UpdateHeight();
            return true;
        }

        public void ClearItems()
        {
            _items.Clear();
            SelectedIndex = -1;
            _content.UpdateHeight();
        }

        public int Count => _items.Count;

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            _scroller.Size = Size;
            _content.Size  = new Vector2(Size.X, _content.Size.Y);
            _scroller.UpdateLayout();
        }

        public override bool OnMouseWheel(Vector2 scroll) => _scroller.OnMouseWheel(scroll);

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (BackgroundColor.W > 0)
                renderer.DrawRect(Vector2.Zero, Size, BackgroundColor, null);
            renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.2f, 0.2f, 0.25f, 1.0f), 1.0f);
            foreach (var c in Children)
                if (c is UIControl u && u.IsVisible) u.Render(renderer, font);
        }

        // ── Nested content control ────────────────────────────────────────────────
        private class RadioListContent : UIControl
        {
            private readonly RadioListView _parent;
            private int _hoverIndex = -1;
            private static readonly Vector4 _selectedCol = new(0.20f, 0.40f, 0.80f, 1.0f);
            private static readonly Vector4 _hoverCol    = new(0.18f, 0.18f, 0.22f, 1.0f);
            private static readonly Vector4 _normalCol   = new(0.10f, 0.10f, 0.12f, 1.0f);

            public RadioListContent(RadioListView parent) { _parent = parent; AcceptsChildren = false; }

            public void UpdateHeight() => Size = new Vector2(Size.X, _parent._items.Count * _parent.ItemHeight);

            private void UpdateHover()
            {
                _hoverIndex = (int)(LocalMouseHit.Y / _parent.ItemHeight);
                if (_hoverIndex < 0 || _hoverIndex >= _parent._items.Count) _hoverIndex = -1;
            }

            public override void OnMouseMove(Vector2 pos) { base.OnMouseMove(pos); UpdateHover(); }
            public override void OnMouseLeave()           { base.OnMouseLeave(); _hoverIndex = -1; }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left) return;
                UpdateHover();
                if (_hoverIndex >= 0) _parent.SelectedIndex = _hoverIndex;
            }

            public override void OnDoubleClick(MouseButton button)
            {
                base.OnDoubleClick(button);
                if (button != MouseButton.Left) return;
                UpdateHover();
                if (_hoverIndex >= 0 && _hoverIndex < _parent._items.Count)
                    _parent.OnItemDoubleClicked?.Invoke(_hoverIndex, _parent._items[_hoverIndex].Url);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                float ih      = _parent.ItemHeight;
                float iconS   = ih - 10f;
                Font? f       = font ?? GameUI.CurrentFont;
                float nameScale = 0.92f;
                float subScale  = 0.76f;

                for (int i = 0; i < _parent._items.Count; i++)
                {
                    var item = _parent._items[i];
                    Vector2 pos  = new(0, i * ih);
                    Vector2 size = new(Size.X, ih);

                    bool isActive = item.Url == _parent.ActiveUrl && !string.IsNullOrEmpty(_parent.ActiveUrl);
                    bool sel      = (i == _parent.SelectedIndex);

                    Vector4 bg = isActive
                        ? new Vector4(0.12f, 0.26f, 0.50f, 1.0f)
                        : (sel ? _selectedCol : (i == _hoverIndex ? _hoverCol : _normalCol));
                    renderer.DrawRect(pos, size, bg, null);

                    if (isActive)
                        renderer.DrawRect(pos, new Vector2(4, ih), new Vector4(0.35f, 0.72f, 1.0f, 1.0f), null);
                    else if (sel)
                        renderer.DrawRect(pos, new Vector2(3, ih), new Vector4(0.25f, 0.55f, 0.95f, 1.0f), null);

                    renderer.DrawRect(new Vector2(pos.X, pos.Y + ih - 1), new Vector2(size.X, 1),
                        new Vector4(0.18f, 0.18f, 0.22f, 1.0f), null);

                    float leftX = pos.X + 8f;
                    if (item.Icon != null && !item.Icon.IsLoading)
                    {
                        Vector2 iconPos = new(leftX, pos.Y + (ih - iconS) * 0.5f);
                        renderer.DrawRect(iconPos - new Vector2(2), new Vector2(iconS + 4),
                            new Vector4(0.06f, 0.06f, 0.08f, 1f), null);
                        renderer.DrawRect(iconPos, new Vector2(iconS, iconS),
                            Vector4.One, item.Icon, BlendMode.Alpha);
                        leftX += iconS + 10f;
                    }
                    else
                    {
                        renderer.DrawRect(new Vector2(leftX, pos.Y + (ih - iconS) * 0.5f),
                            new Vector2(iconS, iconS), new Vector4(0.18f, 0.18f, 0.22f, 1.0f), null);
                        leftX += iconS + 10f;
                    }

                    if (f == null) continue;

                    float nameH  = f.Height * nameScale;
                    float subH   = f.Height * subScale;
                    float totalH = nameH + 6f + subH;
                    float startY = pos.Y + (ih - totalH) * 0.5f;

                    f.DrawString(renderer, item.Label, new Vector2(leftX, startY + f.Ascent * nameScale),
                        nameScale, Vector4.One);

                    string subtitle;
                    Vector4 subColor;
                    if (isActive && !string.IsNullOrEmpty(_parent.ActiveSongInfo))
                    {
                        subtitle = _parent.ActiveSongInfo;
                        subColor = new Vector4(0.55f, 0.88f, 1.00f, 1.0f);
                    }
                    else
                    {
                        subtitle = ExtractGenre(item.Label);
                        subColor = new Vector4(0.55f, 0.55f, 0.60f, 1.0f);
                    }

                    if (!string.IsNullOrEmpty(subtitle))
                        f.DrawString(renderer, subtitle,
                            new Vector2(leftX, startY + nameH + 6f + f.Ascent * subScale),
                            subScale, subColor);
                }
            }

            private static string ExtractGenre(string label)
            {
                int lb = label.LastIndexOf('['), rb = label.LastIndexOf(']');
                return (lb >= 0 && rb > lb) ? label.Substring(lb + 1, rb - lb - 1).Trim() : "";
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Vertical volume slider
    // ─────────────────────────────────────────────────────────────────────────────
    public class IVerticalVolumeSlider : UIControl
    {
        private float _value = 0.5f;
        public float Value
        {
            get => _value;
            set { float c = Math.Clamp(value, 0f, 1f); if (_value != c) { _value = c; OnValueChanged?.Invoke(_value); } }
        }

        public Action<float>? OnValueChanged;
        private bool _isDragging;

        public IVerticalVolumeSlider() { Size = new Vector2(24, 100); CanBeEdited = true; }

        public override void OnMouseDown(MouseButton b) { base.OnMouseDown(b); if (b == MouseButton.Left) { _isDragging = true; UpdateFromMouse(); } }
        public override void OnMouseMove(Vector2 p) { base.OnMouseMove(p); if (_isDragging && GameUI.MouseLockedControl == this) UpdateFromMouse(); }
        public override void OnMouseUp(MouseButton b) { base.OnMouseUp(b); if (b == MouseButton.Left) _isDragging = false; }

        private void UpdateFromMouse()
        {
            float inset = 4f, h = Math.Max(1f, Size.Y - inset * 2f);
            Value = Math.Clamp(1f - (LocalMouseHit.Y - inset) / h, 0f, 1f);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme; Vector4 ac = theme.TabActiveHeaderLineColor;
            renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.12f, 0.12f, 0.15f, 0.95f), null);
            renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.25f, 0.25f, 0.3f, 1f), 1f);
            float inset = 4f, tw = 6f, th = Size.Y - inset * 2f;
            Vector2 tpos = new((Size.X - tw) * .5f, inset);
            renderer.DrawRect(tpos, new Vector2(tw, th), new Vector4(0.08f, 0.08f, 0.1f, 1f), null);
            float fh = th * Value;
            renderer.DrawRect(new Vector2(tpos.X, tpos.Y + th - fh), new Vector2(tw, fh), ac, null);
            float hh = 8f, hw = Size.X - 4f;
            float hy = Math.Clamp(tpos.Y + th - fh - hh * .5f, tpos.Y, tpos.Y + th - hh);
            renderer.DrawRect(new Vector2(2f, hy), new Vector2(hw, hh), new Vector4(0.8f, 0.8f, 0.8f, 1f), null);
            renderer.DrawRectOutline(new Vector2(2f, hy), new Vector2(hw, hh), Vector4.One, 1f);
        }

        public override void ResetInteractionState() { base.ResetInteractionState(); _isDragging = false; }
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Main Internet Radio Window
    // ─────────────────────────────────────────────────────────────────────────────
    public class IInternetRadioWindow : IWindow
    {
        private const float ControlBarH = 50f;
        private const float MarginPx    = 4f;

        // ── Persistence ───────────────────────────────────────────────────────────
        private static string StationsFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VirtualEditor", "radio_stations.json");

        private static readonly JsonSerializerOptions _jsonOpts =
            new() { WriteIndented = true };

        // In-memory list kept in sync with the json file; all access under _stationsLock
        private readonly List<RadioStation> _savedStations = new();
        private readonly object             _stationsLock  = new();

        // ── Widgets ───────────────────────────────────────────────────────────────
        private readonly RadioListView           _listView;
        private readonly ILabel                  _statusLabel;
        private readonly IButton                 _btnPlayPause;
        private readonly IButton                 _btnVolume;
        private readonly IVerticalVolumeSlider   _volumeSlider;
        private readonly ILabel                  _marqueeLabel;
        private readonly RadioAudioEngine        _audioEngine;
        private readonly HttpClient              _httpClient;

        // ── Background→UI queues ─────────────────────────────────────────────────
        private readonly ConcurrentQueue<RadioStation>       _pendingAdd    = new();
        private readonly ConcurrentQueue<string>             _pendingRemove = new();  // URLs to remove
        private readonly ConcurrentQueue<(string url, Tex2D tex)> _pendingIcons = new();

        // ── Scan state ────────────────────────────────────────────────────────────
        private string?      _loadError;
        private volatile int _scanFound    = 0;
        private volatile bool _scanComplete = false;

        // ── Playback / marquee state ──────────────────────────────────────────────
        private string _songInfo       = "Not playing";
        private float  _songInfoTimer  = 0f;
        private float  _marqueeTimer   = 0f;
        private int    _marqueeCharOff = 0;
        private string _lastStation    = "";
        private string _lastStationUrl = "";
        private string _baseTitle      = "Internet Radio";

        public IInternetRadioWindow()
        {
            ApplyStandardChrome(new Vector2(450, 500), "Internet Radio");
            _baseTitle = Title;

            _audioEngine = new RadioAudioEngine();
            _httpClient  = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };

            _statusLabel = new ILabel
            {
                Text = "Loading stations...", Position = new Vector2(10, 10),
                Size = new Vector2(Size.X - 20, 20), IsVisible = true
            };
            AddChild(_statusLabel);

            _listView = new RadioListView
            {
                IsInternal = true, Position = new Vector2(MarginPx, MarginPx),
                Size = new Vector2(100, 100), IsVisible = false
            };
            _listView.OnItemDoubleClicked = (_, url) =>
            {
                _lastStationUrl = url;
                _lastStation    = url;
                _songInfo       = "Connecting...";
                _audioEngine.Play(url);
            };
            base.AddChild((Virtual3D.World.GameObject)_listView);

            _btnPlayPause = new IButton
            {
                Icon = ProceduralIcons.Play32, IconOnly = true, IsInternal = true,
                Size = new Vector2(36, 32), TintIcon = false, OnClick = () => _audioEngine.Pause()
            };
            base.AddChild((Virtual3D.World.GameObject)_btnPlayPause);

            _btnVolume = new IButton
            {
                Icon = ProceduralIcons.Audio32, IconOnly = true, IsInternal = true,
                Size = new Vector2(36, 32), TintIcon = false,
                OnClick = () => { _volumeSlider.IsVisible = !_volumeSlider.IsVisible; }
            };
            base.AddChild((Virtual3D.World.GameObject)_btnVolume);

            _volumeSlider = new IVerticalVolumeSlider
            {
                IsInternal = true, Size = new Vector2(24, 100),
                IsVisible = false, Value = _audioEngine.Volume
            };
            _volumeSlider.OnValueChanged = v => _audioEngine.Volume = v;
            base.AddChild((Virtual3D.World.GameObject)_volumeSlider);

            _marqueeLabel = new ILabel
            {
                Text = "Not playing", IsInternal = true,
                Size = new Vector2(200, 22), IsVisible = true
            };
            base.AddChild((Virtual3D.World.GameObject)_marqueeLabel);

            OnClose = () => { _audioEngine.Stop(); };

            Task.Run(LoadStationsAsync);
        }

        // ── Persistence helpers ───────────────────────────────────────────────────
        private static List<RadioStation> ReadFromFile()
        {
            try
            {
                if (!File.Exists(StationsFilePath)) return new();
                string json = File.ReadAllText(StationsFilePath);
                return JsonSerializer.Deserialize<List<RadioStation>>(json) ?? new();
            }
            catch { return new(); }
        }

        /// <summary>Write the current _savedStations list to disk (called under _stationsLock).</summary>
        private void FlushToDisk()
        {
            // Called while already holding _stationsLock — take a snapshot first
            List<RadioStation> snapshot;
            lock (_stationsLock) { snapshot = new(_savedStations); }
            Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(StationsFilePath)!);
                    File.WriteAllText(StationsFilePath,
                        JsonSerializer.Serialize(snapshot, _jsonOpts));
                }
                catch (Exception ex)
                { Console.WriteLine($"[Radio] Save failed: {ex.Message}"); }
            });
        }

        // ── Layout ────────────────────────────────────────────────────────────────
        private void LayoutRadioControls()
        {
            float topOffset = GetContentOffset();
            float contentH  = Size.Y - topOffset;
            float listH     = Math.Max(0, contentH - ControlBarH - MarginPx * 2);
            float listW     = Math.Max(0, Size.X - MarginPx * 2);
            float barY      = topOffset + listH + MarginPx * 2;

            if (_listView.IsVisible)
            {
                _listView.Position = new Vector2(MarginPx, topOffset + MarginPx);
                _listView.Size     = new Vector2(listW, listH);
            }
            else
            {
                _statusLabel.Position = new Vector2(10, topOffset + 10);
                _statusLabel.Size     = new Vector2(Math.Max(0, Size.X - 20), 20);
            }

            _btnPlayPause.Position = new Vector2(MarginPx, barY + (ControlBarH - _btnPlayPause.Size.Y) * .5f);
            _btnVolume.Position    = new Vector2(MarginPx + _btnPlayPause.Size.X + 4, barY + (ControlBarH - _btnVolume.Size.Y) * .5f);
            _volumeSlider.Position = new Vector2(
                _btnVolume.Position.X + (_btnVolume.Size.X - _volumeSlider.Size.X) * .5f,
                _btnVolume.Position.Y - _volumeSlider.Size.Y - 4);
            float mx = MarginPx + _btnPlayPause.Size.X + 4 + _btnVolume.Size.X + 8;
            _marqueeLabel.Position = new Vector2(mx, barY + (ControlBarH - 22) * .5f);
            _marqueeLabel.Size     = new Vector2(Math.Max(10, Size.X - mx - MarginPx), 22);
        }

        // ── Station loading ───────────────────────────────────────────────────────
        private async Task LoadStationsAsync()
        {
            try
            {
                _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Virtual3DEditorRadio/1.0");

                // ── Phase 1: show cached stations immediately ──────────────────────
                var cached = ReadFromFile();
                if (cached.Count > 0)
                {
                    lock (_stationsLock) { _savedStations.AddRange(cached); }
                    foreach (var st in cached)
                        _pendingAdd.Enqueue(st);
                    _scanFound = cached.Count;
                }

                // ── Phase 2: fetch from API ────────────────────────────────────────
                var allStations = await _httpClient.GetFromJsonAsync<List<RadioStation>>(
                    "https://de1.api.radio-browser.info/json/stations/topclick/300");

                // Set BASS connection timeout to 2.5 seconds so unresponsive servers fail quickly
                Bass.Configure(Configuration.NetTimeOut, 2500);

                // Use higher concurrency for faster scanning (since checking streams is mostly waiting on network IO)
                var bassSem = new System.Threading.SemaphoreSlim(40);
                var iconSem = new System.Threading.SemaphoreSlim(15);
                var tasks   = new List<Task>();

                // ── Phase 2a: re-verify cached stations (remove dead ones) ─────────
                foreach (var st in cached)
                {
                    var capturedSt = st;
                    tasks.Add(Task.Run(async () =>
                    {
                        await bassSem.WaitAsync();
                        try
                        {
                            bool ok = IsStreamPlayableViaBass(capturedSt.url_resolved);
                            if (!ok)
                            {
                                // Dead station: remove from UI and from the saved file
                                _pendingRemove.Enqueue(capturedSt.url_resolved);
                                lock (_stationsLock)
                                {
                                    _savedStations.RemoveAll(s => s.url_resolved == capturedSt.url_resolved);
                                }
                                System.Threading.Interlocked.Decrement(ref _scanFound);
                            }
                            else
                            {
                                // Still good — kick off icon download if we have one
                                if (!string.IsNullOrWhiteSpace(capturedSt.favicon))
                                {
                                    var u = capturedSt.favicon; var url = capturedSt.url_resolved;
                                    _ = Task.Run(async () =>
                                    {
                                        await iconSem.WaitAsync();
                                        try { await DownloadIconAsync(u, url); }
                                        finally { iconSem.Release(); }
                                    });
                                }
                            }
                        }
                        finally { bassSem.Release(); }
                    }));
                }

                // ── Phase 2b: scan API for new stations (up to 100 total) ─────────
                if (allStations != null && allStations.Count > 0)
                {
                    var cachedUrls = new HashSet<string>(cached.Select(s => s.url_resolved));
                    var newStations = allStations.Where(s => !cachedUrls.Contains(s.url_resolved)).ToList();

                    foreach (var station in newStations)
                    {
                        var st = station;
                        tasks.Add(Task.Run(async () =>
                        {
                            if (_scanFound >= 100) return;
                            await bassSem.WaitAsync();
                            try
                            {
                                if (_scanFound >= 100) return;
                                bool ok = IsStreamPlayableViaBass(st.url_resolved);
                                if (ok && _scanFound < 100)
                                {
                                    System.Threading.Interlocked.Increment(ref _scanFound);
                                    _pendingAdd.Enqueue(st);

                                    // Save to file immediately as it's found
                                    lock (_stationsLock)
                                    {
                                        _savedStations.Add(st);
                                    }

                                    if (!string.IsNullOrWhiteSpace(st.favicon))
                                    {
                                        var faviconUrl = st.favicon; var stUrl = st.url_resolved;
                                        _ = Task.Run(async () =>
                                        {
                                            await iconSem.WaitAsync();
                                            try { await DownloadIconAsync(faviconUrl, stUrl); }
                                            finally { iconSem.Release(); }
                                        });
                                    }
                                }
                            }
                            finally { bassSem.Release(); }
                        }));
                    }
                }

                await Task.WhenAll(tasks);

                // Write the final verified list of stations to disk once at the end of the scan
                FlushToDisk();

                _scanComplete = true;
                if (_scanFound == 0) _loadError = "Could not find any working streams.";
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[InternetRadio] Error: {ex.Message}");
                _loadError    = ex.Message;
                _scanComplete = true;
            }
        }

        private async Task DownloadIconAsync(string faviconUrl, string stationUrl)
        {
            try
            {
                var bytes = await _httpClient.GetByteArrayAsync(faviconUrl);
                if (bytes == null || bytes.Length == 0) return;
                var img = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
                if (img?.Data == null) return;
                var tex = Tex2D.CreateLoading();
                tex.SetLoadingData(img.Width, img.Height, img.Data);
                _pendingIcons.Enqueue((stationUrl, tex));
            }
            catch { }
        }

        // ── BASS stream verification ──────────────────────────────────────────────
        // CreateStream blocks until BASS has connected + identified the codec.
        // Non-zero handle = genuinely playable audio stream.
        private static bool IsStreamPlayableViaBass(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                int stream = Bass.CreateStream(url, 0, BassFlags.Default, null, IntPtr.Zero);
                if (stream == 0) return false;
                Bass.StreamFree(stream);
                return true;
            }
            catch { return false; }
        }

        // ── Song info + marquee ───────────────────────────────────────────────────
        private void UpdateSongInfo()
        {
            int stream = _audioEngine.ActiveStream;
            if (stream == 0) { _songInfo = "Not playing"; return; }
            if (!_audioEngine.IsPlaying)
            { _songInfo = string.IsNullOrEmpty(_lastStation) ? "Paused" : $"{_lastStation} (Paused)"; return; }
            try
            {
                IntPtr tagPtr = Bass.ChannelGetTags(stream, TagType.META);
                if (tagPtr != IntPtr.Zero)
                {
                    string raw = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(tagPtr) ?? "";
                    int ti = raw.IndexOf("StreamTitle='", StringComparison.OrdinalIgnoreCase);
                    if (ti >= 0)
                    {
                        int s = ti + "StreamTitle='".Length;
                        int e = raw.IndexOf("';", s, StringComparison.OrdinalIgnoreCase);
                        if (e > s)
                        {
                            string song = raw.Substring(s, e - s).Trim();
                            if (!string.IsNullOrWhiteSpace(song))
                            { _songInfo = $"{_lastStation}: {song}"; return; }
                        }
                    }
                }
            }
            catch { }
            _songInfo = _lastStation;
        }

        private void UpdateMarquee(float dt)
        {
            _marqueeTimer += dt;
            if (_marqueeTimer < 0.3f) return;
            _marqueeTimer = 0f;
            string text = _songInfo;
            int visible = Math.Max(10, (int)(_marqueeLabel.Size.X / 7f));
            if (text.Length > visible)
            {
                string pad = text + "      *      ";
                _marqueeCharOff    = (_marqueeCharOff + 1) % pad.Length;
                _marqueeLabel.Text = pad.Substring(_marqueeCharOff) + pad.Substring(0, _marqueeCharOff);
            }
            else { _marqueeCharOff = 0; _marqueeLabel.Text = text; }
        }

        // ── Update ────────────────────────────────────────────────────────────────
        public override void OnUpdate(FrameEventArgs args)
        {
            float dt = (float)args.Time;
            LayoutRadioControls();
            _btnPlayPause.Icon = _audioEngine.IsPlaying ? ProceduralIcons.Stop32 : ProceduralIcons.Play32;

            // Title bar scan progress
            Title = _scanComplete
                ? _baseTitle
                : $"{_baseTitle}  –  Scanning ({_scanFound}/100)...";

            // Status label while no list yet
            if (!_listView.IsVisible && _loadError == null)
                _statusLabel.Text = _scanFound == 0
                    ? "Checking cache / verifying streams..."
                    : $"Loaded {_scanFound} stations...";

            // ── Drain add queue → show from first result ──────────────────────────
            while (_pendingAdd.TryDequeue(out var st))
            {
                if (!_listView.IsVisible)
                {
                    _statusLabel.IsVisible = false;
                    _listView.IsVisible    = true;
                }
                string genre = string.IsNullOrWhiteSpace(st.tags) ? "Unknown" : st.tags;
                _listView.AddItem($"{st.name}  [{genre}]", st.url_resolved);
            }

            // ── Drain remove queue → strip dead stations from list ─────────────────
            while (_pendingRemove.TryDequeue(out string? deadUrl))
            {
                if (deadUrl != null)
                    _listView.RemoveItemByUrl(deadUrl);
            }

            // ── Drain icon queue (URL-keyed) ──────────────────────────────────────
            while (_pendingIcons.TryDequeue(out var iconEntry))
                _listView.SetIconByUrl(iconEntry.url, iconEntry.tex);

            if (_loadError != null && !_listView.IsVisible)
                _statusLabel.Text = $"Failed: {_loadError}";

            // Push active station to list for in-item display
            _listView.ActiveUrl      = (_audioEngine.IsPlaying || _audioEngine.ActiveStream != 0)
                ? _lastStationUrl : "";
            _listView.ActiveSongInfo = _songInfo;

            _songInfoTimer += dt;
            if (_songInfoTimer > 1f) { _songInfoTimer = 0f; UpdateSongInfo(); }
            UpdateMarquee(dt);

            base.OnUpdate(args);
        }

        // ── Render ────────────────────────────────────────────────────────────────
        public override void OnRender(Draw2D renderer, Font? font)
        {
            LayoutRadioControls();
            base.OnRender(renderer, font);

            float topOffset = GetContentOffset();
            float listH     = Math.Max(0, Size.Y - topOffset - ControlBarH - MarginPx * 2);
            float barY      = topOffset + listH + MarginPx * 2;

            renderer.DrawRect(new Vector2(0, barY - 1), new Vector2(Size.X, 1),
                new Vector4(0.25f, 0.25f, 0.30f, 1f), null);
            renderer.DrawRect(new Vector2(0, barY), new Vector2(Size.X, ControlBarH),
                new Vector4(0.09f, 0.09f, 0.12f, 1f), null);

            _listView.Render(renderer, font);
            _btnPlayPause.Render(renderer, font);
            _btnVolume.Render(renderer, font);
            if (_volumeSlider.IsVisible) _volumeSlider.Render(renderer, font);
            _marqueeLabel.Render(renderer, font);
        }

        public override void Dispose()
        {
            _audioEngine.Dispose();
            _httpClient.Dispose();
            base.Dispose();
        }

        // ── Audio engine ──────────────────────────────────────────────────────────
        private class RadioAudioEngine : IDisposable
        {
            private int    _activeStream  = 0;
            private bool   _initialized   = false;
            private int    _requestId     = 0;
            private readonly object _lock = new();

            public RadioAudioEngine()
            {
                _initialized = Bass.Init(-1, 44100, DeviceInitFlags.Default, IntPtr.Zero);
                if (!_initialized && Bass.LastError == Errors.Already) _initialized = true;
                if (!_initialized) Console.WriteLine($"[RadioAudioEngine] Init failed: {Bass.LastError}");
            }

            public float Volume { get => (float)Bass.Volume; set => Bass.Volume = value; }

            public bool IsPlaying
            {
                get { lock (_lock) { return _activeStream != 0 && Bass.ChannelIsActive(_activeStream) == PlaybackState.Playing; } }
            }

            public int ActiveStream { get { lock (_lock) { return _activeStream; } } }

            public void Play(string url)
            {
                int reqId; lock (_lock) { reqId = ++_requestId; }
                Task.Run(() =>
                {
                    int stream = Bass.CreateStream(url, 0, BassFlags.Default, null, IntPtr.Zero);
                    lock (_lock)
                    {
                        if (reqId != _requestId) { if (stream != 0) Bass.StreamFree(stream); return; }
                        if (_activeStream != 0) { Bass.StreamFree(_activeStream); _activeStream = 0; }
                        _activeStream = stream;
                        if (_activeStream != 0) Bass.ChannelPlay(_activeStream);
                        else Console.WriteLine($"[RadioAudioEngine] CreateStream failed: {Bass.LastError}");
                    }
                });
            }

            public void Pause()
            {
                lock (_lock)
                {
                    if (_activeStream == 0) return;
                    if (Bass.ChannelIsActive(_activeStream) == PlaybackState.Playing)
                        Bass.ChannelPause(_activeStream);
                    else
                        Bass.ChannelPlay(_activeStream);
                }
            }

            public void Stop()
            {
                lock (_lock) { _requestId++; if (_activeStream != 0) { Bass.StreamFree(_activeStream); _activeStream = 0; } }
            }

            public void Dispose()
            {
                Stop();
                lock (_lock) { if (_initialized) { Bass.Free(); _initialized = false; } }
            }
        }
    }
}
