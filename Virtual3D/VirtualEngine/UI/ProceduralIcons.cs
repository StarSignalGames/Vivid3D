using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    public static partial class ProceduralIcons
    {
        private static Tex2D? _new;
        private static Tex2D? _load;
        private static Tex2D? _save;
        private static Tex2D? _undo;
        private static Tex2D? _redo;
        private static Tex2D? _cut;
        private static Tex2D? _copy;
        private static Tex2D? _paste;
        private static Tex2D? _light;
        private static Tex2D? _settings;
        private static Tex2D? _tools;
        private static Tex2D? _conversation;
        private static Tex2D? _event;
        private static Tex2D? _cinematic;
        private static Tex2D? _physics;
        private static Tex2D? _sphere;
        private static Tex2D? _material128;
        private static Tex2D? _cube;
        private static Tex2D? _import;
        private static Tex2D? _export;
        private static Tex2D? _compile;
        private static Tex2D? _clean;
        private static Tex2D? _back;
        private static Tex2D? _forward;
        private static Tex2D? _sceneView;
        private static Tex2D? _sceneGraph;
        private static Tex2D? _properties;
        private static Tex2D? _lightmapper;
        private static Tex2D? _exit;
        private static Tex2D? _window;
        private static Tex2D? _node;
        private static Tex2D? _folder;
        private static Tex2D? _script;
        private static Tex2D? _eye;
        private static Tex2D? _play;
        private static Tex2D? _arrowDown;
        private static Tex2D? _arrowRight;

        private static Tex2D? _omni32;
        private static Tex2D? _translate32;
        private static Tex2D? _rotate32;
        private static Tex2D? _translateStep32;
        private static Tex2D? _rotateStep32;
        private static Tex2D? _resizeStep32;
        private static Tex2D? _scale32;
        private static Tex2D? _align32;
        private static Tex2D? _play32;
        private static Tex2D? _stop32;
        private static Tex2D? _pause32;
        private static Tex2D? _rewind32;
        private static Tex2D? _fastForward32;
        private static string? _transportThemeName;
        private static Tex2D? _folder32;
        private static Tex2D? _folderBack32;
        private static Tex2D? _folderContentBack32;
        private static Tex2D? _folderContentFront32;
        private static Tex2D? _script32;
        private static Tex2D? _image32;
        private static Tex2D? _model32;
        private static Tex2D? _imageIconOverlay32;
        private static Tex2D? _hdr32;
        private static Tex2D? _file32;
        private static Tex2D? _audio32;
        private static Tex2D? _node32;
        private static Tex2D? _light32;
        private static Tex2D? _component32;
        private static Tex2D? _interaction32;
        private static Tex2D? _pfx32;
        private static Tex2D? _event32;
        private static Tex2D? _conversation32;
        private static Tex2D? _cinematic32;
        private static Tex2D? _compile32;
        private static Tex2D? _clean32;
        private static Tex2D? _export32;
        private static Tex2D? _window32;
        private static Tex2D? _logicGraph32;
        private static Tex2D? _postProcess32;
        private static Tex2D? _pinned;
        private static Tex2D? _pinned32;

        public static Tex2D New => _new ??= CreateNewIcon();
        public static Tex2D Load => _load ??= CreateLoadIcon();
        public static Tex2D Save => _save ??= CreateSaveIcon();
        public static Tex2D Undo => _undo ??= CreateUndoIcon();
        public static Tex2D Redo => _redo ??= CreateRedoIcon();
        public static Tex2D Cut => _cut ??= CreateCutIcon();
        public static Tex2D Copy => _copy ??= CreateCopyIcon();
        public static Tex2D Paste => _paste ??= CreatePasteIcon();
        public static Tex2D Light => _light ??= CreateLightIcon();
        public static Tex2D Settings => _settings ??= CreateSettingsIcon();
        public static Tex2D Tools => _tools ??= CreateToolsIcon();
        public static Tex2D Conversation => _conversation ??= CreateConversationIcon();
        public static Tex2D Event => _event ??= CreateEventIcon();
        public static Tex2D Cinematic => _cinematic ??= CreateCinematicIcon();
        public static Tex2D Physics => _physics ??= CreatePhysicsIcon();
        public static Tex2D Sphere => _sphere ??= CreateSphereIcon();
        public static Tex2D Cube => _cube ??= CreateCubeIcon();
        public static Tex2D Import => _import ??= CreateImportIcon();
        public static Tex2D Export => _export ??= CreateExportIcon();
        public static Tex2D Compile => _compile ??= CreateCompileIcon();
        public static Tex2D Clean => _clean ??= CreateCleanIcon();
        public static Tex2D Back => _back ??= CreateBackIcon();
        public static Tex2D Forward => _forward ??= CreateForwardIcon();
        public static Tex2D SceneView => _sceneView ??= CreateSceneViewIcon();
        public static Tex2D SceneGraph => _sceneGraph ??= CreateSceneGraphIcon();
        public static Tex2D Properties => _properties ??= CreatePropertiesIcon();
        public static Tex2D Lightmapper => _lightmapper ??= CreateLightmapperIcon();
        public static Tex2D Exit => _exit ??= CreateExitIcon();
        public static Tex2D Window => _window ??= CreateWindowIcon();
        public static Tex2D Node => _node ??= CreateNodeIcon();
        public static Tex2D Folder => _folder ??= CreateFolderIcon();
        public static Tex2D Script => _script ??= CreateScriptIcon();
        public static Tex2D Eye => _eye ??= CreateEyeIcon();
        public static Tex2D Play
        {
            get
            {
                EnsureTransportIcons();
                return _play!;
            }
        }
        public static Tex2D ArrowDown => _arrowDown ??= CreateArrowDownIcon();
        public static Tex2D ArrowRight => _arrowRight ??= CreateArrowRightIcon();

        public static void InvalidateTransportIcons()
        {
            _play = null;
            _play32 = null;
            _stop32 = null;
            _pause32 = null;
            _rewind32 = null;
            _fastForward32 = null;
            _transportThemeName = null;
        }

        private static void EnsureTransportIcons()
        {
            string themeName = GameUI.CurrentTheme?.Name ?? "Default";
            if (_transportThemeName == themeName && _play != null && _play32 != null && _stop32 != null && _pause32 != null
                && _rewind32 != null && _fastForward32 != null)
                return;

            _transportThemeName = themeName;
            _play = CreatePlayIcon();
            _play32 = CreatePlayIcon32();
            _stop32 = CreateStopIcon32();
            _pause32 = CreatePauseIcon32();
            _rewind32 = CreateRewindIcon32();
            _fastForward32 = CreateFastForwardIcon32();
        }

        public static Tex2D Omni32 => _omni32 ??= CreateOmniIcon32();
        public static Tex2D Translate32 => _translate32 ??= CreateTranslateIcon32();
        public static Tex2D Rotate32 => _rotate32 ??= CreateRotateIcon32();
        public static Tex2D TranslateStep32 => _translateStep32 ??= CreateTranslateStepIcon32();
        public static Tex2D RotateStep32 => _rotateStep32 ??= CreateRotateStepIcon32();
        public static Tex2D ResizeStep32 => _resizeStep32 ??= CreateResizeStepIcon32();
        public static Tex2D Scale32 => _scale32 ??= CreateScaleIcon32();
        public static Tex2D Align32 => _align32 ??= CreateAlignIcon32();
        public static Tex2D Play32
        {
            get
            {
                EnsureTransportIcons();
                return _play32!;
            }
        }

        public static Tex2D Stop32
        {
            get
            {
                EnsureTransportIcons();
                return _stop32!;
            }
        }

        public static Tex2D Pause32
        {
            get
            {
                EnsureTransportIcons();
                return _pause32!;
            }
        }

        public static Tex2D Rewind32
        {
            get
            {
                EnsureTransportIcons();
                return _rewind32!;
            }
        }

        public static Tex2D FastForward32
        {
            get
            {
                EnsureTransportIcons();
                return _fastForward32!;
            }
        }
        public static Tex2D Folder32 => _folder32 ??= CreateFolderIcon32();
        public static Tex2D FolderBack32 => _folderBack32 ??= CreateFolderBackIcon32();
        /// <summary>Folder back plate + tab only (for layered folder preview in content browser).</summary>
        public static Tex2D FolderContentBack32 => _folderContentBack32 ??= CreateFolderContentBackIcon32();
        /// <summary>Folder front flap overlay (drawn on top of peek icons).</summary>
        public static Tex2D FolderContentFront32 => _folderContentFront32 ??= CreateFolderContentFrontIcon32();
        public static Tex2D Script32 => _script32 ??= CreateScriptIcon32();
        public static Tex2D Image32 => _image32 ??= CreateImageIcon32();
        public static Tex2D Model32 => _model32 ??= CreateModelIcon32();
        public static Tex2D ImageIconOverlay32 => _imageIconOverlay32 ??= CreateImageIconOverlay32();
        /// <summary>Content-browser icon for HDR environment / skybox assets.</summary>
        public static Tex2D Hdr32 => _hdr32 ??= CreateHdrIcon32();
        public static Tex2D File32 => _file32 ??= CreateFileIcon32();
        public static Tex2D Audio32 => _audio32 ??= CreateAudioIcon32();
        public static Tex2D Node32 => _node32 ??= CreateNodeIcon32();
        public static Tex2D Light32 => _light32 ??= CreateLightIcon32();
        public static Tex2D Component32 => _component32 ??= CreateComponentIcon32();
        public static Tex2D Interaction32 => _interaction32 ??= CreateInteractionIcon32();
        public static Tex2D PFX32 => _pfx32 ??= CreatePFXIcon32();
        public static Tex2D Event32 => _event32 ??= CreateEventIcon32();
        public static Tex2D Conversation32 => _conversation32 ??= CreateConversationIcon32();
        public static Tex2D Cinematic32 => _cinematic32 ??= CreateCinematicIcon32();
        public static Tex2D Compile32 => _compile32 ??= CreateCompileIcon32();
        public static Tex2D Clean32 => _clean32 ??= CreateCleanIcon32();
        public static Tex2D Export32 => _export32 ??= CreateExportIcon32();
        public static Tex2D Window32 => _window32 ??= CreateWindowIcon32();
        public static Tex2D LogicGraph32 => _logicGraph32 ??= CreateLogicGraphIcon32();
        public static Tex2D PostProcess32 => _postProcess32 ??= CreatePostProcessIcon32();
        public static Tex2D Pinned => _pinned ??= CreatePinnedIcon();
        public static Tex2D Pinned32 => _pinned32 ??= CreatePinnedIcon32();

        /// <summary>Upload scene-graph icons to GPU while VRAM is still available (before heavy 3D assets load).</summary>
        public static void PrewarmSceneGraphIcons()
        {
            foreach (var icon in new[] { Node, Light, SceneView, Audio, Light128, Camera128, Audio128, Node128, Pinned32 })
                icon.EnsureGpuUpload();
        }

        private static Tex2D CreateIcon(Action<byte[]> drawAction, byte r = 255, byte g = 255, byte b = 255)
        {
            byte[] data = new byte[16 * 16 * 4];
            drawAction(data);
            ApplyTint(data, r, g, b);
            return Tex2D.CreateUiIcon(16, 16, data);
        }

        private static void ApplyTint(byte[] data, byte r, byte g, byte b)
        {
            if (r == 255 && g == 255 && b == 255) return;
            for (int i = 0; i < data.Length; i += 4)
            {
                if (data[i + 3] > 0)
                {
                    data[i]     = r;
                    data[i + 1] = g;
                    data[i + 2] = b;
                }
            }
        }

        private static void PutPixel(byte[] data, int x, int y, byte alpha)
        {
            if (x >= 0 && x < 16 && y >= 0 && y < 16)
            {
                int i = (y * 16 + x) * 4;
                data[i] = 255;
                data[i + 1] = 255;
                data[i + 2] = 255;
                data[i + 3] = alpha;
            }
        }

        private static void PutPixel(byte[] data, int x, int y, byte r, byte g, byte b, byte alpha)
        {
            if (x >= 0 && x < 16 && y >= 0 && y < 16)
            {
                int i = (y * 16 + x) * 4;
                data[i] = r;
                data[i + 1] = g;
                data[i + 2] = b;
                data[i + 3] = alpha;
            }
        }

        private static void DrawLine(byte[] data, int x0, int y0, int x1, int y1, byte alpha)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy, e2;

            while (true)
            {
                PutPixel(data, x0, y0, alpha);
                if (x0 == x1 && y0 == y1) break;
                e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void DrawLine(byte[] data, int x0, int y0, int x1, int y1, byte r, byte g, byte b, byte alpha)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy, e2;

            while (true)
            {
                PutPixel(data, x0, y0, r, g, b, alpha);
                if (x0 == x1 && y0 == y1) break;
                e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void DrawRectOutline(byte[] data, int x, int y, int w, int h, byte alpha)
        {
            DrawLine(data, x, y, x + w - 1, y, alpha);
            DrawLine(data, x + w - 1, y, x + w - 1, y + h - 1, alpha);
            DrawLine(data, x, y + h - 1, x + w - 1, y + h - 1, alpha);
            DrawLine(data, x, y, x, y + h - 1, alpha);
        }

        private static void DrawRectOutline(byte[] data, int x, int y, int w, int h, byte r, byte g, byte b, byte alpha)
        {
            DrawLine(data, x, y, x + w - 1, y, r, g, b, alpha);
            DrawLine(data, x + w - 1, y, x + w - 1, y + h - 1, r, g, b, alpha);
            DrawLine(data, x, y + h - 1, x + w - 1, y + h - 1, r, g, b, alpha);
            DrawLine(data, x, y, x, y + h - 1, r, g, b, alpha);
        }

        private static void DrawRectFilled(byte[] data, int x, int y, int w, int h, byte alpha)
        {
            for (int dy = 0; dy < h; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    PutPixel(data, x + dx, y + dy, alpha);
                }
            }
        }

        private static void DrawRectFilled(byte[] data, int x, int y, int w, int h, byte r, byte g, byte b, byte alpha)
        {
            for (int dy = 0; dy < h; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    PutPixel(data, x + dx, y + dy, r, g, b, alpha);
                }
            }
        }

        private static Tex2D CreateNewIcon()
        {
            return CreateIcon(data =>
            {
                // Document page outline
                DrawLine(data, 3, 2, 9, 2, 230);
                DrawLine(data, 9, 2, 12, 5, 230);
                DrawLine(data, 12, 5, 12, 14, 230);
                DrawLine(data, 3, 14, 12, 14, 230);
                DrawLine(data, 3, 2, 3, 14, 230);
                // Folder tab corner
                DrawLine(data, 9, 2, 9, 5, 230);
                DrawLine(data, 9, 5, 12, 5, 230);
                // Content lines
                DrawLine(data, 5, 7, 10, 7, 150);
                DrawLine(data, 5, 9, 10, 9, 150);
                DrawLine(data, 5, 11, 8, 11, 150);
            }, 160, 210, 255); // light blue – new file
        }

        private static Tex2D CreateLoadIcon()
        {
            return CreateIcon(data =>
            {
                DrawLine(data, 2, 3, 5, 3, 230);
                DrawLine(data, 5, 3, 7, 5, 230);
                DrawLine(data, 7, 5, 13, 5, 230);
                // Front / Back shell
                DrawLine(data, 2, 5, 2, 13, 230);
                DrawLine(data, 2, 13, 13, 13, 230);
                DrawLine(data, 13, 5, 13, 13, 230);
                // Front flap (slightly open/slanted look)
                DrawLine(data, 1, 6, 3, 12, 200);
                DrawLine(data, 3, 12, 14, 12, 200);
                DrawLine(data, 14, 12, 12, 6, 200);
                DrawLine(data, 1, 6, 12, 6, 200);
            }, 255, 200, 80); // gold – folder/open
        }

        private static Tex2D CreateSaveIcon()
        {
            return CreateIcon(data =>
            {
                DrawLine(data, 2, 2, 11, 2, 230);
                DrawLine(data, 11, 2, 13, 4, 230); // angled corner
                DrawLine(data, 13, 4, 13, 13, 230);
                DrawLine(data, 2, 13, 13, 13, 230);
                DrawLine(data, 2, 2, 2, 13, 230);
                // Label (top)
                DrawRectFilled(data, 5, 3, 5, 3, 150);
                // Slider metal (bottom)
                DrawRectFilled(data, 5, 9, 6, 4, 200);
                PutPixel(data, 7, 10, 0); // slot hole
            }, 100, 220, 180); // teal – save/persist
        }

        private static Tex2D CreateUndoIcon()
        {
            return CreateIcon(data =>
            {
                // Arc
                for (int theta = 0; theta < 240; theta += 10)
                {
                    double rad = theta * Math.PI / 180.0;
                    int x = 8 + (int)(4.5 * Math.Cos(rad + Math.PI * 0.2));
                    int y = 8 + (int)(4.5 * Math.Sin(rad + Math.PI * 0.2));
                    PutPixel(data, x, y, 220);
                }
                // Arrow head pointing down-left at the start
                DrawLine(data, 4, 8, 4, 5, 230);
                DrawLine(data, 4, 8, 7, 8, 230);
            }, 180, 140, 255); // lavender – history
        }

        private static Tex2D CreateRedoIcon()
        {
            return CreateIcon(data =>
            {
                // Arc
                for (int theta = 0; theta < 240; theta += 10)
                {
                    double rad = theta * Math.PI / 180.0;
                    int x = 8 - (int)(4.5 * Math.Cos(rad - Math.PI * 0.2));
                    int y = 8 + (int)(4.5 * Math.Sin(rad - Math.PI * 0.2));
                    PutPixel(data, x, y, 220);
                }
                // Arrow head pointing down-right at the start
                DrawLine(data, 11, 8, 11, 5, 230);
                DrawLine(data, 11, 8, 8, 8, 230);
            }, 180, 140, 255); // lavender – history
        }

        private static Tex2D CreateCutIcon()
        {
            return CreateIcon(data =>
            {
                // Rings (loops)
                DrawRectOutline(data, 2, 10, 4, 4, 200);
                DrawRectOutline(data, 10, 10, 4, 4, 200);
                // Blades
                DrawLine(data, 4, 10, 11, 3, 230);
                DrawLine(data, 11, 10, 4, 3, 230);
                // Center pin
                PutPixel(data, 7, 7, 255);
            }, 255, 130, 130); // coral – destructive
        }

        private static Tex2D CreateCopyIcon()
        {
            return CreateIcon(data =>
            {
                // Back page
                DrawRectOutline(data, 2, 2, 8, 9, 150);
                // Front page
                DrawRectFilled(data, 6, 5, 8, 9, 60); // subtle filled underlay
                DrawRectOutline(data, 6, 5, 8, 9, 230);
            }, 130, 210, 255); // sky blue – clipboard
        }

        private static Tex2D CreatePasteIcon()
        {
            return CreateIcon(data =>
            {
                // Board
                DrawRectOutline(data, 3, 3, 10, 11, 150);
                // Clip
                DrawRectFilled(data, 6, 1, 4, 3, 220);
                // Paper
                DrawRectOutline(data, 5, 6, 6, 7, 230);
            }, 130, 210, 255); // sky blue – clipboard
        }

        private static Tex2D CreateLightIcon()
        {
            return CreateIcon(data =>
            {
                // Bulb outline (circle)
                int cx = 8, cy = 6, r = 3;
                for (int y = 2; y <= 9; y++)
                {
                    for (int x = 4; x <= 12; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist >= r - 0.5 && dist <= r + 0.5)
                        {
                            PutPixel(data, x, y, 220);
                        }
                    }
                }
                // Socket / Base
                DrawLine(data, 6, 9, 10, 9, 220);
                DrawLine(data, 6, 11, 10, 11, 150);
                // Rays
                PutPixel(data, 8, 1, 255);
                PutPixel(data, 8, 13, 255);
                PutPixel(data, 3, 6, 255);
                PutPixel(data, 13, 6, 255);
                PutPixel(data, 4, 2, 200);
                PutPixel(data, 12, 2, 200);
            }, 255, 230, 80); // golden yellow – light
        }

        private static Tex2D CreateAudioIcon()
        {
            return CreateIcon(data =>
            {
                // Speaker body
                DrawLine(data, 3, 6, 3, 9, 230);
                DrawLine(data, 4, 5, 4, 10, 230);
                DrawLine(data, 5, 4, 5, 11, 220);
                // Cone
                DrawLine(data, 6, 4, 10, 1, 230);
                DrawLine(data, 6, 11, 10, 14, 230);
                DrawLine(data, 10, 1, 10, 14, 200);
                for (int y = 2; y <= 13; y++)
                    PutPixel(data, 9, y, 180);
                // Sound waves
                PutPixel(data, 12, 5, 200);
                PutPixel(data, 12, 8, 220);
                PutPixel(data, 12, 10, 200);
                PutPixel(data, 14, 4, 160);
                PutPixel(data, 14, 8, 200);
                PutPixel(data, 14, 11, 160);
            }, 80, 210, 170); // teal – audio
        }

        private static Tex2D CreateSettingsIcon()
        {
            return CreateIcon(data =>
            {
                // Core ring
                int cx = 8, cy = 8;
                for (int y = 5; y <= 11; y++)
                {
                    for (int x = 5; x <= 11; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist >= 1.8 && dist <= 3.2)
                        {
                            PutPixel(data, x, y, 220);
                        }
                    }
                }
                // Teeth
                PutPixel(data, 8, 2, 230); PutPixel(data, 8, 3, 230);
                PutPixel(data, 8, 12, 230); PutPixel(data, 8, 13, 230);
                PutPixel(data, 2, 8, 230); PutPixel(data, 3, 8, 230);
                PutPixel(data, 12, 8, 230); PutPixel(data, 13, 8, 230);
                PutPixel(data, 4, 4, 230); PutPixel(data, 12, 12, 230);
                PutPixel(data, 12, 4, 230); PutPixel(data, 4, 12, 230);
            }, 190, 190, 230); // cool grey-blue – settings
        }

        private static Tex2D CreateToolsIcon()
        {
            return CreateIcon(data =>
            {
                // Wrench crossed handle
                DrawLine(data, 2, 13, 10, 5, 180);
                // Wrench head (C-shape)
                DrawRectOutline(data, 10, 2, 4, 4, 230);
                PutPixel(data, 12, 3, 0); // gap in wrench

                // Hammer head crossed
                DrawLine(data, 13, 13, 5, 5, 120);
                DrawRectFilled(data, 2, 2, 4, 3, 220);
            }, 200, 160, 255); // purple – tools
        }

        private static Tex2D CreateConversationIcon()
        {
            return CreateIcon(data =>
            {
                // Bubble 1
                DrawRectOutline(data, 2, 2, 8, 6, 200);
                PutPixel(data, 3, 8, 200);
                PutPixel(data, 4, 7, 200);

                // Bubble 2
                DrawRectFilled(data, 7, 7, 7, 5, 60); // fill overlap slightly
                DrawRectOutline(data, 7, 7, 7, 5, 230);
                PutPixel(data, 12, 12, 230);
                PutPixel(data, 11, 11, 230);
            }, 100, 220, 170); // mint green – speech
        }

        private static Tex2D CreateEventIcon()
        {
            return CreateIcon(data =>
            {
                // Lightning bolt
                DrawLine(data, 9, 1, 4, 8, 230);
                DrawLine(data, 4, 8, 8, 8, 230);
                DrawLine(data, 8, 8, 5, 14, 230);
            }, 255, 160, 80); // orange – trigger/event
        }

        private static Tex2D CreateCinematicIcon()
        {
            return CreateIcon(data =>
            {
                // Clapper base
                DrawRectOutline(data, 2, 6, 12, 8, 200);
                // Top bar (diagonal)
                DrawLine(data, 2, 5, 13, 2, 230);
                DrawLine(data, 2, 3, 13, 0, 230);
                // Stripe lines
                PutPixel(data, 5, 4, 180);
                PutPixel(data, 9, 3, 180);
            }, 200, 130, 255); // violet – cinematic
        }

        private static Tex2D CreatePhysicsIcon()
        {
            return CreateIcon(data =>
            {
                // Atomic loops or bouncing path
                DrawRectOutline(data, 2, 2, 12, 12, 100);
                // Core particle / sphere
                int cx = 8, cy = 8;
                for (int y = 5; y <= 11; y++)
                {
                    for (int x = 5; x <= 11; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 3.0)
                        {
                            byte a = (byte)(255 - d * 50);
                            PutPixel(data, x, y, a);
                        }
                    }
                }
            }, 255, 200, 100); // amber – physics
        }

        private static Tex2D CreateSphereIcon()
        {
            return CreateIcon(data =>
            {
                // Beautiful shaded sphere with diffuse lighting highlight at (5, 5)
                int cx = 8, cy = 8, r = 6;
                int lx = 5, ly = 5; // Light origin
                
                for (int y = 0; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++)
                    {
                        double distToCenter = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (distToCenter <= r)
                        {
                            // Shading formula: Lambertian diffuse approximation
                            double distToLight = Math.Sqrt((x - lx) * (x - lx) + (y - ly) * (y - ly));
                            double factor = 1.0 - (distToLight / 12.0);
                            factor = Math.Clamp(factor, 0.15, 1.0);
                            
                            // Highlight (specular) spot
                            if (distToLight < 2.0)
                            {
                                factor += (2.0 - distToLight) * 0.25;
                            }
                            
                            byte alpha = (byte)(Math.Clamp(factor * 255, 0, 255));
                            PutPixel(data, x, y, alpha);
                        }
                        else if (distToCenter <= r + 0.5)
                        {
                            // Soft anti-aliasing edge
                            PutPixel(data, x, y, 100);
                        }
                    }
                }
            }, 100, 190, 255); // blue – 3D mesh
        }

        private static Tex2D CreateCubeIcon()
        {
            return CreateIcon(data =>
            {
                // Front face
                DrawRectOutline(data, 2, 6, 8, 8, 230);
                // Back face
                DrawRectOutline(data, 6, 2, 8, 8, 150);
                // Connecting lines
                DrawLine(data, 2, 6, 6, 2, 200);
                DrawLine(data, 10, 6, 14, 2, 200);
                DrawLine(data, 2, 14, 6, 10, 200);
                DrawLine(data, 10, 14, 14, 10, 200);
            }, 100, 190, 255); // blue – 3D mesh
        }

        private static Tex2D CreateImportIcon()
        {
            return CreateIcon(data =>
            {
                // Box / Tray at bottom
                DrawLine(data, 2, 13, 14, 13, 200);
                DrawLine(data, 2, 10, 2, 13, 200);
                DrawLine(data, 14, 10, 14, 13, 200);
                // Arrow pointing down
                DrawLine(data, 8, 2, 8, 10, 230);
                DrawLine(data, 5, 7, 8, 10, 230);
                DrawLine(data, 11, 7, 8, 10, 230);
            }, 120, 240, 180); // green – incoming
        }

        private static Tex2D CreateExportIcon()
        {
            return CreateIcon(data =>
            {
                // 16px page outline: x from 2 to 10, y from 2 to 13
                DrawRectOutline(data, 2, 2, 9, 12, 120, 180, 240, 240);
                
                // Folded corner
                DrawLine(data, 9, 2, 11, 4, 120, 180, 240, 255);

                // Right-pointing arrow
                // Shaft: y from 7 to 9, x from 4 to 11
                DrawRectFilled(data, 4, 7, 7, 3, 80, 220, 100, 255);

                // Arrow head: x from 11 to 14
                for (int x = 11; x <= 14; x++)
                {
                    int span = 14 - x;
                    DrawLine(data, x, 8 - span, x, 8 + span, 80, 220, 100, 255);
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateCompileIcon()
        {
            return CreateIcon(data =>
            {
                // Metal gear in the center:
                int cx = 8, cy = 8;
                for (int y = 3; y <= 13; y++)
                {
                    for (int x = 3; x <= 13; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= 2.2 && d <= 4.2)
                        {
                            PutPixel(data, x, y, 140, 160, 185, 230);
                        }
                    }
                }
                // Gear teeth (4 teeth in + direction)
                PutPixel(data, 8, 2, 140, 160, 185, 255);
                PutPixel(data, 8, 14, 140, 160, 185, 255);
                PutPixel(data, 2, 8, 140, 160, 185, 255);
                PutPixel(data, 14, 8, 140, 160, 185, 255);

                // Hammer crossing:
                DrawLine(data, 3, 13, 11, 5, 210, 120, 50, 255); // Handle
                DrawLine(data, 10, 3, 13, 6, 230, 230, 245, 255); // Hammer Head
            }, 255, 255, 255);
        }

        private static Tex2D CreateCleanIcon()
        {
            return CreateIcon(data =>
            {
                // Sparkle star (4-point cross)
                DrawLine(data, 8, 2, 8, 14, 230);
                DrawLine(data, 2, 8, 14, 8, 230);
                // Diagonals (shorter)
                PutPixel(data, 6, 6, 200);
                PutPixel(data, 10, 6, 200);
                PutPixel(data, 6, 10, 200);
                PutPixel(data, 10, 10, 200);
            }, 100, 210, 255); // cyan – clean/organize
        }

        private static Tex2D CreateBackIcon()
        {
            return CreateIcon(data =>
            {
                // Arrow pointing left
                DrawLine(data, 2, 8, 13, 8, 230);
                DrawLine(data, 2, 8, 6, 4, 230);
                DrawLine(data, 2, 8, 6, 12, 230);
            }, 200, 200, 225); // cool grey – navigation
        }

        private static Tex2D CreateForwardIcon()
        {
            return CreateIcon(data =>
            {
                // Arrow pointing right (mirror of Back)
                DrawLine(data, 13, 8, 2, 8, 230);
                DrawLine(data, 13, 8, 9, 4, 230);
                DrawLine(data, 13, 8, 9, 12, 230);
            }, 200, 200, 225); // cool grey – navigation
        }

        private static Tex2D CreateSceneViewIcon()
        {
            return CreateIcon(data =>
            {
                // Camera body
                DrawRectOutline(data, 2, 5, 9, 7, 230);
                // Lens – circle approximation
                PutPixel(data, 8, 7, 255); PutPixel(data, 9, 7, 255); PutPixel(data, 10, 7, 255);
                PutPixel(data, 7, 8, 220); PutPixel(data, 11, 8, 220);
                PutPixel(data, 7, 9, 220); PutPixel(data, 11, 9, 220);
                PutPixel(data, 8, 10, 255); PutPixel(data, 9, 10, 255); PutPixel(data, 10, 10, 255);
                // Viewfinder bump
                DrawLine(data, 4, 5, 4, 4, 200); DrawLine(data, 4, 4, 7, 4, 200); DrawLine(data, 7, 4, 7, 5, 200);
                // Shutter button
                PutPixel(data, 10, 4, 180); PutPixel(data, 11, 4, 180);
            }, 100, 180, 255); // blue – camera/view
        }

        private static Tex2D CreateSceneGraphIcon()
        {
            return CreateIcon(data =>
            {
                // Root node
                DrawRectFilled(data, 6, 1, 4, 3, 230);
                // Vertical stem
                DrawLine(data, 8, 4, 8, 7, 200);
                // Horizontal branch
                DrawLine(data, 3, 7, 13, 7, 200);
                // Left child
                DrawLine(data, 3, 7, 3, 9, 200);
                DrawRectFilled(data, 1, 9, 4, 3, 200);
                // Right child
                DrawLine(data, 13, 7, 13, 9, 200);
                DrawRectFilled(data, 11, 9, 4, 3, 200);
                // Grandchild from left
                DrawLine(data, 3, 12, 3, 13, 170);
                DrawRectFilled(data, 1, 13, 3, 2, 170);
            }, 160, 230, 255); // light cyan – hierarchy
        }

        private static Tex2D CreatePropertiesIcon()
        {
            return CreateIcon(data =>
            {
                // Sliders / property list
                // Row 1
                DrawLine(data, 2, 3, 13, 3, 220);
                DrawRectFilled(data, 5, 2, 3, 3, 255); // slider handle
                // Row 2
                DrawLine(data, 2, 7, 13, 7, 220);
                DrawRectFilled(data, 9, 6, 3, 3, 255);
                // Row 3
                DrawLine(data, 2, 11, 13, 11, 220);
                DrawRectFilled(data, 4, 10, 3, 3, 255);
                // Row 4
                DrawLine(data, 2, 14, 13, 14, 150);
            }, 200, 160, 255); // lavender – properties/settings
        }

        private static Tex2D CreateLightmapperIcon()
        {
            return CreateIcon(data =>
            {
                // Sun / radiance burst
                int cx = 8, cy = 8;
                // Core disc
                DrawRectFilled(data, cx - 2, cy - 2, 4, 4, 255);
                // 8 rays
                int[] dxs = { 0,  5,  5,  0, -5, -5,  5, -5 };
                int[] dys = { -5, -5,  5,  5,  5, -5,  0,  0 };
                for (int i = 0; i < 8; i++)
                    DrawLine(data, cx, cy, cx + dxs[i] / 2, cy + dys[i] / 2, 200);
                // Outer ray tips
                for (int r = 0; r < 8; r++)
                {
                    double a = r * Math.PI / 4.0;
                    PutPixel(data, cx + (int)(6 * Math.Cos(a)), cy + (int)(6 * Math.Sin(a)), 160);
                }
            }, 255, 230, 80); // golden – sun/lightmap
        }

        private static Tex2D CreateExitIcon()
        {
            return CreateIcon(data =>
            {
                // Door rectangle
                DrawRectOutline(data, 3, 2, 7, 12, 200);
                // Arrow pointing right/out
                DrawLine(data, 9, 8, 14, 8, 240);
                DrawLine(data, 11, 6, 14, 8, 240);
                DrawLine(data, 11, 10, 14, 8, 240);
                // Door knob
                PutPixel(data, 8, 8, 255);
            }, 255, 120, 120); // coral red – exit/danger
        }

        private static Tex2D CreateWindowIcon()
        {
            return CreateIcon(data =>
            {
                // Window outline
                DrawRectOutline(data, 2, 2, 12, 12, 220);
                // Title bar
                DrawLine(data, 2, 5, 13, 5, 200);
                // Close / min / max dots
                PutPixel(data, 4, 4, 255); PutPixel(data, 6, 4, 200); PutPixel(data, 8, 4, 200);
                // Content lines
                DrawLine(data, 4, 7, 11, 7, 140);
                DrawLine(data, 4, 9, 9, 9, 140);
            }, 140, 200, 255); // sky blue – window/panel
        }

        private static Tex2D CreateNodeIcon()
        {
            return CreateIcon(data =>
            {
                int cx = 8, cy = 8, r = 4;
                for (int y = 0; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist >= r - 0.5 && dist <= r + 0.5)
                        {
                            PutPixel(data, x, y, 220);
                        }
                        else if (dist < r - 0.5)
                        {
                            PutPixel(data, x, y, 100);
                        }
                    }
                }
                PutPixel(data, 8, 8, 255);
            }, 200, 200, 200); // grey
        }

        private static Tex2D CreateFolderIcon()
        {
            return CreateIcon(data =>
            {
                DrawLine(data, 2, 3, 5, 3, 230);
                DrawLine(data, 5, 3, 7, 5, 230);
                DrawLine(data, 7, 5, 13, 5, 230);
                DrawLine(data, 2, 5, 2, 13, 230);
                DrawLine(data, 2, 13, 13, 13, 230);
                DrawLine(data, 13, 5, 13, 13, 230);
                DrawRectOutline(data, 2, 6, 12, 7, 200);
            }, 255, 200, 80); // gold
        }

        private static Tex2D CreateScriptIcon()
        {
            return CreateIcon(data =>
            {
                DrawLine(data, 3, 1, 11, 1, 220);
                DrawLine(data, 11, 1, 13, 3, 220);
                DrawLine(data, 13, 3, 13, 14, 220);
                DrawLine(data, 3, 14, 13, 14, 220);
                DrawLine(data, 3, 1, 3, 14, 220);

                DrawLine(data, 11, 1, 11, 3, 220);
                DrawLine(data, 11, 3, 13, 3, 220);

                PutPixel(data, 6, 5, 255);
                PutPixel(data, 5, 6, 255);
                PutPixel(data, 6, 7, 255);
                PutPixel(data, 5, 8, 255);
                PutPixel(data, 6, 9, 255);

                PutPixel(data, 9, 5, 255);
                PutPixel(data, 10, 6, 255);
                PutPixel(data, 9, 7, 255);
                PutPixel(data, 10, 8, 255);
                PutPixel(data, 9, 9, 255);
            }, 190, 140, 255); // violet
        }

        private static Tex2D CreateEyeIcon()
        {
            return CreateIcon(data =>
            {
                // Eye outline
                DrawLine(data, 2, 8, 8, 3, 220);
                DrawLine(data, 8, 3, 14, 8, 220);
                DrawLine(data, 2, 8, 8, 13, 220);
                DrawLine(data, 8, 13, 14, 8, 220);
                // Pupil circle
                int cx = 8, cy = 8, r = 2;
                for (int y = 6; y <= 10; y++)
                {
                    for (int x = 6; x <= 10; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= r) PutPixel(data, x, y, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static byte ThemeByte(float channel) => (byte)Math.Clamp(channel * 255f, 0f, 255f);

        private static void LerpThemeColor(Vector4 top, Vector4 bottom, float t, out byte r, out byte g, out byte b)
        {
            r = ThemeByte(top.X + (bottom.X - top.X) * t);
            g = ThemeByte(top.Y + (bottom.Y - top.Y) * t);
            b = ThemeByte(top.Z + (bottom.Z - top.Z) * t);
        }

        private static Tex2D CreatePlayIcon()
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.SliderFillTopColor;
            Vector4 bottom = theme.SliderFillBottomColor;

            return CreateIcon(data =>
            {
                const int tipX = 12, baseX = 4, cy = 8, topY = 3, bottomY = 13;
                for (int y = topY; y <= bottomY; y++)
                {
                    for (int x = baseX; x <= tipX; x++)
                    {
                        if (!PointInTriangle16(x, y, tipX, cy, baseX, topY, baseX, bottomY))
                            continue;

                        float t = (y - topY) / (float)(bottomY - topY);
                        LerpThemeColor(top, bottom, t, out byte r, out byte g, out byte b);
                        PutPixel(data, x, y, r, g, b, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateArrowDownIcon()
        {
            return CreateIcon(data =>
            {
                // Inside (bright orange)
                for (int y = 7; y <= 10; y++)
                {
                    int halfW = 11 - y;
                    for (int x = 8 - halfW + 1; x <= 8 + halfW - 1; x++)
                    {
                        PutPixel(data, x, y, 255, 170, 70, 255);
                    }
                }
                // Outline (dark)
                for (int x = 3; x <= 13; x++)
                {
                    PutPixel(data, x, 6, 40, 40, 45, 255);
                }
                for (int y = 7; y <= 11; y++)
                {
                    int halfW = 11 - y;
                    PutPixel(data, 8 - halfW, y, 40, 40, 45, 255);
                    PutPixel(data, 8 + halfW, y, 40, 40, 45, 255);
                }
            }, 255, 255, 255); // White tint so custom colors are preserved
        }

        private static Tex2D CreateArrowRightIcon()
        {
            return CreateIcon(data =>
            {
                // Inside (bright cyan)
                for (int x = 7; x <= 10; x++)
                {
                    int halfH = 11 - x;
                    for (int y = 8 - halfH + 1; y <= 8 + halfH - 1; y++)
                    {
                        PutPixel(data, x, y, 100, 220, 255, 255);
                    }
                }
                // Outline (dark)
                for (int y = 3; y <= 13; y++)
                {
                    PutPixel(data, 6, y, 40, 40, 45, 255);
                }
                for (int x = 7; x <= 11; x++)
                {
                    int halfH = 11 - x;
                    PutPixel(data, x, 8 - halfH, 40, 40, 45, 255);
                    PutPixel(data, x, 8 + halfH, 40, 40, 45, 255);
                }
            }, 255, 255, 255); // White tint so custom colors are preserved
        }
        private static Tex2D CreateIcon32(Action<byte[]> drawAction, byte r = 255, byte g = 255, byte b = 255)
        {
            byte[] data = new byte[32 * 32 * 4];
            drawAction(data);
            ApplyTint(data, r, g, b);
            return Tex2D.CreateUiIcon(32, 32, data);
        }

        private static void PutPixel32(byte[] data, int x, int y, byte alpha)
        {
            if (x >= 0 && x < 32 && y >= 0 && y < 32)
            {
                int i = (y * 32 + x) * 4;
                data[i] = 255;
                data[i + 1] = 255;
                data[i + 2] = 255;
                data[i + 3] = alpha;
            }
        }

        private static void PutPixel32(byte[] data, int x, int y, byte r, byte g, byte b, byte alpha)
        {
            if (x >= 0 && x < 32 && y >= 0 && y < 32)
            {
                int i = (y * 32 + x) * 4;
                data[i] = r;
                data[i + 1] = g;
                data[i + 2] = b;
                data[i + 3] = alpha;
            }
        }

        private static void DrawLine32(byte[] data, int x0, int y0, int x1, int y1, byte alpha)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy, e2;

            while (true)
            {
                PutPixel32(data, x0, y0, alpha);
                if (x0 == x1 && y0 == y1) break;
                e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void DrawLine32(byte[] data, int x0, int y0, int x1, int y1, byte r, byte g, byte b, byte alpha)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy, e2;

            while (true)
            {
                PutPixel32(data, x0, y0, r, g, b, alpha);
                if (x0 == x1 && y0 == y1) break;
                e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void DrawRectOutline32(byte[] data, int x, int y, int w, int h, byte alpha)
        {
            DrawLine32(data, x, y, x + w - 1, y, alpha);
            DrawLine32(data, x + w - 1, y, x + w - 1, y + h - 1, alpha);
            DrawLine32(data, x, y + h - 1, x + w - 1, y + h - 1, alpha);
            DrawLine32(data, x, y, x, y + h - 1, alpha);
        }

        private static void DrawRectOutline32(byte[] data, int x, int y, int w, int h, byte r, byte g, byte b, byte alpha)
        {
            DrawLine32(data, x, y, x + w - 1, y, r, g, b, alpha);
            DrawLine32(data, x + w - 1, y, x + w - 1, y + h - 1, r, g, b, alpha);
            DrawLine32(data, x, y + h - 1, x + w - 1, y + h - 1, r, g, b, alpha);
            DrawLine32(data, x, y, x, y + h - 1, r, g, b, alpha);
        }

        private static void DrawRectFilled32(byte[] data, int x, int y, int w, int h, byte alpha)
        {
            for (int dy = 0; dy < h; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    PutPixel32(data, x + dx, y + dy, alpha);
                }
            }
        }

        private static void DrawRectFilled32(byte[] data, int x, int y, int w, int h, byte r, byte g, byte b, byte alpha)
        {
            for (int dy = 0; dy < h; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    PutPixel32(data, x + dx, y + dy, r, g, b, alpha);
                }
            }
        }

        private static Tex2D CreateTranslateIcon32()
        {
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;

                // Horizontal Shaft - Red (X) - 3px thick
                DrawRectFilled32(data, 6, 15, 20, 3, 255, 60, 60, 255);
                // Left Arrowhead (Red)
                DrawLine32(data, 5, 16, 9, 12, 255, 60, 60, 255);
                DrawLine32(data, 5, 16, 9, 20, 255, 60, 60, 255);
                DrawLine32(data, 4, 16, 8, 12, 255, 60, 60, 255);
                DrawLine32(data, 4, 16, 8, 20, 255, 60, 60, 255);
                // Right Arrowhead (Red)
                DrawLine32(data, 26, 16, 22, 12, 255, 60, 60, 255);
                DrawLine32(data, 26, 16, 22, 20, 255, 60, 60, 255);
                DrawLine32(data, 27, 16, 23, 12, 255, 60, 60, 255);
                DrawLine32(data, 27, 16, 23, 20, 255, 60, 60, 255);

                // Vertical Shaft - Green (Y) - 3px thick
                DrawRectFilled32(data, 15, 6, 3, 20, 40, 220, 90, 255);
                // Top Arrowhead (Green)
                DrawLine32(data, 16, 5, 12, 9, 40, 220, 90, 255);
                DrawLine32(data, 16, 5, 20, 9, 40, 220, 90, 255);
                DrawLine32(data, 16, 4, 12, 8, 40, 220, 90, 255);
                DrawLine32(data, 16, 4, 20, 8, 40, 220, 90, 255);
                // Bottom Arrowhead (Green)
                DrawLine32(data, 16, 26, 12, 22, 40, 220, 90, 255);
                DrawLine32(data, 16, 26, 20, 22, 40, 220, 90, 255);
                DrawLine32(data, 16, 27, 12, 23, 40, 220, 90, 255);
                DrawLine32(data, 16, 27, 20, 23, 40, 220, 90, 255);

                // Center handle (White/Grey circle with a blue core)
                for (int y = 13; y <= 19; y++)
                {
                    for (int x = 13; x <= 19; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 3.2) PutPixel32(data, x, y, 235, 235, 240, 255);
                        if (d <= 1.5) PutPixel32(data, x, y, 50, 140, 255, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateRotateIcon32()
        {
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;
                // Outer ring
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= 9.0 && d <= 12.0)
                        {
                            double angle = Math.Atan2(y - cy, x - cx) * 180.0 / Math.PI;
                            if (angle < 0) angle += 360.0;

                            if ((angle > 15 && angle < 165) || (angle > 195 && angle < 345))
                            {
                                byte r = (byte)(30 + (angle / 360.0) * 50);
                                byte g = (byte)(130 + (angle / 360.0) * 100);
                                byte b = 255;
                                PutPixel32(data, x, y, r, g, b, 255);
                            }
                        }
                    }
                }
                // Arrowheads at the gaps to show rotation direction
                DrawLine32(data, 26, 13, 22, 10, 50, 200, 255, 255);
                DrawLine32(data, 26, 13, 28, 9, 50, 200, 255, 255);
                DrawLine32(data, 6, 19, 10, 22, 50, 200, 255, 255);
                DrawLine32(data, 6, 19, 4, 23, 50, 200, 255, 255);

                // Center sphere (Light blue shaded sphere)
                for (int y = 11; y <= 21; y++)
                {
                    for (int x = 11; x <= 21; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 5.0)
                        {
                            double distToLight = Math.Sqrt((x - 13) * (x - 13) + (y - 13) * (y - 13));
                            double factor = 1.0 - (distToLight / 8.0);
                            factor = Math.Clamp(factor, 0.2, 1.0);
                            byte val = (byte)(factor * 255);
                            PutPixel32(data, x, y, (byte)(val / 2), val, 255, 255);
                        }
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateTranslateStepIcon32()
        {
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;

                // Vertical move shaft (green)
                DrawRectFilled32(data, 15, 8, 2, 14, 40, 220, 90, 255);
                DrawLine32(data, 16, 6, 12, 10, 40, 220, 90, 255);
                DrawLine32(data, 16, 6, 20, 10, 40, 220, 90, 255);
                DrawLine32(data, 16, 5, 12, 9, 40, 220, 90, 255);
                DrawLine32(data, 16, 5, 20, 9, 40, 220, 90, 255);

                // Snap tick marks along the shaft (step increments)
                for (int i = 0; i < 5; i++)
                {
                    int y = 10 + i * 3;
                    DrawLine32(data, 18, y, 23, y, 255, 210, 70, 255);
                    DrawLine32(data, 18, y + 1, 21, y + 1, 255, 210, 70, 200);
                }

                // Horizontal reference axis (dim red)
                DrawRectFilled32(data, 8, 15, 8, 2, 255, 80, 80, 160);
                DrawLine32(data, 6, 16, 9, 13, 255, 80, 80, 160);
                DrawLine32(data, 6, 16, 9, 19, 255, 80, 80, 160);

                // Center snap hub
                for (int y = 14; y <= 18; y++)
                {
                    for (int x = 14; x <= 18; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 2.0) PutPixel32(data, x, y, 255, 210, 70, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateRotateStepIcon32()
        {
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;

                // Stepped rotation ring with tick marks
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= 9.0 && d <= 11.0)
                        {
                            double angle = Math.Atan2(y - cy, x - cx) * 180.0 / Math.PI;
                            if (angle < 0) angle += 360.0;

                            // Dashed ring segments to suggest discrete steps
                            int segment = (int)(angle / 22.5) % 2;
                            if (segment == 0)
                                PutPixel32(data, x, y, 50, 180, 255, 255);
                        }
                    }
                }

                // Radial degree ticks on the ring
                for (int i = 0; i < 8; i++)
                {
                    double rad = i * Math.PI / 4.0;
                    int ox = cx + (int)(12.0 * Math.Cos(rad));
                    int oy = cy + (int)(12.0 * Math.Sin(rad));
                    int ix = cx + (int)(8.5 * Math.Cos(rad));
                    int iy = cy + (int)(8.5 * Math.Sin(rad));
                    DrawLine32(data, ix, iy, ox, oy, 255, 210, 70, 255);
                }

                // Active step wedge (highlight one increment)
                for (int theta = 0; theta <= 22; theta++)
                {
                    double rad = theta * Math.PI / 180.0;
                    for (int r = 8; r <= 11; r++)
                    {
                        int x = cx + (int)(r * Math.Cos(rad));
                        int y = cy + (int)(r * Math.Sin(rad));
                        PutPixel32(data, x, y, 255, 210, 70, 255);
                    }
                }

                // Direction arrow on ring
                DrawLine32(data, 24, 10, 27, 7, 255, 210, 70, 255);
                DrawLine32(data, 24, 10, 27, 13, 255, 210, 70, 255);

                // Center hub
                for (int y = 13; y <= 19; y++)
                {
                    for (int x = 13; x <= 19; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 2.2) PutPixel32(data, x, y, 235, 235, 240, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateResizeStepIcon32()
        {
            return CreateIcon32(data =>
            {
                // Outer box
                DrawRectFilled32(data, 7, 8, 18, 2, 80, 170, 255, 255);
                DrawRectFilled32(data, 7, 22, 18, 2, 80, 170, 255, 255);
                DrawRectFilled32(data, 7, 8, 2, 16, 80, 170, 255, 255);
                DrawRectFilled32(data, 23, 8, 2, 16, 80, 170, 255, 255);

                // Inner fill hint
                DrawRectFilled32(data, 10, 11, 12, 10, 80, 170, 255, 50);

                // Step ticks along bottom and right (resize increments)
                for (int i = 0; i < 4; i++)
                {
                    int x = 9 + i * 4;
                    DrawLine32(data, x, 25, x, 29, 255, 210, 70, 255);
                    int y = 10 + i * 4;
                    DrawLine32(data, 26, y, 30, y, 255, 210, 70, 255);
                }

                // Corner handle
                DrawRectFilled32(data, 21, 20, 6, 6, 255, 210, 70, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateScaleIcon32()
        {
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;

                // Draw thick X axis line (Red)
                DrawRectFilled32(data, 17, 15, 8, 3, 255, 60, 60, 255);
                // Draw 3D Red Cube at end
                DrawRectFilled32(data, 25, 13, 6, 6, 255, 50, 50, 255);
                DrawRectFilled32(data, 25, 11, 6, 2, 255, 120, 120, 255); // Top highlight
                DrawRectFilled32(data, 30, 13, 2, 6, 180, 30, 30, 255); // Side shadow

                // Draw thick Y axis line (Green)
                DrawRectFilled32(data, 15, 7, 3, 8, 40, 220, 90, 255);
                // Draw 3D Green Cube at end
                DrawRectFilled32(data, 13, 2, 6, 6, 40, 210, 90, 255);
                DrawRectFilled32(data, 13, 0, 6, 2, 120, 250, 150, 255); // Top highlight
                DrawRectFilled32(data, 18, 2, 2, 6, 20, 150, 60, 255); // Side shadow

                // Draw thick Z axis line (Blue)
                DrawLine32(data, 13, 19, 9, 23, 50, 140, 255, 255);
                DrawLine32(data, 14, 19, 10, 23, 50, 140, 255, 255);
                // Draw 3D Blue Cube at end
                DrawRectFilled32(data, 5, 22, 6, 6, 50, 140, 255, 255);
                DrawRectFilled32(data, 5, 20, 6, 2, 120, 190, 255, 255); // Top highlight
                DrawRectFilled32(data, 10, 22, 2, 6, 30, 90, 200, 255); // Side shadow

                // Center handle (3D Silver Cube)
                DrawRectFilled32(data, 13, 14, 6, 6, 200, 200, 205, 255);
                DrawRectFilled32(data, 13, 12, 6, 2, 240, 240, 245, 255); // Top highlight
                DrawRectFilled32(data, 18, 14, 2, 6, 140, 140, 145, 255); // Side shadow
            }, 255, 255, 255);
        }

        private static Tex2D CreateAlignIcon32()
        {
            return CreateIcon32(data =>
            {
                // Surface the object snaps onto
                DrawRectFilled32(data, 4, 24, 24, 3, 180, 180, 190, 255);
                DrawRectFilled32(data, 4, 23, 24, 1, 220, 220, 230, 255);

                // Vertical down arrow (green Y-) onto the surface
                DrawRectFilled32(data, 15, 8, 3, 12, 40, 220, 90, 255);
                DrawLine32(data, 16, 22, 11, 16, 40, 220, 90, 255);
                DrawLine32(data, 16, 22, 21, 16, 40, 220, 90, 255);
                DrawLine32(data, 16, 21, 11, 15, 40, 220, 90, 255);
                DrawLine32(data, 16, 21, 21, 15, 40, 220, 90, 255);

                // Horizontal both-ways (red X)
                DrawRectFilled32(data, 7, 10, 18, 3, 255, 60, 60, 255);
                DrawLine32(data, 5, 11, 9, 7, 255, 60, 60, 255);
                DrawLine32(data, 5, 11, 9, 15, 255, 60, 60, 255);
                DrawLine32(data, 27, 11, 23, 7, 255, 60, 60, 255);
                DrawLine32(data, 27, 11, 23, 15, 255, 60, 60, 255);

                // Center marker
                for (int y = 9; y <= 13; y++)
                {
                    for (int x = 14; x <= 18; x++)
                    {
                        double d = Math.Sqrt((x - 16) * (x - 16) + (y - 11) * (y - 11));
                        if (d <= 2.2) PutPixel32(data, x, y, 235, 235, 240, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static bool PointInTriangle16(
            int px, int py,
            int ax, int ay, int bx, int by, int cx, int cy)
        {
            float s1 = (px - cx) * (ay - cy) - (ax - cx) * (py - cy);
            float s2 = (px - ax) * (by - ay) - (bx - ax) * (py - ay);
            float s3 = (px - bx) * (cy - by) - (cx - bx) * (py - by);
            bool hasNeg = s1 < 0 || s2 < 0 || s3 < 0;
            bool hasPos = s1 > 0 || s2 > 0 || s3 > 0;
            return !(hasNeg && hasPos);
        }

        private static bool PointInTriangle32(
            int px, int py,
            int ax, int ay, int bx, int by, int cx, int cy)
        {
            float s1 = (px - cx) * (ay - cy) - (ax - cx) * (py - cy);
            float s2 = (px - ax) * (by - ay) - (bx - ax) * (py - ay);
            float s3 = (px - bx) * (cy - by) - (cx - bx) * (py - by);
            bool hasNeg = s1 < 0 || s2 < 0 || s3 < 0;
            bool hasPos = s1 > 0 || s2 > 0 || s3 > 0;
            return !(hasNeg && hasPos);
        }

        private static Tex2D CreatePlayIcon32()
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.SliderFillTopColor;
            Vector4 bottom = theme.SliderFillBottomColor;

            return CreateIcon32(data =>
            {
                const int tipX = 23, baseX = 10, topY = 8, bottomY = 24, cy = 16;
                for (int y = topY; y <= bottomY; y++)
                {
                    for (int x = baseX; x <= tipX; x++)
                    {
                        if (!PointInTriangle32(x, y, tipX, cy, baseX, topY, baseX, bottomY))
                            continue;

                        float t = (y - topY) / (float)(bottomY - topY);
                        LerpThemeColor(top, bottom, t, out byte r, out byte g, out byte b);
                        PutPixel32(data, x, y, r, g, b, 255);
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateStopIcon32()
        {
            var theme = GameUI.CurrentTheme;
            Vector4 fillTop = theme.CheckboxCheckedTopColor;
            Vector4 fillBottom = theme.CheckboxCheckedBottomColor;

            return CreateIcon32(data =>
            {
                const int left = 11, rectTop = 11, size = 10;
                for (int y = rectTop; y < rectTop + size; y++)
                {
                    float t = (y - rectTop) / (float)(size - 1);
                    LerpThemeColor(fillTop, fillBottom, t, out byte r, out byte g, out byte b);
                    for (int x = left; x < left + size; x++)
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreatePauseIcon32()
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.SliderFillTopColor;
            Vector4 bottom = theme.SliderFillBottomColor;

            return CreateIcon32(data =>
            {
                const int barW = 4, gap = 4, barH = 14, topY = 9;
                int left0 = 10;
                int left1 = left0 + barW + gap;
                for (int y = topY; y < topY + barH; y++)
                {
                    float t = (y - topY) / (float)(barH - 1);
                    LerpThemeColor(top, bottom, t, out byte r, out byte g, out byte b);
                    for (int x = left0; x < left0 + barW; x++)
                        PutPixel32(data, x, y, r, g, b, 255);
                    for (int x = left1; x < left1 + barW; x++)
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }, 255, 255, 255);
        }

        private static void FillThemeTriangle32(
            byte[] data, int ax, int ay, int bx, int by, int cx, int cy, Vector4 top, Vector4 bottom)
        {
            int minX = Math.Min(ax, Math.Min(bx, cx));
            int maxX = Math.Max(ax, Math.Max(bx, cx));
            int minY = Math.Min(ay, Math.Min(by, cy));
            int maxY = Math.Max(ay, Math.Max(by, cy));
            for (int y = minY; y <= maxY; y++)
            {
                float t = (maxY == minY) ? 0f : (y - minY) / (float)(maxY - minY);
                LerpThemeColor(top, bottom, t, out byte r, out byte g, out byte b);
                for (int x = minX; x <= maxX; x++)
                {
                    if (PointInTriangle32(x, y, ax, ay, bx, by, cx, cy))
                        PutPixel32(data, x, y, r, g, b, 255);
                }
            }
        }

        private static Tex2D CreateRewindIcon32()
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.SliderFillTopColor;
            Vector4 bottom = theme.SliderFillBottomColor;

            return CreateIcon32(data =>
            {
                FillThemeTriangle32(data, 5, 16, 15, 8, 15, 24, top, bottom);
                FillThemeTriangle32(data, 14, 16, 24, 8, 24, 24, top, bottom);
            }, 255, 255, 255);
        }

        private static Tex2D CreateFastForwardIcon32()
        {
            var theme = GameUI.CurrentTheme;
            Vector4 top = theme.SliderFillTopColor;
            Vector4 bottom = theme.SliderFillBottomColor;

            return CreateIcon32(data =>
            {
                FillThemeTriangle32(data, 8, 8, 8, 24, 18, 16, top, bottom);
                FillThemeTriangle32(data, 17, 8, 17, 24, 27, 16, top, bottom);
            }, 255, 255, 255);
        }

        private static Tex2D CreateCompileIcon32()
        {
            return CreateIcon32(data =>
            {
                // Metal gear:
                int cx = 16, cy = 16;
                // Outer ring body
                for (int y = 5; y <= 27; y++)
                {
                    for (int x = 5; x <= 27; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= 5.0 && d <= 9.0)
                        {
                            PutPixel32(data, x, y, 140, 160, 185, 230); // Metallic slate blue
                        }
                    }
                }
                // Gear teeth (8 teeth)
                int[] tx = { 16, 16, 6, 26, 9, 23, 9, 23 };
                int[] ty = { 4, 28, 16, 16, 9, 23, 23, 9 };
                for (int i = 0; i < tx.Length; i++)
                {
                    // Draw a small 3x3 tooth at each point
                    DrawRectFilled32(data, tx[i] - 1, ty[i] - 1, 3, 3, 140, 160, 185, 255);
                }

                // Hammer crossing from lower-left to upper-right:
                // Handle: diagonal line from (6, 26) to (24, 8)
                DrawLine32(data, 6, 26, 24, 8, 210, 120, 50, 255); // Wooden handle (brown/orange)
                DrawLine32(data, 5, 27, 23, 9, 210, 120, 50, 255); // Double thickness
                DrawLine32(data, 6, 26, 11, 21, 80, 80, 80, 255);   // Dark rubber grip at bottom end

                // Hammer head at upper right
                DrawLine32(data, 20, 4, 27, 11, 230, 230, 245, 255); // Steel head
                DrawLine32(data, 21, 3, 28, 10, 230, 230, 245, 255);
                DrawLine32(data, 22, 2, 29, 9, 190, 190, 200, 255);  // Highlight bevel
            }, 255, 255, 255);
        }

        private static Tex2D CreateCleanIcon32()
        {
            return CreateIcon32(data =>
            {
                // ── AUTO-LAYOUT / ALIGN ── 3 rectangles snapping into a tidy grid
                // This is the universal "auto-arrange / clean layout" metaphor (Figma, Miro, Blender)

                // --- Before (messy) side: left column, staggered ---
                // Top rect, shifted left & up
                DrawRectOutline32(data, 2, 2, 9, 5, 160);
                // Middle rect, shifted right & up  
                DrawRectOutline32(data, 5, 10, 9, 5, 160);
                // Bottom rect, shifted left
                DrawRectOutline32(data, 1, 18, 9, 5, 160);

                // --- Arrow divider (→) in the centre ---
                DrawLine32(data, 13, 13, 17, 13, 230);
                DrawLine32(data, 13, 14, 17, 14, 230);
                DrawLine32(data, 13, 15, 17, 15, 230);
                // Arrowhead
                PutPixel32(data, 18, 12, 230); PutPixel32(data, 19, 13, 230);
                PutPixel32(data, 19, 14, 230); PutPixel32(data, 19, 15, 230);
                PutPixel32(data, 18, 16, 230);

                // --- After (tidy) side: right column, neatly stacked ---
                DrawRectFilled32(data, 21, 3,  9, 5, 230);  // top
                DrawRectFilled32(data, 21, 11, 9, 5, 230);  // middle
                DrawRectFilled32(data, 21, 19, 9, 5, 230);  // bottom
                // Outlines for contrast
                DrawRectOutline32(data, 21, 3,  9, 5, 255);
                DrawRectOutline32(data, 21, 11, 9, 5, 255);
                DrawRectOutline32(data, 21, 19, 9, 5, 255);
            }, 100, 210, 255); // cyan – auto-layout/clean
        }

        private static Tex2D CreateExportIcon32()
        {
            return CreateIcon32(data =>
            {
                // Document / File container in the background: x from 4 to 20, y from 4 to 28
                DrawRectOutline32(data, 4, 4, 17, 24, 120, 180, 240, 240); // Nice blue/cyan folder outline
                DrawRectFilled32(data, 5, 5, 15, 22, 60, 90, 120, 80); // Translucent dark blue inside
                
                // Document top-right folded corner
                DrawLine32(data, 17, 4, 21, 8, 120, 180, 240, 255);
                DrawLine32(data, 17, 4, 17, 8, 120, 180, 240, 255);
                DrawLine32(data, 17, 8, 21, 8, 120, 180, 240, 255);

                // Big bright green arrow emerging to the right:
                // Shaft: y from 13 to 18, x from 10 to 24
                DrawRectFilled32(data, 10, 13, 15, 6, 80, 220, 100, 255); // Green arrow shaft
                
                // Arrowhead pointing right: x from 25 to 30
                for (int x = 25; x <= 30; x++)
                {
                    int span = 30 - x;
                    DrawLine32(data, x, 16 - span, x, 16 + span, 80, 220, 100, 255);
                    PutPixel32(data, x, 16 - span, 200, 255, 210, 255);
                    PutPixel32(data, x, 16 + span, 200, 255, 210, 255);
                }
                
                DrawLine32(data, 10, 12, 24, 12, 200, 255, 210, 255);
                DrawLine32(data, 10, 19, 24, 19, 200, 255, 210, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreateWindowIcon32()
        {
            return CreateIcon32(data =>
            {
                // UI Window outline in Cyan
                DrawRectOutline32(data, 2, 2, 28, 28, 30, 190, 255, 255);
                // Title bar line
                DrawLine32(data, 2, 8, 29, 8, 30, 190, 255, 255);
                
                // Mini macOS/QT style close, min, max window dots (Red, Yellow, Green)
                PutPixel32(data, 5, 5, 255, 80, 80, 255);
                PutPixel32(data, 8, 5, 255, 200, 50, 255);
                PutPixel32(data, 11, 5, 50, 220, 80, 255);
                
                // Inner layout pane splitters (Docking layout metaphor)
                // Vertical split at x=11
                DrawLine32(data, 11, 9, 11, 29, 30, 190, 255, 180);
                // Horizontal split on the right side at y=19
                DrawLine32(data, 12, 19, 29, 19, 30, 190, 255, 180);
                
                // Content mockups inside panes:
                // Left pane lines (sidebar properties list)
                DrawLine32(data, 4, 13, 8, 13, 150, 160, 170, 200);
                DrawLine32(data, 4, 17, 9, 17, 150, 160, 170, 200);
                DrawLine32(data, 4, 21, 7, 21, 150, 160, 170, 200);
                
                // Right top pane grid center
                DrawRectFilled32(data, 15, 12, 4, 4, 255, 210, 50, 200); // Small yellow grid block
                DrawRectFilled32(data, 22, 12, 4, 4, 50, 220, 80, 200);  // Small green grid block
            }, 255, 255, 255);
        }

        private static Tex2D CreateLogicGraphIcon32()
        {
            return CreateIcon32(data =>
            {
                // Logic node graph representation: 3 node boxes connected by logic wires.
                // Node 1: Green Input Box (x=4 to 11, y=6 to 12)
                DrawRectOutline32(data, 4, 6, 8, 7, 40, 220, 90, 255);
                DrawRectFilled32(data, 5, 7, 6, 5, 25, 110, 45, 120);
                // Node 1 title bar inside (darker green)
                DrawLine32(data, 5, 7, 10, 7, 40, 220, 90, 180);
                
                // Node 2: Purple Helper Box (x=4 to 11, y=18 to 24)
                DrawRectOutline32(data, 4, 18, 8, 7, 180, 100, 255, 255);
                DrawRectFilled32(data, 5, 19, 6, 5, 90, 50, 128, 120);
                // Node 2 title bar
                DrawLine32(data, 5, 19, 10, 19, 180, 100, 255, 180);

                // Node 3: Blue Output Box (x=20 to 27, y=12 to 18)
                DrawRectOutline32(data, 20, 12, 8, 7, 50, 140, 255, 255);
                DrawRectFilled32(data, 21, 13, 6, 5, 25, 70, 128, 120);
                // Node 3 title bar
                DrawLine32(data, 21, 13, 26, 13, 50, 140, 255, 180);

                // Output port dots:
                PutPixel32(data, 12, 9, 255, 255, 255, 255); // Node 1 output port
                PutPixel32(data, 12, 21, 255, 255, 255, 255); // Node 2 output port
                // Input port dots:
                PutPixel32(data, 19, 14, 255, 255, 255, 255); // Node 3 input port 1
                PutPixel32(data, 19, 16, 255, 255, 255, 255); // Node 3 input port 2

                // Wires/Links (Gold/Amber curves)
                // Link 1: (12, 9) -> (19, 14)
                DrawLine32(data, 13, 9, 15, 9, 255, 200, 20, 255);
                DrawLine32(data, 15, 9, 17, 14, 255, 200, 20, 255);
                DrawLine32(data, 17, 14, 18, 14, 255, 200, 20, 255);

                // Link 2: (12, 21) -> (19, 16)
                DrawLine32(data, 13, 21, 15, 21, 255, 200, 20, 255);
                DrawLine32(data, 15, 21, 17, 16, 255, 200, 20, 255);
                DrawLine32(data, 17, 16, 18, 16, 255, 200, 20, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreatePinnedIcon()
        {
            return CreateIcon(data =>
            {
                // Pushpin head
                int cx = 9, cy = 5, r = 3;
                for (int y = 0; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= r)
                            PutPixel(data, x, y, 255, 220, 90, 255);
                        else if (d <= r + 0.6)
                            PutPixel(data, x, y, 255, 200, 60, 220);
                    }
                }

                // Needle
                DrawLine(data, 8, 8, 4, 14, 210, 210, 220, 255);
                DrawLine(data, 9, 8, 5, 14, 210, 210, 220, 255);
                PutPixel(data, 3, 14, 180, 180, 190, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreatePinnedIcon32()
        {
            return CreateIcon32(data =>
            {
                // Badge backing
                int cx = 16, cy = 16;
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 14.0)
                            PutPixel32(data, x, y, 20, 22, 28, 220);
                        else if (d <= 15.0)
                            PutPixel32(data, x, y, 255, 210, 70, 255);
                    }
                }

                // Pin head
                int hx = 16, hy = 10, hr = 5;
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - hx) * (x - hx) + (y - hy) * (y - hy));
                        if (d <= hr)
                            PutPixel32(data, x, y, 255, 220, 80, 255);
                        else if (d <= hr + 1.0)
                            PutPixel32(data, x, y, 255, 190, 40, 255);
                    }
                }

                // Highlight on pin head
                PutPixel32(data, 14, 8, 255, 245, 180, 255);
                PutPixel32(data, 15, 8, 255, 245, 180, 255);
                PutPixel32(data, 14, 9, 255, 245, 180, 200);

                // Needle
                DrawLine32(data, 15, 15, 10, 24, 230, 230, 240, 255);
                DrawLine32(data, 16, 15, 11, 24, 230, 230, 240, 255);
                DrawLine32(data, 17, 15, 12, 24, 210, 210, 220, 255);
                PutPixel32(data, 9, 24, 190, 190, 200, 255);
                PutPixel32(data, 10, 25, 190, 190, 200, 255);
            }, 255, 255, 255);
        }

        private static Tex2D CreatePostProcessIcon32()
        {
            return CreateIcon32(data =>
            {
                // Photo slide boundary / frame (Cyan outline)
                DrawRectOutline32(data, 2, 2, 28, 28, 30, 190, 255, 255);
                
                // Translucent fill
                DrawRectFilled32(data, 3, 3, 26, 26, 40, 40, 45, 80);

                // Mountain ridges split down the middle (x=16)
                // Left Side (x < 16) -> Monochromatic Grayscale/Subtle Tone
                // Peak left at x=10, y=14
                DrawLine32(data, 3, 22, 10, 14, 130, 130, 135, 255);
                DrawLine32(data, 10, 14, 16, 20, 110, 110, 115, 255);
                // Secondary lower peak left
                DrawLine32(data, 7, 22, 13, 17, 90, 90, 95, 255);
                DrawLine32(data, 13, 17, 16, 20, 90, 90, 95, 255);

                // Right Side (x >= 16) -> Vibrant color graded / saturated
                // Peak right at x=22, y=14
                DrawLine32(data, 16, 20, 22, 14, 40, 220, 90, 255); // Neon Green peak
                DrawLine32(data, 22, 14, 28, 22, 30, 180, 80, 255);
                // Secondary lower peak right
                DrawLine32(data, 16, 20, 25, 11, 40, 150, 255, 255); // Cobalt Blue peak
                DrawLine32(data, 25, 11, 28, 14, 30, 110, 210, 255);
                
                // Vibrant Sun on right side
                for (int y = 5; y <= 11; y++)
                {
                    for (int x = 18; x <= 24; x++)
                    {
                        double d = Math.Sqrt((x - 21) * (x - 21) + (y - 8) * (y - 8));
                        if (d <= 2.8) PutPixel32(data, x, y, 255, 200, 20, 255); // Golden Sun
                    }
                }

                // Vertical slider bar representing split effect screen (White)
                DrawLine32(data, 16, 2, 16, 29, 255, 255, 255, 255);
                
                // Split slider handle circle in center
                PutPixel32(data, 16, 15, 255, 255, 255, 255);
                PutPixel32(data, 16, 16, 255, 255, 255, 255);
                PutPixel32(data, 15, 15, 255, 255, 255, 255);
                PutPixel32(data, 17, 15, 255, 255, 255, 255);
                PutPixel32(data, 15, 16, 255, 255, 255, 255);
                PutPixel32(data, 17, 16, 255, 255, 255, 255);
            }, 255, 255, 255);
        }

        private static Tex2D? _light128;
        private static Tex2D? _camera128;
        private static Tex2D? _audio128;
        private static Tex2D? _node128;
        private static Tex2D? _scene128;
        private static OpaqueContentBounds? _light128Content;
        private static OpaqueContentBounds? _camera128Content;
        private static OpaqueContentBounds? _audio128Content;
        private static OpaqueContentBounds? _node128Content;

        public static Tex2D Light128 => _light128 ??= CreateLightIcon128();
        public static Tex2D Camera128 => _camera128 ??= CreateCameraIcon128();
        public static Tex2D Audio128 => _audio128 ??= CreateAudioViewportIcon128();
        public static Tex2D Node128 => _node128 ??= CreateNodeIcon128();

        /// <summary>Opaque pixel bounds of viewport light/camera/sound icons (excludes transparent padding).</summary>
        public readonly struct OpaqueContentBounds
        {
            public OpaqueContentBounds(Vector2 uvMin, Vector2 uvMax, int pixelWidth, int pixelHeight)
            {
                UvMin = uvMin;
                UvMax = uvMax;
                PixelWidth = pixelWidth;
                PixelHeight = pixelHeight;
            }

            public Vector2 UvMin { get; }
            public Vector2 UvMax { get; }
            public int PixelWidth { get; }
            public int PixelHeight { get; }
        }

        public static OpaqueContentBounds Light128Content =>
            _light128Content ??= MeasureOpaqueContent(Light128);
        public static OpaqueContentBounds Camera128Content =>
            _camera128Content ??= MeasureOpaqueContent(Camera128);
        public static OpaqueContentBounds Audio128Content =>
            _audio128Content ??= MeasureOpaqueContent(Audio128);
        public static OpaqueContentBounds Node128Content =>
            _node128Content ??= MeasureOpaqueContent(Node128);

        /// <summary>
        /// Screen size for a 128×128 viewport icon when drawn at <paramref name="fullDisplaySize"/>,
        /// shrunk to the opaque content region only.
        /// </summary>
        public static Vector2 ViewportIconDisplaySize(in OpaqueContentBounds content, float fullDisplaySize = 80f)
        {
            float scale = fullDisplaySize / 128f;
            return new Vector2(content.PixelWidth * scale, content.PixelHeight * scale);
        }

        private static OpaqueContentBounds MeasureOpaqueContent(Tex2D tex, byte alphaThreshold = 24)
        {
            byte[] data = tex.GetPixelData();
            int w = Math.Max(tex.Width, 1);
            int h = Math.Max(tex.Height, 1);
            int minX = w, minY = h, maxX = -1, maxY = -1;

            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    if (data[row + x * 4 + 3] < alphaThreshold)
                        continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }

            if (maxX < minX || maxY < minY)
            {
                return new OpaqueContentBounds(Vector2.Zero, Vector2.One, w, h);
            }

            // One-pixel pad so soft AA edges are not clipped.
            minX = Math.Max(0, minX - 1);
            minY = Math.Max(0, minY - 1);
            maxX = Math.Min(w - 1, maxX + 1);
            maxY = Math.Min(h - 1, maxY + 1);

            float invW = 1f / w;
            float invH = 1f / h;
            return new OpaqueContentBounds(
                new Vector2(minX * invW, minY * invH),
                new Vector2((maxX + 1) * invW, (maxY + 1) * invH),
                maxX - minX + 1,
                maxY - minY + 1);
        }

        public static Tex2D Scene128 => _scene128 ??= CreateSceneIcon128();
        public static Tex2D Material128 => _material128 ??= CreateMaterialIcon128();
        private static Tex2D? _refresh128;
        public static Tex2D Refresh128 => _refresh128 ??= CreateRefreshIcon128();

        /// <summary>16×16 scene-graph tree icon for sound nodes.</summary>
        public static Tex2D Audio => _audio ??= CreateAudioIcon();
        private static Tex2D? _audio;

        private static Tex2D CreateIcon128(Action<byte[]> drawAction, byte r = 255, byte g = 255, byte b = 255)
        {
            byte[] data = new byte[128 * 128 * 4];
            drawAction(data);
            ApplyTint128(data, r, g, b);
            return Tex2D.CreateUiIcon(128, 128, data);
        }

        private static Tex2D CreateRefreshIcon128()
        {
            return CreateIcon128(data =>
            {
                const int cx = 64;
                const int cy = 64;
                const int radius = 38;

                // Clockwise refresh arc (gap at lower-left for arrowhead).
                for (int angle = 55; angle < 325; angle++)
                {
                    double rad = angle * Math.PI / 180.0;
                    for (int ring = -5; ring <= 5; ring++)
                    {
                        double r = radius + ring * 0.55;
                        int x = cx + (int)Math.Round(r * Math.Cos(rad));
                        int y = cy + (int)Math.Round(r * Math.Sin(rad));
                        byte alpha = (byte)(235 - Math.Abs(ring) * 18);
                        PutPixel128(data, x, y, alpha);
                    }
                }

                // Arrow head at the top of the arc.
                DrawLine128(data, 92, 34, 102, 24, 255);
                DrawLine128(data, 92, 34, 82, 24, 255);
                DrawLine128(data, 93, 33, 101, 25, 255);
                DrawLine128(data, 91, 35, 83, 25, 255);
                DrawLine128(data, 94, 32, 100, 26, 220);
                DrawLine128(data, 90, 36, 84, 26, 220);

                // Small tail accent near the gap.
                DrawLine128(data, 36, 88, 28, 96, 200);
                DrawLine128(data, 37, 89, 29, 97, 180);
            }, 110, 210, 255);
        }

        private static void ApplyTint128(byte[] data, byte r, byte g, byte b)
        {
            if (r == 255 && g == 255 && b == 255) return;
            for (int i = 0; i < data.Length; i += 4)
            {
                if (data[i + 3] > 0)
                {
                    data[i]     = r;
                    data[i + 1] = g;
                    data[i + 2] = b;
                }
            }
        }

        private static void PutPixel128(byte[] data, int x, int y, byte alpha)
        {
            if (x >= 0 && x < 128 && y >= 0 && y < 128)
            {
                int i = (y * 128 + x) * 4;
                data[i] = 255;
                data[i + 1] = 255;
                data[i + 2] = 255;
                data[i + 3] = alpha;
            }
        }

        private static void PutPixel128(byte[] data, int x, int y, byte r, byte g, byte b, byte alpha)
        {
            if (x >= 0 && x < 128 && y >= 0 && y < 128)
            {
                int i = (y * 128 + x) * 4;
                data[i] = r;
                data[i + 1] = g;
                data[i + 2] = b;
                data[i + 3] = alpha;
            }
        }

        private static void DrawLine128(byte[] data, int x0, int y0, int x1, int y1, byte alpha)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy, e2;

            while (true)
            {
                PutPixel128(data, x0, y0, alpha);
                if (x0 == x1 && y0 == y1) break;
                e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void DrawLine128(byte[] data, int x0, int y0, int x1, int y1, byte r, byte g, byte b, byte alpha)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy, e2;

            while (true)
            {
                PutPixel128(data, x0, y0, r, g, b, alpha);
                if (x0 == x1 && y0 == y1) break;
                e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static Tex2D CreateNodeIcon128()
        {
            return CreateIcon128(data =>
            {
                const int cx = 64;
                const int cy = 64;
                DrawAxis128(data, cx, cy, cx + 40, cy, 220, 70, 70);
                DrawAxis128(data, cx, cy, cx, cy - 40, 70, 200, 80);
                DrawAxis128(data, cx, cy, cx - 28, cy + 28, 70, 140, 230);

                const int r = 16;
                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist <= r - 1.5)
                            PutPixel128(data, x, y, 90, 90, 96, 255);
                        else if (dist <= r + 1.5)
                            PutPixel128(data, x, y, 230, 230, 235, 255);
                    }
                }

                for (int y = cy - 2; y <= cy + 2; y++)
                    for (int x = cx - 2; x <= cx + 2; x++)
                        PutPixel128(data, x, y, 255, 255, 255, 255);
            });
        }

        private static void DrawAxis128(byte[] data, int x0, int y0, int x1, int y1, byte r, byte g, byte b)
        {
            for (int oy = -2; oy <= 2; oy++)
                for (int ox = -2; ox <= 2; ox++)
                    DrawLine128(data, x0 + ox, y0 + oy, x1 + ox, y1 + oy, r, g, b, 255);
        }

        private static Tex2D CreateLightIcon128()
        {
            return CreateIcon128(data =>
            {
                int cx = 64, cy = 52, r = 24;
                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist <= r)
                        {
                            double factor = 1.0 - (dist / r);
                            byte a = (byte)(100 + factor * 155);
                            PutPixel128(data, x, y, 255, 235, 120, a);
                        }
                        else if (dist <= r + 4)
                        {
                            double factor = 1.0 - ((dist - r) / 4.0);
                            byte a = (byte)(factor * 100);
                            PutPixel128(data, x, y, 255, 235, 120, a);
                        }
                    }
                }

                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist >= r - 1.5 && dist <= r + 1.5)
                        {
                            PutPixel128(data, x, y, 255, 240, 150, 255);
                        }
                    }
                }

                for (int y = 74; y <= 78; y++)
                {
                    for (int x = 52; x <= 76; x++)
                        PutPixel128(data, x, y, 180, 180, 180, 255);
                }
                for (int y = 79; y <= 84; y++)
                {
                    for (int x = 56; x <= 72; x++)
                        PutPixel128(data, x, y, 150, 150, 150, 255);
                }
                for (int y = 85; y <= 88; y++)
                {
                    for (int x = 60; x <= 68; x++)
                        PutPixel128(data, x, y, 100, 100, 100, 255);
                }

                int rayLen = 14;
                int[][] rayDirs = new int[][]
                {
                    new int[] { 0, -1 },
                    new int[] { 1, 0 },
                    new int[] { 0, 1 },
                    new int[] { -1, 0 },
                    new int[] { 1, -1 },
                    new int[] { 1, 1 },
                    new int[] { -1, 1 },
                    new int[] { -1, -1 }
                };

                foreach (var dir in rayDirs)
                {
                    int startX = cx + dir[0] * (r + 6);
                    int startY = cy + dir[1] * (r + 6);
                    int endX = cx + dir[0] * (r + 6 + rayLen);
                    int endY = cy + dir[1] * (r + 6 + rayLen);
                    DrawLine128(data, startX, startY, endX, endY, 255, 220, 80, 255);
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateCameraIcon128()
        {
            return CreateIcon128(data =>
            {
                int rx1 = 46, ry1 = 32, rr = 12;
                int rx2 = 72, ry2 = 32;

                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        double d1 = Math.Sqrt((x - rx1) * (x - rx1) + (y - ry1) * (y - ry1));
                        double d2 = Math.Sqrt((x - rx2) * (x - rx2) + (y - ry2) * (y - ry2));
                        
                        if (d1 <= rr || d2 <= rr)
                        {
                            byte a = 180;
                            if (d1 <= rr - 3 || d2 <= rr - 3)
                            {
                                if (d1 <= 3 || d2 <= 3) a = 0;
                                else a = 255;
                            }
                            if (a > 0) PutPixel128(data, x, y, 160, 200, 255, a);
                        }
                    }
                }

                for (int y = 44; y <= 84; y++)
                {
                    for (int x = 32; x <= 86; x++)
                    {
                        PutPixel128(data, x, y, 120, 160, 220, 255);
                    }
                }

                for (int x = 32; x <= 86; x++)
                {
                    PutPixel128(data, x, 44, 180, 210, 255, 255);
                    PutPixel128(data, x, 84, 80, 110, 160, 255);
                }
                for (int y = 44; y <= 84; y++)
                {
                    PutPixel128(data, 32, y, 180, 210, 255, 255);
                    PutPixel128(data, 86, y, 80, 110, 160, 255);
                }

                for (int x = 86; x <= 104; x++)
                {
                    float pct = (x - 86) / 18.0f;
                    int halfH = (int)(10 + pct * 10);
                    int yStart = 64 - halfH;
                    int yEnd = 64 + halfH;
                    
                    for (int y = yStart; y <= yEnd; y++)
                    {
                        PutPixel128(data, x, y, 100, 140, 200, 255);
                    }
                }

                for (int x = 86; x <= 104; x++)
                {
                    float pct = (x - 86) / 18.0f;
                    int halfH = (int)(10 + pct * 10);
                    PutPixel128(data, x, 64 - halfH, 180, 210, 255, 255);
                    PutPixel128(data, x, 64 + halfH, 80, 110, 160, 255);
                }
                int endHalfH = 20;
                for (int y = 64 - endHalfH; y <= 64 + endHalfH; y++)
                {
                    PutPixel128(data, 104, y, 80, 110, 160, 255);
                }
            }, 255, 255, 255);
        }

        /// <summary>128×128 viewport overlay: speaker + sound waves for <c>SoundNode</c>.</summary>
        private static Tex2D CreateAudioViewportIcon128()
        {
            return CreateIcon128(data =>
            {
                // Speaker body (rounded rectangle)
                for (int y = 44; y <= 84; y++)
                {
                    for (int x = 28; x <= 52; x++)
                    {
                        bool edge = x == 28 || x == 52 || y == 44 || y == 84;
                        if (edge)
                            PutPixel128(data, x, y, 60, 200, 160, 255);
                        else if (x > 28 && x < 52 && y > 44 && y < 84)
                            PutPixel128(data, x, y, 40, 160, 130, 220);
                    }
                }

                // Cone flare
                for (int x = 52; x <= 78; x++)
                {
                    float t = (x - 52) / 26f;
                    int halfH = (int)(20 + t * 28);
                    for (int y = 64 - halfH; y <= 64 + halfH; y++)
                    {
                        bool rim = y == 64 - halfH || y == 64 + halfH || x == 78;
                        if (rim)
                            PutPixel128(data, x, y, 90, 220, 180, 255);
                        else if (Math.Abs(y - 64) < halfH - 2)
                            PutPixel128(data, x, y, 50, 170, 140, 160);
                    }
                }

                // Sound wave arcs
                int[] radii = { 14, 24, 34 };
                foreach (int radius in radii)
                {
                    int cx = 78, cy = 64;
                    for (int angle = -55; angle <= 55; angle++)
                    {
                        double rad = angle * Math.PI / 180.0;
                        for (int ring = -2; ring <= 2; ring++)
                        {
                            double r = radius + ring * 0.6;
                            int x = cx + (int)Math.Round(r * Math.Cos(rad));
                            int y = cy + (int)Math.Round(r * Math.Sin(rad));
                            byte a = (byte)(220 - Math.Abs(ring) * 40 - (radius - 14) * 2);
                            PutPixel128(data, x, y, 120, 235, 190, a);
                        }
                    }
                }
            }, 255, 255, 255);
        }

        private static Tex2D CreateOmniIcon32()
        {
            return CreateIcon32(data =>
            {
                int cx = 16, cy = 16;

                // 1. Draw a circular arc in Cyan/Blue (representing rotation)
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        // A nice ring of radius 10, thickness 1.5px
                        if (Math.Abs(d - 10.0) <= 0.9)
                        {
                            PutPixel32(data, x, y, 50, 180, 255, 255); // Cyan
                        }
                    }
                }

                // 2. Draw axes (Translation shafts) - 2px thick
                // Horizontal Shaft - Red (X)
                DrawRectFilled32(data, 7, 15, 18, 2, 255, 60, 60, 255);
                // Vertical Shaft - Green (Y)
                DrawRectFilled32(data, 15, 7, 2, 18, 40, 220, 90, 255);

                // 3. Arrowheads
                // Right Arrowhead (Red)
                DrawLine32(data, 26, 16, 22, 12, 255, 60, 60, 255);
                DrawLine32(data, 26, 16, 22, 20, 255, 60, 60, 255);
                DrawLine32(data, 27, 16, 23, 12, 255, 60, 60, 255);
                DrawLine32(data, 27, 16, 23, 20, 255, 60, 60, 255);

                // Top Arrowhead (Green)
                DrawLine32(data, 16, 5, 12, 9, 40, 220, 90, 255);
                DrawLine32(data, 16, 5, 20, 9, 40, 220, 90, 255);
                DrawLine32(data, 16, 4, 12, 8, 40, 220, 90, 255);
                DrawLine32(data, 16, 4, 20, 8, 40, 220, 90, 255);

                // 4. Center handle (Gold/Yellow circle)
                for (int y = 14; y <= 18; y++)
                {
                    for (int x = 14; x <= 18; x++)
                    {
                        double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d <= 2.2) PutPixel32(data, x, y, 240, 220, 50, 255);
                    }
                }
            }, 255, 255, 255);
        }
    }
}
