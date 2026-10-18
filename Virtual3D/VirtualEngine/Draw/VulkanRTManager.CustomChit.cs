using System;
using System.Collections.Generic;
using System.IO;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.Graphs;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRTManager
    {
        private DescriptorSetLayout _customMaterialDescriptorLayout;
        private readonly DescriptorSet[] _customMaterialDescriptorSets = new DescriptorSet[2];
        private int _customMaterialTextureBindingCount;
        private bool _customMaterialHasUniformBlock;
        private bool _rtPipelineUsesCustomMaterialSet;

        private static bool TryGetCustomChitSourcePath(string spvPath, out string rchitPath)
        {
            rchitPath = ResourceManager.GetPath(spvPath);
            if (rchitPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase))
                rchitPath = rchitPath[..^4];
            if (!File.Exists(rchitPath) && File.Exists(spvPath.Replace(".spv", "", StringComparison.OrdinalIgnoreCase)))
                rchitPath = spvPath.Replace(".spv", "", StringComparison.OrdinalIgnoreCase);
            return File.Exists(rchitPath);
        }

        private static int ParseDescriptorBinding(string line)
        {
            int bindingIdx = line.IndexOf("binding", StringComparison.Ordinal);
            if (bindingIdx < 0)
                return -1;
            int eqIdx = line.IndexOf('=', bindingIdx);
            if (eqIdx < 0)
                return -1;
            int start = eqIdx + 1;
            while (start < line.Length && char.IsWhiteSpace(line[start]))
                start++;
            int end = start;
            while (end < line.Length && char.IsDigit(line[end]))
                end++;
            return end > start && int.TryParse(line.AsSpan(start, end - start), out int binding) ? binding : -1;
        }

        private void ComputeCustomMaterialLayoutRequirements(out int textureBindingCount, out bool hasUniformBlock)
        {
            int maxTextureBinding = -1;
            hasUniformBlock = false;

            foreach (string spvPath in _customChitShaders)
            {
                if (!TryGetCustomChitSourcePath(spvPath, out string rchitPath))
                    continue;

                foreach (string rawLine in File.ReadAllLines(rchitPath))
                {
                    string line = rawLine.Trim();
                    if (!line.Contains("layout(set = 2", StringComparison.Ordinal)
                        && !line.Contains("layout(set = 3", StringComparison.Ordinal))
                        continue;

                    if (line.Contains("sampler2D", StringComparison.Ordinal))
                    {
                        int binding = ParseDescriptorBinding(line);
                        if (binding >= 0)
                            maxTextureBinding = Math.Max(maxTextureBinding, binding);
                    }

                    if (line.Contains("MaterialParams", StringComparison.Ordinal))
                        hasUniformBlock = true;
                }
            }

            textureBindingCount = maxTextureBinding >= 0 ? maxTextureBinding + 1 : 0;
            _customMaterialTextureBindingCount = textureBindingCount;
            _customMaterialHasUniformBlock = hasUniformBlock;
        }

        private void EnsureCustomMaterialDescriptorLayout(int textureBindingCount, bool hasUniformBlock)
        {
            int requiredBindings = textureBindingCount + (hasUniformBlock ? 1 : 0);
            if (_customMaterialDescriptorLayout.Handle != 0
                && _customMaterialTextureBindingCount == textureBindingCount
                && _customMaterialHasUniformBlock == hasUniformBlock)
                return;

            if (_customMaterialDescriptorLayout.Handle != 0)
            {
                _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _customMaterialDescriptorLayout, null);
                _customMaterialDescriptorLayout = default;
                _customMaterialDescriptorSets[0] = default;
                _customMaterialDescriptorSets[1] = default;
            }

            if (requiredBindings <= 0)
                return;

            var layoutBindings = new DescriptorSetLayoutBinding[requiredBindings];
            for (int i = 0; i < textureBindingCount; i++)
            {
                layoutBindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ClosestHitBitKhr
                };
            }

            if (hasUniformBlock)
            {
                layoutBindings[textureBindingCount] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)textureBindingCount,
                    DescriptorType = DescriptorType.UniformBuffer,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ClosestHitBitKhr
                };
            }

            fixed (DescriptorSetLayoutBinding* pBindings = layoutBindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)layoutBindings.Length,
                    PBindings = pBindings
                };
                var res = _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _customMaterialDescriptorLayout);
                if (res != Result.Success)
                    throw new Exception($"[VulkanRTManager] Failed to create custom RT material descriptor layout: {res}");
            }

            for (int i = 0; i < _customMaterialDescriptorSets.Length; i++)
            {
                if (_customMaterialDescriptorSets[i].Handle == 0)
                    _customMaterialDescriptorSets[i] = AllocateSet(_customMaterialDescriptorLayout);
            }
        }

        private void RebuildRtPipelineLayout(int textureBindingCount, bool hasUniformBlock)
        {
            bool needsCustomSet = textureBindingCount > 0 || hasUniformBlock;
            _rtPipelineUsesCustomMaterialSet = needsCustomSet;

            if (_pipelineLayout.Handle != 0)
            {
                _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _pipelineLayout, null);
                _pipelineLayout = default;
            }

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr,
                Offset = 0,
                Size = 256
            };

            if (needsCustomSet)
            {
                EnsureCustomMaterialDescriptorLayout(textureBindingCount, hasUniformBlock);
                var layouts = stackalloc DescriptorSetLayout[3]
                {
                    _rtDescriptorLayout,
                    _textureDescriptorLayout,
                    _customMaterialDescriptorLayout
                };
                var pipelineLayoutInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 3,
                    PSetLayouts = layouts,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _pipelineLayout);
            }
            else
            {
                var layouts = stackalloc DescriptorSetLayout[2] { _rtDescriptorLayout, _textureDescriptorLayout };
                var pipelineLayoutInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 2,
                    PSetLayouts = layouts,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _pipelineLayout);
            }
        }

        private void UpdateCustomRtMaterialDescriptors(ECSRegistry registry, int frameIdx)
        {
            if (!_rtPipelineUsesCustomMaterialSet || _customMaterialDescriptorLayout.Handle == 0)
                return;

            UserMaterial? activeMat = null;
            string? activeSpv = null;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                var renderable = registry.Renderables[i];
                if (renderable.RenderKind != RenderKind.Raytraced)
                    continue;

                var mat = renderable.RaytracedMaterial ?? renderable.Material;
                if (mat is not UserMaterial userMat || string.IsNullOrEmpty(userMat.VulkanChitSpvPath))
                    continue;

                string resolved = ResourceManager.GetPath(userMat.VulkanChitSpvPath);
                if (!_customChitShaders.Exists(p =>
                        string.Equals(p, userMat.VulkanChitSpvPath, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ResourceManager.GetPath(p), resolved, StringComparison.OrdinalIgnoreCase)))
                    continue;

                activeMat = userMat;
                activeSpv = userMat.VulkanChitSpvPath;
            }

            if (activeMat == null || activeSpv == null)
                return;

            if (!TryGetCustomChitSourcePath(activeSpv, out string rchitPath))
                return;

            var ds = _customMaterialDescriptorSets[frameIdx];
            if (ds.Handle == 0)
                return;

            var textureBindings = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (string rawLine in File.ReadAllLines(rchitPath))
            {
                string line = rawLine.Trim();
                if (!line.Contains("layout(set = 2", StringComparison.Ordinal)
                    && !line.Contains("layout(set = 3", StringComparison.Ordinal))
                    continue;
                if (!line.Contains("sampler2D", StringComparison.Ordinal))
                    continue;

                int binding = ParseDescriptorBinding(line);
                if (binding < 0)
                    continue;

                int nameStart = line.LastIndexOf(' ');
                if (nameStart < 0)
                    continue;
                string name = line[(nameStart + 1)..].Trim().TrimEnd(';');
                textureBindings[name] = (uint)binding;
            }

            if (textureBindings.Count == 0)
                return;

            var writes = stackalloc WriteDescriptorSet[textureBindings.Count];
            var imageInfos = stackalloc DescriptorImageInfo[textureBindings.Count];
            int writeCount = 0;
            int imgIdx = 0;

            foreach (var kvp in textureBindings)
            {
                Tex2D? tex = null;
                if (!activeMat.Textures.TryGetValue(kvp.Key, out tex))
                {
                    foreach (var tKvp in activeMat.Textures)
                    {
                        if (string.Equals(tKvp.Key, kvp.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            tex = tKvp.Value;
                            break;
                        }
                    }
                }

                int textureIndex = tex != null ? GetOrImportTexture(tex) : -1;
                if (textureIndex >= 0 && textureIndex < _vulkanTextures.Count)
                {
                    var res = _vulkanTextures[textureIndex];
                    imageInfos[imgIdx] = new DescriptorImageInfo
                    {
                        ImageLayout = res.PreferredLayout,
                        ImageView = res.ImageView,
                        Sampler = _sampler
                    };
                }
                else
                {
                    imageInfos[imgIdx] = new DescriptorImageInfo
                    {
                        ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
                        ImageView = _dummy2DView,
                        Sampler = _sampler
                    };
                }

                writes[writeCount++] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = ds,
                    DstBinding = kvp.Value,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &imageInfos[imgIdx]
                };
                imgIdx++;
            }

            if (writeCount > 0)
                _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)writeCount, writes, 0, null);
        }

        private void BindRtTraceDescriptorSets(CommandBuffer cmd, int frameIdx, bool scaledTrace = false)
        {
            var rtSet = _rtDescriptorSets[frameIdx];
            if (scaledTrace
                && _rtHalfTraceDescriptorSets[frameIdx].Handle != 0
                && _rtScaleLitView.Handle != 0)
                rtSet = _rtHalfTraceDescriptorSets[frameIdx];

            if (_rtPipelineUsesCustomMaterialSet && _customMaterialDescriptorSets[frameIdx].Handle != 0)
            {
                var dsArr = stackalloc DescriptorSet[3]
                {
                    rtSet,
                    _textureDescriptorSet,
                    _customMaterialDescriptorSets[frameIdx]
                };
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.RayTracingKhr, _pipelineLayout, 0, 3, dsArr, 0, null);
            }
            else
            {
                var dsArr = stackalloc DescriptorSet[2]
                {
                    rtSet,
                    _textureDescriptorSet
                };
                _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.RayTracingKhr, _pipelineLayout, 0, 2, dsArr, 0, null);
            }
        }
    }
}
