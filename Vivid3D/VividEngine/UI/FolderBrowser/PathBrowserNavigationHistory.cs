using System;
using System.Collections.Generic;
using System.IO;

namespace VirtualEditor.UI
{
    /// <summary>Back/forward folder history for path browser dialogs.</summary>
    internal sealed class PathBrowserNavigationHistory
    {
        private readonly List<string> _entries = new();
        private int _index = -1;
        private bool _replaying;

        public bool CanGoBack => _index > 0;
        public bool CanGoForward => _index >= 0 && _index < _entries.Count - 1;

        public void Record(string path)
        {
            if (_replaying || string.IsNullOrWhiteSpace(path))
                return;

            string fullPath = Path.GetFullPath(path);

            if (_index >= 0
                && _index < _entries.Count
                && string.Equals(_entries[_index], fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_index < _entries.Count - 1)
                _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);

            _entries.Add(fullPath);
            _index = _entries.Count - 1;
        }

        public string? GoBack()
        {
            if (!CanGoBack)
                return null;

            _replaying = true;
            try
            {
                _index--;
                return _entries[_index];
            }
            finally
            {
                _replaying = false;
            }
        }

        public string? GoForward()
        {
            if (!CanGoForward)
                return null;

            _replaying = true;
            try
            {
                _index++;
                return _entries[_index];
            }
            finally
            {
                _replaying = false;
            }
        }
    }
}
