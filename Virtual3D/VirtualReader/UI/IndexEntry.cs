using System.Collections.Generic;

namespace VirtualReader.UI
{
    public sealed class IndexEntry
    {
        public string Title { get; set; } = "";
        public string? PageId { get; set; }
        public string? BlockId { get; set; }
        public bool IsExpanded { get; set; } = true;
        public List<IndexEntry> Children { get; } = new();
    }
}
