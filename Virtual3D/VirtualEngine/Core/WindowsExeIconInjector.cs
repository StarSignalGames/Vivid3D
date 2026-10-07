using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Virtual3D.Core
{
    /// <summary>
    /// Embeds a .ico into a Win32 PE executable (RT_ICON / RT_GROUP_ICON). Used for exported game launchers.
    /// </summary>
    internal static class WindowsExeIconInjector
    {
        private const int RT_ICON = 3;
        private const int RT_GROUP_ICON = 14;
        private const ushort LangEnUs = 0x409;

        public static bool TryApplyIcon(string exePath, string icoPath)
        {
            if (!OperatingSystem.IsWindows())
                return false;
            if (!File.Exists(exePath) || !File.Exists(icoPath))
                return false;

            try
            {
                if (!TryParseIco(icoPath, out List<byte[]> images, out List<(byte w, byte h, ushort planes, ushort bitCount)> meta))
                    return false;
                if (images.Count == 0)
                    return false;

                // File.Copy can leave EXEs ReadOnly; BeginUpdateResource needs a writable PE.
                try
                {
                    FileAttributes attrs = File.GetAttributes(exePath);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(exePath, attrs & ~FileAttributes.ReadOnly);
                }
                catch
                {
                    // Best-effort; BeginUpdateResource will report failure if still locked.
                }

                IntPtr handle = BeginUpdateResourceW(exePath, false);
                if (handle == IntPtr.Zero)
                {
                    Console.WriteLine($"[WindowsExeIconInjector] BeginUpdateResource failed: {Marshal.GetLastWin32Error()}");
                    return false;
                }

                bool ok = true;
                try
                {
                    for (int i = 0; i < images.Count; i++)
                    {
                        int iconId = i + 1;
                        if (!UpdateResource(handle, RT_ICON, iconId, LangEnUs, images[i]))
                        {
                            Console.WriteLine($"[WindowsExeIconInjector] UpdateResource RT_ICON #{iconId} failed: {Marshal.GetLastWin32Error()}");
                            ok = false;
                            break;
                        }
                    }

                    if (ok)
                    {
                        byte[] group = BuildIconGroup(meta, images);
                        if (!UpdateResource(handle, RT_GROUP_ICON, 1, LangEnUs, group))
                        {
                            Console.WriteLine($"[WindowsExeIconInjector] UpdateResource RT_GROUP_ICON failed: {Marshal.GetLastWin32Error()}");
                            ok = false;
                        }
                    }
                }
                finally
                {
                    if (!EndUpdateResource(handle, !ok))
                    {
                        Console.WriteLine($"[WindowsExeIconInjector] EndUpdateResource failed: {Marshal.GetLastWin32Error()}");
                        ok = false;
                    }
                }

                return ok;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WindowsExeIconInjector] {ex.Message}");
                return false;
            }
        }

        private static byte[] BuildIconGroup(
            List<(byte w, byte h, ushort planes, ushort bitCount)> meta,
            List<byte[]> images)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)meta.Count);
            for (int i = 0; i < meta.Count; i++)
            {
                var m = meta[i];
                w.Write(m.w);
                w.Write(m.h);
                w.Write((byte)0);
                w.Write((byte)0);
                w.Write(m.planes);
                w.Write(m.bitCount);
                w.Write((uint)images[i].Length);
                w.Write((ushort)(i + 1));
            }

            w.Flush();
            return ms.ToArray();
        }

        private static bool TryParseIco(
            string path,
            out List<byte[]> images,
            out List<(byte w, byte h, ushort planes, ushort bitCount)> meta)
        {
            images = new List<byte[]>();
            meta = new List<(byte, byte, ushort, ushort)>();
            byte[] file = File.ReadAllBytes(path);
            if (file.Length < 6)
                return false;

            int count = BitConverter.ToUInt16(file, 4);
            if (count <= 0 || file.Length < 6 + count * 16)
                return false;

            for (int i = 0; i < count; i++)
            {
                int entry = 6 + i * 16;
                byte width = file[entry];
                byte height = file[entry + 1];
                ushort planes = BitConverter.ToUInt16(file, entry + 4);
                ushort bitCount = BitConverter.ToUInt16(file, entry + 6);
                uint size = BitConverter.ToUInt32(file, entry + 8);
                uint offset = BitConverter.ToUInt32(file, entry + 12);
                if (offset + size > (uint)file.Length)
                    return false;

                byte[] image = new byte[size];
                Buffer.BlockCopy(file, (int)offset, image, 0, (int)size);
                images.Add(image);
                meta.Add((width, height, planes == 0 ? (ushort)1 : planes, bitCount == 0 ? (ushort)32 : bitCount));
            }

            return true;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr BeginUpdateResourceW(string pFileName, [MarshalAs(UnmanagedType.Bool)] bool bDeleteExistingResources);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateResource(
            IntPtr hUpdate,
            int lpType,
            int lpName,
            ushort wLanguage,
            byte[]? lpData,
            uint cbData);

        private static bool UpdateResource(IntPtr hUpdate, int lpType, int lpName, ushort wLanguage, byte[] data) =>
            UpdateResource(hUpdate, lpType, lpName, wLanguage, data, (uint)data.Length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EndUpdateResource(IntPtr hUpdate, [MarshalAs(UnmanagedType.Bool)] bool fDiscard);
    }
}
