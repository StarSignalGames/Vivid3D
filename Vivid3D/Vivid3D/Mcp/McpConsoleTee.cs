using System.Text;

namespace VirtualEditor.Mcp
{
    /// <summary>Console.Out wrapper that forwards everything unchanged and reports each completed line.</summary>
    internal sealed class McpConsoleTee : TextWriter
    {
        private readonly TextWriter _inner;
        private readonly Action<string> _onLine;
        private readonly StringBuilder _pending = new();
        private readonly object _gate = new();

        public McpConsoleTee(TextWriter inner, Action<string> onLine)
        {
            _inner = inner;
            _onLine = onLine;
        }

        public override Encoding Encoding => _inner.Encoding;

        public override void Write(char value)
        {
            _inner.Write(value);
            Feed(value.ToString());
        }

        public override void Write(string? value)
        {
            _inner.Write(value);
            if (value != null) Feed(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            _inner.Write(buffer, index, count);
            Feed(new string(buffer, index, count));
        }

        public override void WriteLine(string? value)
        {
            _inner.WriteLine(value);
            Feed((value ?? "") + "\n");
        }

        public override void WriteLine()
        {
            _inner.WriteLine();
            Feed("\n");
        }

        public override void Flush() => _inner.Flush();

        private void Feed(string text)
        {
            List<string>? lines = null;
            lock (_gate)
            {
                foreach (char c in text)
                {
                    if (c == '\n')
                    {
                        (lines ??= new()).Add(_pending.ToString());
                        _pending.Clear();
                    }
                    else if (c != '\r')
                    {
                        if (_pending.Length < 4000) _pending.Append(c);
                    }
                }
            }

            if (lines == null) return;
            foreach (string l in lines)
            {
                try { _onLine(l); } catch { /* never break console output */ }
            }
        }
    }
}
