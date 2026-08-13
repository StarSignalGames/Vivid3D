using System;
using OpenTK.Graphics.OpenGL4;
using System.Runtime.InteropServices;

namespace Virtual3D.Draw
{
    public unsafe static class GLInterop
    {
        [DllImport("opengl32.dll", EntryPoint = "wglGetProcAddress", CharSet = CharSet.Ansi)]
        private static extern IntPtr wglGetProcAddress(string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private delegate void glCreateMemoryObjectsEXTDelegate(int n, uint* memoryObjects);
        private delegate void glImportMemoryWin32HandleEXTDelegate(uint memory, ulong size, uint handleType, IntPtr handle);
        private delegate void glTexStorageMem2DEXTDelegate(uint target, int levels, uint internalFormat, int width, int height, uint memory, ulong offset);
        private delegate void glMemoryObjectParameterivEXTDelegate(uint memory, uint pname, int* pParams);
        private delegate void glDeleteMemoryObjectsEXTDelegate(int n, uint* memoryObjects);
        private delegate void glGenSemaphoresEXTDelegate(int n, uint* semaphores);
        private delegate void glImportSemaphoreWin32HandleEXTDelegate(uint semaphore, uint handleType, IntPtr handle);
        private delegate void glWaitSemaphoreEXTDelegate(uint semaphore, uint numBufferBarriers, uint* buffers, uint numTextureBarriers, uint* textures, uint* layouts);
        private delegate void glSignalSemaphoreEXTDelegate(uint semaphore, uint numBufferBarriers, uint* buffers, uint numTextureBarriers, uint* textures, uint* layouts);
        private delegate void glDeleteSemaphoresEXTDelegate(int n, uint* semaphores);

        private static glCreateMemoryObjectsEXTDelegate? _glCreateMemoryObjectsEXT;
        private static glImportMemoryWin32HandleEXTDelegate? _glImportMemoryWin32HandleEXT;
        private static glTexStorageMem2DEXTDelegate? _glTexStorageMem2DEXT;
        private static glMemoryObjectParameterivEXTDelegate? _glMemoryObjectParameterivEXT;
        private static glDeleteMemoryObjectsEXTDelegate? _glDeleteMemoryObjectsEXT;
        private static glGenSemaphoresEXTDelegate? _glGenSemaphoresEXT;
        private static glImportSemaphoreWin32HandleEXTDelegate? _glImportSemaphoreWin32HandleEXT;
        private static glWaitSemaphoreEXTDelegate? _glWaitSemaphoreEXT;
        private static glSignalSemaphoreEXTDelegate? _glSignalSemaphoreEXT;
        private static glDeleteSemaphoresEXTDelegate? _glDeleteSemaphoresEXT;

        private static void LoadExtensions()
        {
            if (_glImportMemoryWin32HandleEXT != null) return;

            Console.WriteLine("Checking OpenGL Extensions for Memory Interop...");
            int numExtensions = GL.GetInteger(GetPName.NumExtensions);
            for (int i = 0; i < numExtensions; i++)
            {
                string ext = GL.GetString(StringNameIndexed.Extensions, i);
                if (ext.Contains("memory_object")) Console.WriteLine($"  Found extension: {ext}");
            }

            _glCreateMemoryObjectsEXT = LoadFunc<glCreateMemoryObjectsEXTDelegate>("glCreateMemoryObjectsEXT");
            _glImportMemoryWin32HandleEXT = LoadFunc<glImportMemoryWin32HandleEXTDelegate>("glImportMemoryWin32HandleEXT");
            _glTexStorageMem2DEXT = LoadFunc<glTexStorageMem2DEXTDelegate>("glTexStorageMem2DEXT");
            _glMemoryObjectParameterivEXT = LoadFunc<glMemoryObjectParameterivEXTDelegate>("glMemoryObjectParameterivEXT");
            _glDeleteMemoryObjectsEXT = LoadFunc<glDeleteMemoryObjectsEXTDelegate>("glDeleteMemoryObjectsEXT");
            _glGenSemaphoresEXT = LoadFunc<glGenSemaphoresEXTDelegate>("glGenSemaphoresEXT");
            _glImportSemaphoreWin32HandleEXT = LoadFunc<glImportSemaphoreWin32HandleEXTDelegate>("glImportSemaphoreWin32HandleEXT");
            _glWaitSemaphoreEXT = LoadFunc<glWaitSemaphoreEXTDelegate>("glWaitSemaphoreEXT");
            _glSignalSemaphoreEXT = LoadFunc<glSignalSemaphoreEXTDelegate>("glSignalSemaphoreEXT");
            _glDeleteSemaphoresEXT = LoadFunc<glDeleteSemaphoresEXTDelegate>("glDeleteSemaphoresEXT");
        }

        private static T? LoadFunc<T>(string name) where T : Delegate
        {
            var ptr = wglGetProcAddress(name);
            if (ptr == IntPtr.Zero)
            {
                Console.WriteLine($"  Warning: {name} not found");
                return null;
            }
            Console.WriteLine($"  Loaded: {name} @ 0x{ptr:X}");
            return Marshal.GetDelegateForFunctionPointer<T>(ptr);
        }

        private const uint GL_HANDLE_TYPE_OPAQUE_WIN32_EXT = 0x9587; // Memory & Semaphore
        private const uint GL_TEXTURE_2D = 0x0DE1;

        public static (int texture, uint memoryObject) CreateTextureFromVulkanMemory(IntPtr win32Handle, int width, int height, ulong size, PixelInternalFormat format)
        {
            LoadExtensions();
            while (GL.GetError() != ErrorCode.NoError) ;

            if (_glCreateMemoryObjectsEXT == null || _glImportMemoryWin32HandleEXT == null || 
                _glTexStorageMem2DEXT == null || _glMemoryObjectParameterivEXT == null)
            {
                throw new Exception("OpenGL Memory Interop extensions not supported.");
            }

            uint memoryObject = 0;
            unsafe { _glCreateMemoryObjectsEXT(1, &memoryObject); }
            CheckGLError("glCreateMemoryObjectsEXT");
            Console.WriteLine($"[GLInterop] Memory Object Created: {memoryObject}");

            Console.WriteLine($"[GLInterop] Importing NT Handle: {win32Handle}, Size: {size}");
            _glImportMemoryWin32HandleEXT(memoryObject, size, GL_HANDLE_TYPE_OPAQUE_WIN32_EXT, win32Handle);
            CheckGLError("glImportMemoryWin32HandleEXT");
            
            int tex = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, tex);
            Console.WriteLine($"[GLInterop] Texture Created: {tex}, Format: {format} (0x{(uint)format:X})");
            
            Console.WriteLine($"[GLInterop] Calling glTexStorageMem2DEXT: target=0x{GL_TEXTURE_2D:X}, levels=1, fmt=0x{(uint)format:X}, w={width}, h={height}, mem={memoryObject}, offset=0");
            _glTexStorageMem2DEXT(GL_TEXTURE_2D, 1, (uint)format, width, height, memoryObject, 0);
            CheckGLError("glTexStorageMem2DEXT");

            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

            // IMPORTANT: Flush and wait to ensure the driver has consumed the handle
            GL.Finish();
            // DO NOT close the handle. glImportMemoryWin32HandleEXT takes ownership of it and will close it when the memory object is deleted.

            GL.BindTexture(TextureTarget.Texture2D, 0);
            Console.WriteLine($"[GLInterop] Texture setup complete: handle={tex}");
            return (tex, memoryObject);
        }

        public static void DeleteMemoryObject(uint memObj)
        {
            if (_glDeleteMemoryObjectsEXT == null || memObj == 0) return;
            unsafe { _glDeleteMemoryObjectsEXT(1, &memObj); }
        }

        public static void DeleteSemaphore(uint sem)
        {
            if (_glDeleteSemaphoresEXT == null || sem == 0) return;
            unsafe { _glDeleteSemaphoresEXT(1, &sem); }
        }

        public static uint ImportSemaphore(IntPtr win32Handle)
        {
            LoadExtensions();
            if (_glGenSemaphoresEXT == null || _glImportSemaphoreWin32HandleEXT == null) throw new Exception("OpenGL Semaphore Interop not supported.");

            uint sem = 0;
            _glGenSemaphoresEXT(1, &sem);
            _glImportSemaphoreWin32HandleEXT(sem, GL_HANDLE_TYPE_OPAQUE_WIN32_EXT, win32Handle);
            CheckGLError("glImportSemaphoreWin32HandleEXT");
            
            // DO NOT close the handle. The GL driver takes ownership.
            return sem;
        }

        public static void WaitSemaphore(uint sem, int texture)
        {
            if (_glWaitSemaphoreEXT == null) return;
            uint tex = (uint)texture;
            uint layout = 0x9028; // GL_LAYOUT_GENERAL_EXT
            _glWaitSemaphoreEXT(sem, 0, null, 1, &tex, &layout);
        }

        public static void SignalSemaphore(uint sem, int texture)
        {
            if (_glSignalSemaphoreEXT == null) return;
            uint tex = (uint)texture;
            uint layout = 0x9028; // GL_LAYOUT_GENERAL_EXT
            _glSignalSemaphoreEXT(sem, 0, null, 1, &tex, &layout);
        }

        public static void SignalSemaphore(uint sem, int[] textures)
        {
            if (_glSignalSemaphoreEXT == null || sem == 0) return;
            
            // Note: Many drivers are extremely picky about layouts in glSignalSemaphoreEXT.
            // Since we handle layout transitions explicitly in Vulkan, we can signal 
            // the semaphore with 0 texture barriers to ensure API synchronization 
            // without triggering 'InvalidEnum' errors for specific texture formats.
            unsafe 
            {
                _glSignalSemaphoreEXT(sem, 0, null, 0, null, null);
            }
            CheckGLError("glSignalSemaphoreEXT");
        }

        private static void CheckGLError(string context)
        {
            var err = GL.GetError();
            if (err != ErrorCode.NoError)
            {
                Console.WriteLine($"[GLInterop] OpenGL Error in {context}: {err}");
            }
        }
    }
}
