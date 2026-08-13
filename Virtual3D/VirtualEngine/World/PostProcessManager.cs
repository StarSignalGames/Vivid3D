using System;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    public class PostProcessManager : IDisposable
    {
        private Dictionary<string, PostProcess> _effects = new Dictionary<string, PostProcess>();
        
        private RenderTarget2D? _captureTarget;
        private RenderTarget2D? _pingPongTarget;
        private int _width;
        private int _height;

        public RenderTarget2D? CaptureTarget => _captureTarget;

        public void Register(PostProcess effect)
        {
            _effects[effect.Name] = effect;
        }

        public PostProcess? Get(string name)
        {
            return _effects.TryGetValue(name, out var effect) ? effect : null;
        }

        public IEnumerable<PostProcess> GetAll()
        {
            return _effects.Values;
        }

        public void Resize(int width, int height)
        {
            if (_width == width && _height == height) return;
            
            _width = width;
            _height = height;

            _captureTarget?.Dispose();
            _pingPongTarget?.Dispose();

            if (width > 0 && height > 0)
            {
                _captureTarget = new RenderTarget2D(width, height);
                _pingPongTarget = new RenderTarget2D(width, height);
            }

            foreach (var effect in _effects.Values)
            {
                effect.Resize(width, height);
            }
        }

        public void ApplyAll(Draw2D renderer, RenderTarget2D source, RenderTarget2D? finalDestination = null, Action<Draw2D, string>? maskRequest = null)
        {
            if (_captureTarget == null || _pingPongTarget == null) return;

            var activeEffects = _effects.Values.Where(e => e.Enabled).ToList();
            
            if (activeEffects.Count == 0)
            {
                // No effects, just blit source to destination or screen
                if (finalDestination != null)
                {
                    renderer.DrawFBOToFBO(source, finalDestination, renderer.DefaultShader);
                }
                else
                {
                    renderer.Begin();
                    renderer.DrawFBOToScreen(source);
                    renderer.Flush(); // Flush blit immediately
                    renderer.End();
                }
                return;
            }

            RenderTarget2D currentSource = source;
            RenderTarget2D nextTarget = _pingPongTarget;

            for (int i = 0; i < activeEffects.Count; i++)
            {
                var effect = activeEffects[i];
                bool isLast = i == activeEffects.Count - 1;
                
                // If it's the last effect, draw to finalDestination (might be null for screen/current target)
                effect.Apply(renderer, currentSource, isLast ? finalDestination : nextTarget, maskRequest);

                if (!isLast)
                {
                    // Swap targets for next pass
                    currentSource = nextTarget;
                    nextTarget = (currentSource == _captureTarget) ? _pingPongTarget! : _captureTarget!;
                }
            }
        }

        public void Dispose()
        {
            _captureTarget?.Dispose();
            _pingPongTarget?.Dispose();
            foreach (var effect in _effects.Values)
            {
                effect.Dispose();
            }
            _effects.Clear();
        }
    }
}
