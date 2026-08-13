using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Legacy render-graph wrapper. Rust compiler is no longer used; this type is a no-op stub
    /// kept so older call sites compile. Prefer managed pass ordering in the HAL backends.
    /// </summary>
    public class RenderGraph : IDisposable
    {
        private readonly List<GCHandle> _allocatedHandles = new();
        private readonly List<IntPtr> _allocatedPointers = new();

        public void Clear() => FreeAllocations();

        public void AddPass(uint passId, string name, uint[] reads, uint[] writes, bool isCompute)
        {
            _ = passId;
            _ = name;
            _ = reads;
            _ = writes;
            _ = isCompute;
        }

        public void Compile(out List<VirtualRustIO.CompiledPassNode> nodes, out List<VirtualRustIO.CompiledBarrier> barriers)
        {
            nodes = new List<VirtualRustIO.CompiledPassNode>();
            barriers = new List<VirtualRustIO.CompiledBarrier>();
        }

        private void FreeAllocations()
        {
            foreach (var handle in _allocatedHandles)
            {
                if (handle.IsAllocated)
                    handle.Free();
            }
            _allocatedHandles.Clear();

            foreach (var ptr in _allocatedPointers)
            {
                if (ptr != IntPtr.Zero)
                    Marshal.FreeHGlobal(ptr);
            }
            _allocatedPointers.Clear();
        }

        public void Dispose() => FreeAllocations();
    }
}
