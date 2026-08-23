using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.Core
{
    public class MeshBVH
    {
        [StructLayout(LayoutKind.Explicit, Size = 32)]
        public struct GPUBVHNode
        {
            [FieldOffset(0)] public Vector4 Min; // w = LeftChild or TriStart
            [FieldOffset(16)] public Vector4 Max; // w = TriCount (if >0) or -RightChild (if <0)
        }

        public class Node
        {
            public BoundingBox Bounds;
            public Node? Left;
            public Node? Right;
            public int TriangleStart;
            public int TriangleCount;

            public bool IsLeaf => TriangleCount > 0;
        }

        public Node? Root { get; private set; }
        private int[] _triIndices; // Array of triangle start-indices (i.e. i where Indices[i], [i+1], [i+2] form tri)
        private Vertex[] _vertices;
        private uint[] _indices;

        public MeshBVH(Vertex[] vertices, uint[] indices, bool hierarchical = true)
        {
            _vertices = vertices;
            _indices = indices;
            
            int triCount = indices.Length / 3;
            _triIndices = new int[triCount];
            for (int i = 0; i < triCount; i++) _triIndices[i] = i * 3;

            if (triCount > 0)
            {
                if (hierarchical)
                {
                    Root = BuildRecursive(0, triCount);
                }
                else
                {
                    // Create a single leaf node for brute force
                    Root = new Node();
                    BoundingBox bounds = GetTriBounds(_triIndices[0]);
                    for (int i = 1; i < triCount; i++) bounds.Merge(GetTriBounds(_triIndices[i]));
                    Root.Bounds = bounds;
                    Root.TriangleStart = 0;
                    Root.TriangleCount = triCount;
                }
            }
        }

        private Node BuildRecursive(int start, int count)
        {
            Node node = new Node();

            // Calculate Bounds
            BoundingBox bounds = GetTriBounds(_triIndices[start]);
            for (int i = 1; i < count; i++)
            {
                bounds.Merge(GetTriBounds(_triIndices[start + i]));
            }
            node.Bounds = bounds;

            if (count <= 32) // Leaf threshold
            {
                node.TriangleStart = start;
                node.TriangleCount = count;
                return node;
            }

            // Split
            Vector3 size = bounds.Max - bounds.Min;
            int axis = 0;
            if (size.Y > size.X) axis = 1;
            if (size.Z > (axis == 0 ? size.X : size.Y)) axis = 2;

            // Sort partition of _triIndices
            Array.Sort(_triIndices, start, count, new TriSorter(_vertices, _indices, axis));

            int mid = count / 2;
            node.Left = BuildRecursive(start, mid);
            node.Right = BuildRecursive(start + mid, count - mid);

            return node;
        }

        private BoundingBox GetTriBounds(int triStart)
        {
            Vector3 v0 = _vertices[_indices[triStart]].Position;
            Vector3 v1 = _vertices[_indices[triStart + 1]].Position;
            Vector3 v2 = _vertices[_indices[triStart + 2]].Position;

            Vector3 min = Vector3.ComponentMin(v0, Vector3.ComponentMin(v1, v2));
            Vector3 max = Vector3.ComponentMax(v0, Vector3.ComponentMax(v1, v2));
            return new BoundingBox(min, max);
        }

        private class TriSorter : IComparer<int>
        {
            private readonly Vertex[] _verts;
            private readonly uint[] _inds;
            private readonly int _axis;

            public TriSorter(Vertex[] verts, uint[] inds, int axis)
            {
                _verts = verts;
                _inds = inds;
                _axis = axis;
            }

            public int Compare(int a, int b)
            {
                float ca = (_verts[_inds[a]].Position[_axis] + _verts[_inds[a + 1]].Position[_axis] + _verts[_inds[a + 2]].Position[_axis]) / 3f;
                float cb = (_verts[_inds[b]].Position[_axis] + _verts[_inds[b + 1]].Position[_axis] + _verts[_inds[b + 2]].Position[_axis]) / 3f;
                return ca.CompareTo(cb);
            }
        }

        public bool RayCast(Vector3 start, Vector3 dir, float maxDist, out float tMin)
            => RayCast(start, dir, maxDist, out tMin, out _);

        /// <summary>
        /// <paramref name="triangleBaseIndex"/> is the index-buffer offset of the closest hit
        /// triangle, so callers can rebuild its winding (and therefore which face was hit).
        /// </summary>
        public bool RayCast(Vector3 start, Vector3 dir, float maxDist, out float tMin, out int triangleBaseIndex)
        {
            tMin = float.MaxValue;
            triangleBaseIndex = -1;
            if (Root == null) return false;
            return RayCastRecursive(Root, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
        }

        private bool RayCastRecursive(Node node, Vector3 start, Vector3 dir, float maxDist, ref float tMin, ref int triangleBaseIndex)
        {
            if (!GameMaths.RayAABBIntersect(start, dir, node.Bounds, out float tNode)) return false;
            if (tNode >= tMin || tNode > maxDist) return false;

            bool hit = false;
            if (node.IsLeaf)
            {
                for (int i = 0; i < node.TriangleCount; i++)
                {
                    int triIdx = _triIndices[node.TriangleStart + i];
                    Vector3 v0 = _vertices[_indices[triIdx]].Position;
                    Vector3 v1 = _vertices[_indices[triIdx + 1]].Position;
                    Vector3 v2 = _vertices[_indices[triIdx + 2]].Position;

                    if (GameMaths.RayTriangleIntersect(start, dir, v0, v1, v2, out float tTri))
                    {
                        if (tTri < tMin)
                        {
                            tMin = tTri;
                            triangleBaseIndex = triIdx;
                            hit = true;
                        }
                    }
                }
            }
            else
            {
                // Order children by distance
                float tL = float.MaxValue, tR = float.MaxValue;
                bool hitL = node.Left != null && GameMaths.RayAABBIntersect(start, dir, node.Left.Bounds, out tL);
                bool hitR = node.Right != null && GameMaths.RayAABBIntersect(start, dir, node.Right.Bounds, out tR);

                if (hitL && hitR)
                {
                    if (tL < tR)
                    {
                        hit |= RayCastRecursive(node.Left!, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
                        hit |= RayCastRecursive(node.Right!, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
                    }
                    else
                    {
                        hit |= RayCastRecursive(node.Right!, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
                        hit |= RayCastRecursive(node.Left!, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
                    }
                }
                else if (hitL) hit |= RayCastRecursive(node.Left!, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
                else if (hitR) hit |= RayCastRecursive(node.Right!, start, dir, maxDist, ref tMin, ref triangleBaseIndex);
            }

            return hit;
        }

        public int GetNodeCount() => CountNodes(Root);
        private int CountNodes(Node? node) => node == null ? 0 : 1 + CountNodes(node.Left) + CountNodes(node.Right);

        public int GetLeafCount() => CountLeaves(Root);
        private int CountLeaves(Node? node) => node == null ? 0 : (node.IsLeaf ? 1 : CountLeaves(node.Left) + CountLeaves(node.Right));

        public int[] GetTriIndices() => _triIndices;

        public GPUBVHNode[] Flatten()
        {
            int count = GetNodeCount();
            GPUBVHNode[] flatNodes = new GPUBVHNode[count];
            int nodeIdx = 0;
            FlattenRecursive(Root, flatNodes, ref nodeIdx);
            return flatNodes;
        }

        private int FlattenRecursive(Node? node, GPUBVHNode[] flatNodes, ref int nodeIdx)
        {
            if (node == null) return -1;

            int currentIdx = nodeIdx++;
            GPUBVHNode flatNode = new GPUBVHNode();
            flatNode.Min = new Vector4(node.Bounds.Min, 0); // w will be filled later
            flatNode.Max = new Vector4(node.Bounds.Max, node.TriangleCount);

            if (node.IsLeaf)
            {
                flatNode.Min.W = node.TriangleStart;
                flatNodes[currentIdx] = flatNode;
            }
            else
            {
                int leftIdx = FlattenRecursive(node.Left, flatNodes, ref nodeIdx);
                int rightIdx = FlattenRecursive(node.Right, flatNodes, ref nodeIdx);
                
                flatNode.Min.W = leftIdx;
                flatNode.Max.W = -rightIdx; // Negative means it's an internal node, value is -RightChildIndex
                
                flatNodes[currentIdx] = flatNode;
            }
            
            return currentIdx;
        }
    }
}
