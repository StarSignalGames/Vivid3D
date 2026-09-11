using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LLama;
using LLama.Common;
using LLama.Sampling;
using LLama.Transformers;

namespace VirtualEditor.AI
{
    /// <summary>
    /// Service managing local LLM lifecycle (LLamaSharp) and background streaming inference.
    /// Uses Qwen3-8B-Q4_K_M.gguf with Vulkan GPU offloading and CPU fallback.
    /// </summary>
    public sealed class AIChatService : IDisposable
    {
        private static readonly Lazy<AIChatService> _instance = new(() => new AIChatService());
        public static AIChatService Instance => _instance.Value;

        public const string DefaultModelPath = @"C:\GameProjects\Virtual3D\Models\LLM\Qwen3-8B-Q4_K_M.gguf";

        private readonly SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _inferenceLock = new(1, 1);

        private LLamaWeights? _weights;
        private LLamaContext? _context;
        private InteractiveExecutor? _executor;
        private ChatSession? _session;
        private ChatHistory? _history;

        private bool _isInitialized;
        private bool _isLoading;
        private bool _isGenerating;

        public bool IsInitialized => _isInitialized;
        public bool IsLoading => _isLoading;
        public bool IsGenerating => _isGenerating;

        public string ModelPath { get; set; } = DefaultModelPath;

        /// <summary>
        /// When true, internal thinking/reasoning blocks (<think>...</think>) are filtered out from the response.
        /// </summary>
        public bool HideThinking { get; set; } = true;

        public const string DefaultModelBasePath = @"C:\GameProjects\Virtual3D\Virtual3D\ModelBase.txt";

        public AIChatService()
        {
        }

        /// <summary>
        /// Resolves the model path, checking the default absolute path first and relative fallback next.
        /// </summary>
        public string ResolveModelPath()
        {
            if (File.Exists(ModelPath))
                return ModelPath;

            string relative = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Models", "LLM", Path.GetFileName(ModelPath));
            if (File.Exists(relative))
                return relative;

            string appRelative = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Models", "LLM", Path.GetFileName(ModelPath));
            if (File.Exists(appRelative))
                return Path.GetFullPath(appRelative);

            return ModelPath;
        }

        /// <summary>
        /// Resolves ModelBase.txt knowledge base file.
        /// </summary>
        public static string ResolveModelBasePath()
        {
            if (File.Exists(DefaultModelBasePath))
                return DefaultModelBasePath;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string local = Path.Combine(baseDir, "ModelBase.txt");
            if (File.Exists(local))
                return local;

            string dev = Path.Combine(baseDir, "..", "..", "..", "ModelBase.txt");
            if (File.Exists(dev))
                return Path.GetFullPath(dev);

            return DefaultModelBasePath;
        }

        /// <summary>
        /// Loads the high-level Virtual3D knowledge base from ModelBase.txt.
        /// </summary>
        public static string LoadModelBaseText()
        {
            try
            {
                string path = ResolveModelBasePath();
                if (File.Exists(path))
                {
                    return File.ReadAllText(path).Trim();
                }
            }
            catch { }
            return "";
        }

        private static string BuildSystemPrompt()
        {
            string knowledge = LoadModelBaseText();
            string prompt =
                "You are an intelligent AI assistant built into Virtual3D S3DEditor by Star Signal Games. " +
                "Assist the user with game development, 3D engine questions, shaders, logic graphs, " +
                "physics, and C# scripting. Keep answers direct, accurate, and concise without internal thinking tags.\n" +
                "IMAGE GENERATION: When the user asks to generate, create, draw, paint, or render an image or texture, " +
                "your response MUST start with the exact directive 'GenImage:<Detailed Description>' (e.g. 'GenImage:A futuristic cyberpunk city at night with neon reflections, 8k resolution, highly detailed').";

            if (!string.IsNullOrWhiteSpace(knowledge))
            {
                prompt += "\n\n=== ENGINE KNOWLEDGE BASE (ModelBase.txt) ===\n" + knowledge;
            }

            return prompt;
        }

        /// <summary>
        /// Ensures model weights and context are loaded asynchronously.
        /// </summary>
        public async Task EnsureModelLoadedAsync(Action<string>? statusReporter = null, CancellationToken cancellationToken = default)
        {
            if (_isInitialized && _session != null)
                return;

            await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_isInitialized && _session != null)
                    return;

                _isLoading = true;
                string resolvedPath = ResolveModelPath();

                if (!File.Exists(resolvedPath))
                {
                    throw new FileNotFoundException(
                        $"Model file not found at '{resolvedPath}'. Please verify that the model exists.",
                        resolvedPath);
                }

                statusReporter?.Invoke($"[Loading model: {Path.GetFileName(resolvedPath)}...]\n");

                await Task.Run(() =>
                {
                    var parameters = new ModelParams(resolvedPath)
                    {
                        ContextSize = 2048,
                        GpuLayerCount = 33 // Offload up to 33 layers to Vulkan GPU; auto-fallback to CPU
                    };

                    _weights = LLamaWeights.LoadFromFile(parameters);
                    _context = _weights.CreateContext(parameters);
                    _executor = new InteractiveExecutor(_context);

                    _history = new ChatHistory();
                    _history.AddMessage(AuthorRole.System, BuildSystemPrompt());

                    _session = new ChatSession(_executor, _history);

                    try
                    {
                        _session.WithHistoryTransform(new PromptTemplateTransformer(_weights));
                    }
                    catch
                    {
                        // Fall back to default history transform if template is not supported
                    }

                    _isInitialized = true;
                }, cancellationToken).ConfigureAwait(false);

                statusReporter?.Invoke("[Model loaded and ready.]\n\n");
            }
            finally
            {
                _isLoading = false;
                _initLock.Release();
            }
        }

        /// <summary>
        /// Frees LLM weights/context (GPU VRAM) without disposing the singleton service.
        /// </summary>
        public async Task UnloadAsync(Action<string>? statusReporter = null, CancellationToken cancellationToken = default)
        {
            await _inferenceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!_isInitialized && _weights == null && _context == null)
                        return;

                    statusReporter?.Invoke("[Unloading LLM from GPU...]\n");
                    try { _context?.Dispose(); } catch { }
                    try { _weights?.Dispose(); } catch { }
                    _context = null;
                    _weights = null;
                    _session = null;
                    _executor = null;
                    _history = null;
                    _isInitialized = false;
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    statusReporter?.Invoke("[LLM unloaded.]\n");
                }
                finally
                {
                    _initLock.Release();
                }
            }
            finally
            {
                _inferenceLock.Release();
            }
        }

        /// <summary>
        /// Sends a question to the model and streams tokens via the onToken callback.
        /// Runs on a background thread.
        /// </summary>
        public async Task AskQuestionAsync(string question, Action<string> onToken, CancellationToken cancellationToken = default)
        {
            await _inferenceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _isGenerating = true;

                if (!_isInitialized || _session == null)
                {
                    await EnsureModelLoadedAsync(onToken, cancellationToken).ConfigureAwait(false);
                }

                if (_session == null)
                    throw new InvalidOperationException("Chat session failed to initialize.");

                var inferenceParams = new InferenceParams
                {
                    MaxTokens = 2048,
                    AntiPrompts = new[] { "User:", "\nUser:", "\nuser:", "user:", "<|im_end|>", "<|im_start|>", "<|endoftext|>" },
                    SamplingPipeline = new DefaultSamplingPipeline
                    {
                        Temperature = 0.7f
                    }
                };

                var userMessage = new ChatHistory.Message(AuthorRole.User, question);
                var filter = new ThinkingFilter(onToken);

                await foreach (var token in _session.ChatAsync(userMessage, inferenceParams, cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (filter.ShouldStop)
                    {
                        break;
                    }

                    if (!string.IsNullOrEmpty(token))
                    {
                        filter.Process(token);
                        if (filter.ShouldStop)
                        {
                            break;
                        }
                    }
                }

                filter.Finish();
            }
            finally
            {
                _isGenerating = false;
                _inferenceLock.Release();
            }
        }

        /// <summary>
        /// Resets the conversation history while keeping weights and context in memory.
        /// </summary>
        public async Task ResetConversationAsync()
        {
            await _inferenceLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_weights != null && _executor != null)
                {
                    _history = new ChatHistory();
                    _history.AddMessage(AuthorRole.System, BuildSystemPrompt());

                    _session = new ChatSession(_executor, _history);
                    try
                    {
                        _session.WithHistoryTransform(new PromptTemplateTransformer(_weights));
                    }
                    catch { }
                }
            }
            finally
            {
                _inferenceLock.Release();
            }
        }

        public void Dispose()
        {
            try
            {
                _context?.Dispose();
                _weights?.Dispose();
            }
            catch { }
            finally
            {
                _context = null;
                _weights = null;
                _session = null;
                _executor = null;
                _history = null;
                _isInitialized = false;
                // Do not dispose locks — singleton may be reused after Unload/Dispose patterns.
            }
        }
    }
}
