using System;

namespace Virtual3D.Audio
{
    public abstract class SoftwareAudioFilter
    {
        public bool IsEnabled { get; set; } = true;

        /// <summary>
        /// Process floating point PCM data (interleaved).
        /// Returns true if the filter is still producing sound (tail is active).
        /// </summary>
        public abstract bool Process(Span<float> pcmData, int channels, int sampleRate);

        /// <summary>
        /// Tells the filter the source has stopped sending real data, so it should only synthesize its tail.
        /// </summary>
        public bool SourceStopped { get; set; } = false;

        public virtual void Reset() { SourceStopped = false; }
    }

    public class EchoDSP : SoftwareAudioFilter
    {
        public float Delay { get; set; } = 0.4f;
        public float Feedback { get; set; } = 0.7f;

        private float[] _delayBuffer = new float[0];
        private int _delayIndex = 0;
        private int _lastSampleRate = 0;
        private int _lastChannels = 0;
        private float _currentDelay = 0;

        public override bool Process(Span<float> pcmData, int channels, int sampleRate)
        {
            if (!IsEnabled) return false;

            // Re-allocate ring buffer if format or delay changes
            if (_delayBuffer.Length == 0 || _lastSampleRate != sampleRate || _lastChannels != channels || Math.Abs(_currentDelay - Delay) > 0.001f)
            {
                int delaySamples = (int)(Delay * sampleRate) * channels;
                if (delaySamples < 1) delaySamples = 1;
                _delayBuffer = new float[delaySamples];
                _delayIndex = 0;
                _lastSampleRate = sampleRate;
                _lastChannels = channels;
                _currentDelay = Delay;
            }

            bool hasTail = false;

            for (int i = 0; i < pcmData.Length; i += channels)
            {
                for (int c = 0; c < channels; c++)
                {
                    float incoming = SourceStopped ? 0f : pcmData[i + c];

                    // Read from delay line
                    float delayed = _delayBuffer[_delayIndex];

                    // Mix dry and wet
                    float output = incoming + delayed * Feedback;

                    // Write back to delay line
                    _delayBuffer[_delayIndex] = output;

                    if (Math.Abs(output) > 0.001f) hasTail = true;

                    // Write to output
                    pcmData[i + c] = output;

                    _delayIndex++;
                    if (_delayIndex >= _delayBuffer.Length) _delayIndex = 0;
                }
            }

            return !SourceStopped || hasTail; // Keep ticking if we haven't stopped OR tail is active
        }

        public override void Reset()
        {
            base.Reset();
            if (_delayBuffer.Length > 0)
                Array.Clear(_delayBuffer, 0, _delayBuffer.Length);
            _delayIndex = 0;
        }
    }
}
