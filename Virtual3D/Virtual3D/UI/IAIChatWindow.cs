using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor.AI;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Text editor view that supports [Color=(r,g,b)], [Normal] markup, and embedded [Image:filepath] blocks with WordWrap.
    /// </summary>
    public class IAIChatTextEditor : ITextEditor
    {
        public const float ImageBlockHeight = 280f;
        public const float ImageWidth = 256f;
        public const float ImageHeight = 256f;

        public Vector4 DefaultTextColor { get; set; } = new Vector4(0.9f, 0.9f, 0.92f, 1.0f);

        private readonly Dictionary<string, Tex2D?> _imageCache = new(StringComparer.OrdinalIgnoreCase);

        public IAIChatTextEditor()
        {
            IsReadOnly = true;
            WordWrap = true;
            ShowScrollbar = true;
        }

        /// <summary>Image lines are taller than text — include that in scroll range.</summary>
        protected override float GetContentScrollHeight() => GetTotalContentHeight();

        protected override bool KeepLineUnwrapped(string line) => IsImageTag(line, out _);

        public static bool IsImageTag(string? text, out string imagePath)
        {
            imagePath = "";
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string trimmed = text.Trim();
            if (trimmed.StartsWith("[Image:", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("]"))
            {
                imagePath = trimmed.Substring(7, trimmed.Length - 8).Trim();
                return !string.IsNullOrEmpty(imagePath);
            }
            if (trimmed.StartsWith("[Image=", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("]"))
            {
                imagePath = trimmed.Substring(7, trimmed.Length - 8).Trim();
                return !string.IsNullOrEmpty(imagePath);
            }
            return false;
        }

        public float GetTotalContentHeight()
        {
            var displayLines = WordWrap ? _wrappedDisplayLines : Lines;
            float total = 0f;
            for (int i = 0; i < displayLines.Count; i++)
            {
                total += IsImageTag(displayLines[i], out _) ? ImageBlockHeight : LineHeight;
            }
            return total;
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            var theme = GameUI.CurrentTheme;
            Vector4 bg = BackgroundColor;
            Vector4 border = BorderColor;
            Vector4 selection = theme != null ? theme.InputSelectionColor : SelectionColor;
            Vector4 defaultColor = DefaultTextColor;

            renderer.DrawRect(Vector2.Zero, Size, bg, null, BlendMode.Solid);
            renderer.DrawRectOutline(Vector2.Zero, Size, border, 1.0f);

            Virtual3D.Draw.Font? drawFont = font ?? GameUI.CurrentFont;
            if (drawFont == null) return;

            float textScale = TextScale;
            float scissorW = Size.X - Padding * 2;
            if (_vScrollbar != null && _vScrollbar.IsVisible)
            {
                scissorW -= 14.0f;
            }
            renderer.PushScissor(new Vector2(Padding), new Vector2(scissorW, Size.Y - Padding * 2));

            if (WordWrap && (_wrapCacheDirty || Math.Abs(Size.X - _lastWrapWidth) > 0.1f))
            {
                UpdateWrapCache(drawFont);
            }

            var displayLines = WordWrap ? _wrappedDisplayLines : Lines;

            GetSelectionRange(out int sL, out int sC, out int eL, out int eC);
            int visualStartLine = sL;
            int visualStartCol = sC;
            int visualEndLine = eL;
            int visualEndCol = eC;
            if (WordWrap)
            {
                GetVisualPosition(sL, sC, out visualStartLine, out visualStartCol);
                GetVisualPosition(eL, eC, out visualEndLine, out visualEndCol);
            }

            float currentY = Padding - _scroll.Y;
            float viewMaxY = Size.Y - Padding;

            for (int i = 0; i < displayLines.Count; i++)
            {
                string lineText = displayLines[i];
                bool isImage = IsImageTag(lineText, out string imgPath);
                float itemH = isImage ? ImageBlockHeight : LineHeight;

                if (currentY + itemH >= Padding && currentY <= viewMaxY)
                {
                    if (isImage)
                    {
                        RenderEmbeddedImage(renderer, drawFont, imgPath, Padding - _scroll.X, currentY, textScale);
                    }
                    else
                    {
                        if (HasSelection() && i >= visualStartLine && i <= visualEndLine)
                        {
                            int startCol = Math.Clamp((i == visualStartLine) ? visualStartCol : 0, 0, lineText.Length);
                            int endCol = Math.Clamp((i == visualEndLine) ? visualEndCol : lineText.Length, 0, lineText.Length);
                            if (endCol < startCol) endCol = startCol;
                            float selX = drawFont.MeasureString(lineText.Substring(0, startCol), textScale).X;
                            float selW = drawFont.MeasureString(lineText.Substring(startCol, endCol - startCol), textScale).X;
                            if (i < visualEndLine) selW += 5;
                            renderer.DrawRect(new Vector2(Padding + selX - _scroll.X, currentY), new Vector2(selW, LineHeight), selection, null, BlendMode.Alpha);
                        }

                        float drawY = currentY + (LineHeight - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                        float curX = Padding - _scroll.X;

                        var runs = ICodeView.ParseFormattedLine(lineText, defaultColor);
                        foreach (var run in runs)
                        {
                            if (string.IsNullOrEmpty(run.Text))
                                continue;

                            drawFont.DrawString(renderer, run.Text, new Vector2(curX, drawY), textScale, run.Color);
                            curX += drawFont.MeasureString(run.Text, textScale).X;
                        }
                    }
                }

                currentY += itemH;
            }

            renderer.PopScissor();

            if (_vScrollbar != null && _vScrollbar.IsVisible)
            {
                _vScrollbar.Render(renderer, drawFont);
            }
        }

        private void RenderEmbeddedImage(Draw2D renderer, Virtual3D.Draw.Font drawFont, string imagePath, float x, float y, float textScale)
        {
            if (!_imageCache.TryGetValue(imagePath, out var tex))
            {
                if (File.Exists(imagePath))
                {
                    try
                    {
                        tex = new Tex2D(imagePath) { IsGuiPreview = true };
                        _imageCache[imagePath] = tex;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[IAIChatTextEditor] Failed to load image '{imagePath}': {ex.Message}");
                        _imageCache[imagePath] = null;
                    }
                }
            }

            float cardW = Math.Min(Size.X - Padding * 2 - 20f, ImageWidth + 16f);
            float cardH = ImageHeight + 16f;
            Vector2 cardPos = new Vector2(x + 4f, y + 4f);

            // Container card background and border
            renderer.DrawRect(cardPos, new Vector2(cardW, cardH), new Vector4(0.12f, 0.13f, 0.16f, 1.0f), null, BlendMode.Solid);
            renderer.DrawRectOutline(cardPos, new Vector2(cardW, cardH), new Vector4(0.35f, 0.40f, 0.50f, 0.8f), 1.0f);

            if (tex != null)
            {
                Vector2 imgPos = cardPos + new Vector2(8f, 8f);
                Vector2 imgSize = new Vector2(cardW - 16f, cardH - 16f);
                renderer.DrawRect(imgPos, imgSize, Vector4.One, tex, BlendMode.Alpha);
                renderer.DrawRectOutline(imgPos, imgSize, new Vector4(0.2f, 0.25f, 0.35f, 0.5f), 1.0f);
            }
            else
            {
                string status = File.Exists(imagePath) ? "[Loading image...]" : $"[Image file missing: {Path.GetFileName(imagePath)}]";
                float textY = cardPos.Y + cardH * 0.5f;
                drawFont.DrawString(renderer, status, new Vector2(cardPos.X + 16f, textY), textScale, new Vector4(0.7f, 0.7f, 0.7f, 1.0f));
            }
        }
    }

    /// <summary>
    /// Floating AI chat panel backed by LLamaSharp local LLM and StableDiffusion.NET image generator.
    /// Input field on top; reply transcript fills the area below.
    /// Supports real-time text streaming, progress-reported image generation, and embedded images.
    /// </summary>
    public class IAIChatWindow : IWindow
    {
        private const float Pad = 8f;
        private const float InputHeight = 28f;

        private static readonly string UserColorTag = "[Color=(0.35,0.75,1.00)]"; // Soft cyan/sky blue
        private static readonly string AiColorTag   = "[Color=(0.55,0.90,0.55)]"; // Soft pastel green
        private static readonly string SystemTag    = "[Color=(0.75,0.75,0.75)]"; // Muted gray
        private const string NormalTag = "[Normal]";

        private readonly TextInput _input;
        private readonly IAIChatTextEditor _replies;

        private readonly StringBuilder _transcript = new();
        private readonly ConcurrentQueue<string> _tokenQueue = new();

        private CancellationTokenSource? _generationCts;
        private volatile bool _isGenerating;
        private volatile bool _generationFinished;
        private bool _refocusPending;
        private int _modelsEpoch;
        private volatile bool _modelsUnloading;

        public TextInput Input => _input;
        public ITextEditor Replies => _replies;

        public IAIChatWindow()
        {
            ApplyStandardChrome(new Vector2(560, 480), Loc.T("AI Chat"));

            _input = new TextInput
            {
                Placeholder = Loc.T("Type a question or ask to generate an image..."),
                Size = new Vector2(200, InputHeight),
                IsInternal = true
            };
            _input.OnEnter = OnInputSubmitted;
            AddChild(_input);

            _replies = new IAIChatTextEditor
            {
                IsReadOnly = true,
                WordWrap = true,
                ShowScrollbar = true,
                FullText = "",
                IsInternal = true
            };
            AddChild(_replies);

            // Set initial greeting
            _transcript.Append($"{SystemTag}AI Chat ready. LLM: Qwen3-8B | Image: DreamShaper 8 (SD)\nAsk questions or request image generation (e.g. 'draw a sci-fi city').{NormalTag}\n\n");
            _replies.FullText = _transcript.ToString();

            // Background pre-load model so it's warm when user submits
            PreloadModel();

            OnClose += () =>
            {
                try
                {
                    _generationCts?.Cancel();
                }
                catch { }

                // Only real close (X / tab close) — not tabbing away — frees LLM + SD VRAM.
                UnloadModels();
            };
        }

        /// <summary>
        /// Reload LLM + image models after the window was closed (and VRAM freed).
        /// Safe to call when already loaded or still loading.
        /// </summary>
        public void EnsureModelsLoaded()
        {
            if (_modelsUnloading)
                return;
            if (AIChatService.Instance.IsInitialized && AIImageGenService.Instance.IsInitialized)
                return;
            if (AIChatService.Instance.IsLoading || AIImageGenService.Instance.IsLoading)
                return;

            PreloadModel();
        }

        private void UnloadModels()
        {
            int epoch = Interlocked.Increment(ref _modelsEpoch);
            _modelsUnloading = true;
            Task.Run(async () =>
            {
                void Report(string status)
                {
                    if (string.IsNullOrWhiteSpace(status))
                        return;
                    _tokenQueue.Enqueue($"{SystemTag}{status}{NormalTag}");
                }

                try
                {
                    await AIImageGenService.Instance.UnloadAsync(Report).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _tokenQueue.Enqueue($"[Color=(1.0,0.4,0.4)][Image unload failed: {ex.Message}]{NormalTag}\n");
                }

                try
                {
                    await AIChatService.Instance.UnloadAsync(Report).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _tokenQueue.Enqueue($"[Color=(1.0,0.4,0.4)][LLM unload failed: {ex.Message}]{NormalTag}\n");
                }
                finally
                {
                    if (epoch == _modelsEpoch)
                    {
                        _modelsUnloading = false;
                        // Reopened while unload was in flight — warm models again.
                        if (IsVisible)
                            PreloadModel();
                    }
                }
            });
        }

        private void PreloadModel()
        {
            Task.Run(async () =>
            {
                // LLM first, then sd.cpp Vulkan server (both stay GPU-resident).
                try
                {
                    await AIChatService.Instance.EnsureModelLoadedAsync(status =>
                    {
                        _tokenQueue.Enqueue($"{SystemTag}{status}{NormalTag}");
                    });
                }
                catch (Exception ex)
                {
                    _tokenQueue.Enqueue($"[Color=(1.0,0.4,0.4)][Model load failed: {ex.Message}]{NormalTag}\n\n");
                }

                try
                {
                    await AIImageGenService.Instance.EnsureModelLoadedAsync(status =>
                    {
                        // Keep only Loading / Loaded (no SD Debug spam).
                        if (status.Contains("Loading Image model", StringComparison.OrdinalIgnoreCase)
                            || status.Contains("Loaded image model", StringComparison.OrdinalIgnoreCase))
                        {
                            _tokenQueue.Enqueue($"{SystemTag}{status}{NormalTag}");
                        }
                    });
                }
                catch (Exception ex)
                {
                    _tokenQueue.Enqueue($"[Color=(1.0,0.4,0.4)][Image model load failed: {ex.Message}]{NormalTag}\n\n");
                }
            });
        }

        private void OnInputSubmitted(string text)
        {
            string prompt = text?.Trim() ?? "";
            if (string.IsNullOrEmpty(prompt))
                return;

            if (_isGenerating)
            {
                _tokenQueue.Enqueue($"\n[Color=(1.0,0.6,0.3)][Please wait for the AI to finish responding before asking another question.]{NormalTag}\n\n");
                return;
            }

            _input.Text = "";
            _input.CursorPos = 0;
            _refocusPending = true;

            // Ensure exactly 2 empty lines (3 newlines) between previous content/answer and "User:"
            string current = _transcript.ToString();
            int trailingNewlines = 0;
            for (int i = current.Length - 1; i >= 0; i--)
            {
                if (current[i] == '\n') trailingNewlines++;
                else if (current[i] == '\r') continue;
                else break;
            }
            string leadingSpacing = current.Length > 0 ? (trailingNewlines >= 3 ? "" : new string('\n', 3 - trailingNewlines)) : "";

            // Format User question with custom color, followed by AI label
            _tokenQueue.Enqueue($"{leadingSpacing}{UserColorTag}User: {prompt}{NormalTag}\n\n{AiColorTag}AI:{NormalTag} ");

            _isGenerating = true;
            _generationCts = new CancellationTokenSource();
            var ct = _generationCts.Token;
            _input.Placeholder = Loc.T("AI is thinking...");

            Task.Run(async () =>
            {
                try
                {
                    // Check if user submitted a direct image command
                    string? directImagePrompt = null;
                    if (prompt.StartsWith("/image ", StringComparison.OrdinalIgnoreCase))
                        directImagePrompt = prompt.Substring(7).Trim();
                    else if (prompt.StartsWith("image:", StringComparison.OrdinalIgnoreCase))
                        directImagePrompt = prompt.Substring(6).Trim();
                    else if (prompt.StartsWith("genimage:", StringComparison.OrdinalIgnoreCase))
                        directImagePrompt = prompt.Substring(9).Trim();

                    if (!string.IsNullOrEmpty(directImagePrompt))
                    {
                        await HandleImageGenerationAsync(directImagePrompt, ct);
                    }
                    else
                    {
                        var responseAccumulator = new StringBuilder();

                        await AIChatService.Instance.AskQuestionAsync(prompt, chunk =>
                        {
                            responseAccumulator.Append(chunk);
                            _tokenQueue.Enqueue(chunk);
                        }, ct);

                        string fullResponse = responseAccumulator.ToString().Trim();

                        // Check if the LLM output the GenImage directive (may span multiple lines)
                        if (TryExtractGenImagePrompt(fullResponse, out string imgDescription)
                            && !string.IsNullOrWhiteSpace(imgDescription))
                        {
                            await HandleImageGenerationAsync(imgDescription, ct);
                        }
                    }

                    // Add 2 empty lines between this answer and the next turn
                    _tokenQueue.Enqueue("\n\n\n");
                }
                catch (OperationCanceledException)
                {
                    _tokenQueue.Enqueue($"\n[Color=(1.0,0.6,0.3)][Generation stopped.]{NormalTag}\n\n\n");
                }
                catch (Exception ex)
                {
                    _tokenQueue.Enqueue($"\n[Color=(1.0,0.4,0.4)][Error: {ex.Message}]{NormalTag}\n\n\n");
                }
                finally
                {
                    _generationFinished = true;
                }
            }, ct);
        }

        private static bool TryExtractGenImagePrompt(string fullResponse, out string prompt)
        {
            prompt = "";
            int genIdx = fullResponse.IndexOf("GenImage:", StringComparison.OrdinalIgnoreCase);
            if (genIdx < 0)
                return false;

            string rest = fullResponse.Substring(genIdx + "GenImage:".Length);

            // Collapse multiline LLM output into one diffusion prompt (spaces instead of newlines).
            var sb = new StringBuilder(rest.Length);
            bool pendingSpace = false;
            foreach (char ch in rest)
            {
                if (char.IsWhiteSpace(ch))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }
                sb.Append(ch);
            }

            prompt = sb.ToString().Trim().Trim('`', '"', '\'', '*');
            return prompt.Length > 0;
        }

        private async Task HandleImageGenerationAsync(string imagePrompt, CancellationToken ct)
        {
            // Single-line preview in the transcript (prompt itself may have been multiline).
            string preview = imagePrompt.Length > 120 ? imagePrompt.Substring(0, 117) + "..." : imagePrompt;
            _input.Placeholder = Loc.T("Generating image (0%)...");
            _tokenQueue.Enqueue($"\n[Color=(0.35,0.75,1.00)][Generating image: \"{preview}\"...]{NormalTag}\n");

            int lastReportedPct = -1;
            string imagePath = await AIImageGenService.Instance.GenerateImageAsync(
                imagePrompt,
                onProgress: (step, total, pct) =>
                {
                    if (pct != lastReportedPct && (pct % 5 == 0 || pct == 100 || step <= 1))
                    {
                        lastReportedPct = pct;
                        _input.Placeholder = $"Generating image: {pct}% ({step}/{total})...";
                        _tokenQueue.Enqueue($"[Color=(1.0,0.85,0.40)][Progress: {pct}% (step {step}/{total})]{NormalTag}\n");
                    }
                },
                statusReporter: null,
                ct);

            _tokenQueue.Enqueue($"\n[Image:{imagePath}]\n");
            _tokenQueue.Enqueue($"[Color=(0.55,0.90,0.55)][Image generated: {Path.GetFileName(imagePath)}]{NormalTag}");
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = GetContentOffset();
            float innerW = Math.Max(0f, Size.X - Pad * 2f);

            _input.Position = new Vector2(Pad, offset + Pad);
            _input.Size = new Vector2(innerW, InputHeight);

            float repliesY = offset + Pad + InputHeight + Pad;
            _replies.Position = new Vector2(Pad, repliesY);
            _replies.Size = new Vector2(innerW, Math.Max(0f, Size.Y - repliesY - Pad));

            // Drain streaming tokens received from the background thread
            bool hasNewTokens = false;
            while (_tokenQueue.TryDequeue(out var chunk))
            {
                _transcript.Append(chunk);
                hasNewTokens = true;
            }

            if (hasNewTokens)
            {
                _replies.FullText = _transcript.ToString();
                _replies.ScrollToEnd();
            }

            if (_generationFinished)
            {
                _generationFinished = false;
                _isGenerating = false;
                _input.Placeholder = Loc.T("Type a question or ask to generate an image...");
                _replies.ScrollToEnd();
            }

            if (_refocusPending)
            {
                _refocusPending = false;
                _input.ActivateFirst();
            }
        }
    }
}

