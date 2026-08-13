using System;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.UI;
using Virtual3D.Draw;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.NES;
using Virtual3D.Audio;
using Virtual3D.Input;
using Silk.NET.OpenAL;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    public class INesPlayerWindow : IWindow
    {
        private readonly IButton _btnSelectRom;
        private readonly ILabel  _lblStatus;
        private string?          _romPath;
        private string?          _romName;
        private float            _time = 0f;

        // NES Emulator Core integration
        private NesEmulator?     _emulator;
        private Tex2D?           _screenTex;
        private byte[]?          _frameBuffer;

        // OpenAL streaming audio channel
        private StreamChannel?   _streamChannel;

        public INesPlayerWindow()
        {
            // Initial selection size
            ApplyStandardChrome(new Vector2(500, 300), "NES Player");

            _lblStatus = new ILabel
            {
                Text = "No ROM Cartridge Loaded",
                Position = new Vector2(10, 40),
                Size = new Vector2(480, 20),
                IsInternal = true
            };
            AddChild(_lblStatus);

            _btnSelectRom = new IButton
            {
                Text = "INSERT NES CARTRIDGE",
                Position = new Vector2(125, 120),
                Size = new Vector2(250, 40),
                IsInternal = true,
                OnClick = OpenSelectRomDialog
            };
            AddChild(_btnSelectRom);

            OnClose = () =>
            {
                CleanUpEmulator();
            };
        }

        private void OpenSelectRomDialog()
        {
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "INesPlayerWindow.SelectRom",
                Title = "Select NES ROM",
                Description = "Select a .nes ROM file to play.",
                Mode = FileBrowserMode.Open,
                Filter = "*.nes",
                FilterDisplayName = "NES ROMs",
                SelectButtonText = "Insert"
            }, path =>
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    LoadRom(path);
                }
            });
        }

        private void LoadRom(string path)
        {
            _romPath = path;
            _romName = Path.GetFileName(path);

            _btnSelectRom.IsVisible = false;
            _lblStatus.IsVisible = false;

            // Stop and dispose any existing emulator and audio
            CleanUpEmulator();

            // Instantiate and load emulator core
            _emulator = new NesEmulator();
            if (!_emulator.LoadRom(path))
            {
                _lblStatus.Text = "Failed to load ROM!";
                _lblStatus.IsVisible = true;
                _btnSelectRom.IsVisible = true;
                return;
            }

            _frameBuffer = new byte[256 * 240 * 4];
            _screenTex = new Tex2D(256, 240, _frameBuffer);

            // Set up OpenAL stream channel
            try
            {
                _streamChannel = new StreamChannel();
                _streamChannel.Volume = 0.5f; // Set a default master volume
                _streamChannel.Play();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NES Audio] Failed to initialize OpenAL stream channel: {ex.Message}");
            }

            _emulator.Start();

            // Target client area: exactly 640x400 (2x scale of NES screen)
            float topOffset = GetContentOffset();
            Vector2 targetSize = new Vector2(640, 400 + topOffset);

            if (IsExternalFloating && FloatingWindowManager.TryGetHost(this, out var host))
            {
                FloatingWindowManager.SetHostBounds(this, new Vector2(host.Location.X, host.Location.Y), targetSize);
            }
            else
            {
                Size = targetSize;
            }

            Console.WriteLine($"NES ROM loaded: {_romName}. Resized window client size to 640x400.");
        }

        private void CleanUpEmulator()
        {
            if (_emulator != null)
            {
                _emulator.Stop();
                _emulator.Dispose();
                _emulator = null;
            }
            if (_screenTex != null)
            {
                _screenTex.Dispose();
                _screenTex = null;
            }
            _frameBuffer = null;

            if (_streamChannel != null)
            {
                _streamChannel.Stop();
                _streamChannel.Dispose();
                _streamChannel = null;
            }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            _time += (float)args.Time;

            if (string.IsNullOrEmpty(_romPath))
            {
                float topOffset = GetContentOffset();
                _lblStatus.Position = new Vector2(10, topOffset + 40);
                _lblStatus.Size = new Vector2(Size.X - 20, 20);
                _btnSelectRom.Position = new Vector2((Size.X - _btnSelectRom.Size.X) / 2f, topOffset + 110);
            }
            else
            {
                if (_emulator != null)
                {
                    byte state = 0;
                    if (GameInput.IsKeyDown(Keys.Z) || GameInput.IsKeyDown(Keys.J)) state |= 0x01; // A
                    if (GameInput.IsKeyDown(Keys.X) || GameInput.IsKeyDown(Keys.K)) state |= 0x02; // B
                    if (GameInput.IsKeyDown(Keys.Space) || GameInput.IsKeyDown(Keys.RightShift)) state |= 0x04; // Select
                    if (GameInput.IsKeyDown(Keys.Enter)) state |= 0x08; // Start
                    if (GameInput.IsKeyDown(Keys.Up) || GameInput.IsKeyDown(Keys.W)) state |= 0x10; // Up
                    if (GameInput.IsKeyDown(Keys.Down) || GameInput.IsKeyDown(Keys.S)) state |= 0x20; // Down
                    if (GameInput.IsKeyDown(Keys.Left) || GameInput.IsKeyDown(Keys.A)) state |= 0x40; // Left
                    if (GameInput.IsKeyDown(Keys.Right) || GameInput.IsKeyDown(Keys.D)) state |= 0x80; // Right
                    _emulator.Bus.Controller1State = state;
                }

                if (_emulator != null && _frameBuffer != null && _screenTex != null)
                {
                    // Fetch the latest generated frame from the background emulation thread
                    if (_emulator.GetLatestFrame(_frameBuffer))
                    {
                        _screenTex.Update(_frameBuffer);
                    }
                }

                // Process audio queue with pre-buffering to prevent timing starvation (crackles)
                if (_emulator != null && _streamChannel != null)
                {
                    // Catch up if queue gets too large (prevent lag and buffer accumulation clicks)
                    if (_emulator.Apu.AudioQueue.Count > 4000)
                    {
                        while (_emulator.Apu.AudioQueue.Count > 2048)
                        {
                            _emulator.Apu.AudioQueue.TryDequeue(out _);
                        }
                    }

                    // Start feeding only if we have accumulated enough buffer, or are already playing
                    if (_emulator.Apu.AudioQueue.Count >= 2048 || _streamChannel.BuffersQueued > 1)
                    {
                        while (_emulator.Apu.AudioQueue.Count >= 1024)
                        {
                            uint bufferId = _streamChannel.GetAvailableBuffer();
                            if (bufferId == 0)
                            {
                                break; // All OpenAL buffers are full/playing
                            }

                            byte[] byteData = new byte[2048]; // 1024 samples * 2 bytes
                            for (int i = 0; i < 1024; i++)
                            {
                                if (_emulator.Apu.AudioQueue.TryDequeue(out short sample))
                                {
                                    byteData[i * 2] = (byte)(sample & 0xFF);
                                    byteData[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
                                }
                            }
                            _streamChannel.QueueData(bufferId, byteData, BufferFormat.Mono16, 44100);
                        }
                    }
                    _streamChannel.UpdateClock();
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            float topOffset = GetContentOffset();
            Vector2 clientPos = new Vector2(0, topOffset);
            Vector2 clientSize = new Vector2(Size.X, Size.Y - topOffset);

            Font? f = font ?? GameUI.CurrentFont;

            if (string.IsNullOrEmpty(_romPath))
            {
                // Classic grey NES console styling inside the initial selection area
                renderer.DrawRectOutline(clientPos + new Vector2(12), clientSize - new Vector2(24), new Vector4(0.2f, 0.2f, 0.25f, 0.5f), 1.5f);
                renderer.DrawRect(new Vector2(12, clientPos.Y + 180), new Vector2(Size.X - 24, 6), new Vector4(0.9f, 0.2f, 0.2f, 0.6f), null);
                
                if (f != null)
                {
                    f.DrawString(renderer, "Nintendo", new Vector2(30, clientPos.Y + 195), 0.8f, new Vector4(0.9f, 0.2f, 0.2f, 0.7f));
                    f.DrawString(renderer, "ENTERTAINMENT SYSTEM", new Vector2(120, clientPos.Y + 197), 0.65f, new Vector4(0.6f, 0.6f, 0.6f, 0.7f));
                }
            }
            else
            {
                // Draw 100% the emulator output, no overlays atm
                if (_screenTex != null)
                {
                    renderer.DrawRect(clientPos, clientSize, Vector4.One, _screenTex, BlendMode.Alpha);
                }
                else
                {
                    renderer.DrawRect(clientPos, clientSize, new Vector4(0.08f, 0.08f, 0.11f, 1.0f), null);
                }
            }
        }

        public override void Dispose()
        {
            CleanUpEmulator();
            base.Dispose();
        }
    }
}
