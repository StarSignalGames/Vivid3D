using System;
using System.Text;

namespace VirtualEditor.AI
{
    /// <summary>
    /// Filters out internal reasoning/thinking tokens (&lt;think&gt;...&lt;/think&gt;) and anti-prompt/stop sequences
    /// (e.g. "User:", "&lt;|im_start|&gt;", "&lt;|im_end|&gt;") from streaming LLM output.
    /// Accurately handles partial tags split across arbitrary token or chunk boundaries.
    /// </summary>
    public class ThinkingFilter
    {
        private const string OpenTag = "<think>";
        private const string CloseTag = "</think>";

        private static readonly string[] StopSequences = new[]
        {
            "<|im_start|>",
            "<|im_end|>",
            "<|endoftext|>",
            "\nUser:",
            "\nuser:",
            "User:",
            "user:",
            "\nAssistant:",
            "Assistant:"
        };

        private readonly Action<string> _target;
        private readonly StringBuilder _buffer = new();
        private bool _inThinkBlock;
        private bool _hasEmittedAny;

        /// <summary>
        /// Indicates if a terminal stop sequence or anti-prompt was encountered, signalling end of answer.
        /// </summary>
        public bool ShouldStop { get; private set; }

        public ThinkingFilter(Action<string> target)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));
        }

        /// <summary>
        /// Feeds a new token/chunk into the filter. Clean tokens are forwarded to the target action.
        /// </summary>
        public void Process(string chunk)
        {
            if (ShouldStop || string.IsNullOrEmpty(chunk))
                return;

            _buffer.Append(chunk);
            Drain();
        }

        /// <summary>
        /// Flushes any pending un-suppressed text at the end of generation.
        /// </summary>
        public void Finish()
        {
            if (!ShouldStop && !_inThinkBlock && _buffer.Length > 0)
            {
                string text = _buffer.ToString();

                // Discard if the trailing buffer was just an incomplete prefix of a stop sequence
                bool isStopPrefix = false;
                foreach (var stop in StopSequences)
                {
                    if (stop.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    {
                        isStopPrefix = true;
                        break;
                    }
                }

                if (!isStopPrefix)
                {
                    if (!_hasEmittedAny)
                        text = text.TrimStart();

                    text = text.TrimEnd();

                    if (text.Length > 0)
                    {
                        _target(text);
                        _hasEmittedAny = true;
                    }
                }
            }
            _buffer.Clear();
            _inThinkBlock = false;
        }

        private void Drain()
        {
            while (!ShouldStop && _buffer.Length > 0)
            {
                if (_inThinkBlock)
                {
                    string current = _buffer.ToString();
                    int closeIdx = current.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
                    if (closeIdx >= 0)
                    {
                        // Found closing tag; discard everything up through </think>
                        int afterTag = closeIdx + CloseTag.Length;
                        _buffer.Remove(0, afterTag);
                        _inThinkBlock = false;

                        // Strip leading whitespace/newlines immediately following </think>
                        while (_buffer.Length > 0 && char.IsWhiteSpace(_buffer[0]))
                        {
                            _buffer.Remove(0, 1);
                        }
                    }
                    else
                    {
                        // Check if buffer ends with a potential prefix of CloseTag (e.g. "</t")
                        int matchLen = GetMatchingPrefixLength(current, CloseTag);
                        if (matchLen > 0)
                        {
                            // Retain candidate prefix, discard preceding thinking text
                            int discardLen = _buffer.Length - matchLen;
                            if (discardLen > 0)
                            {
                                _buffer.Remove(0, discardLen);
                            }
                        }
                        else
                        {
                            // No part matches CloseTag, discard all internal thinking text
                            _buffer.Clear();
                        }
                        break;
                    }
                }
                else
                {
                    string current = _buffer.ToString();

                    // Check for <think> tag
                    int openIdx = current.IndexOf(OpenTag, StringComparison.OrdinalIgnoreCase);
                    if (openIdx >= 0)
                    {
                        // Emit text preceding <think>
                        if (openIdx > 0)
                        {
                            string before = current.Substring(0, openIdx);
                            if (!_hasEmittedAny)
                                before = before.TrimStart();

                            if (!string.IsNullOrEmpty(before))
                            {
                                _target(before);
                                _hasEmittedAny = true;
                            }
                        }

                        int afterTag = openIdx + OpenTag.Length;
                        _buffer.Remove(0, afterTag);
                        _inThinkBlock = true;
                        continue;
                    }

                    // Check for stop sequence
                    int earliestStopIdx = -1;
                    int stopLen = 0;
                    foreach (var stop in StopSequences)
                    {
                        int idx = current.IndexOf(stop, StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0 && (earliestStopIdx == -1 || idx < earliestStopIdx))
                        {
                            earliestStopIdx = idx;
                            stopLen = stop.Length;
                        }
                    }

                    if (earliestStopIdx >= 0)
                    {
                        if (earliestStopIdx > 0)
                        {
                            string before = current.Substring(0, earliestStopIdx);
                            if (!_hasEmittedAny)
                                before = before.TrimStart();
                            before = before.TrimEnd();

                            if (!string.IsNullOrEmpty(before))
                            {
                                _target(before);
                                _hasEmittedAny = true;
                            }
                        }
                        _buffer.Clear();
                        ShouldStop = true;
                        break;
                    }

                    // Check for candidate prefix of OpenTag or any StopSequence at end of buffer
                    int maxPrefixLen = GetMatchingPrefixLength(current, OpenTag);
                    foreach (var stop in StopSequences)
                    {
                        int pLen = GetMatchingPrefixLength(current, stop);
                        if (pLen > maxPrefixLen)
                            maxPrefixLen = pLen;
                    }

                    if (maxPrefixLen > 0)
                    {
                        int emitLen = _buffer.Length - maxPrefixLen;
                        if (emitLen > 0)
                        {
                            string text = current.Substring(0, emitLen);
                            if (!_hasEmittedAny)
                                text = text.TrimStart();

                            if (!string.IsNullOrEmpty(text))
                            {
                                _target(text);
                                _hasEmittedAny = true;
                            }
                            _buffer.Remove(0, emitLen);
                        }
                        break; // Wait for more tokens to resolve potential tag/stop prefix
                    }
                    else
                    {
                        string text = current;
                        if (!_hasEmittedAny)
                            text = text.TrimStart();

                        if (!string.IsNullOrEmpty(text))
                        {
                            _target(text);
                            _hasEmittedAny = true;
                        }
                        _buffer.Clear();
                        break;
                    }
                }
            }
        }

        private static int GetMatchingPrefixLength(string text, string tag)
        {
            int maxCheck = Math.Min(text.Length, tag.Length - 1);
            for (int len = maxCheck; len >= 1; len--)
            {
                string suffix = text.Substring(text.Length - len);
                if (tag.StartsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return len;
                }
            }
            return 0;
        }
    }
}
