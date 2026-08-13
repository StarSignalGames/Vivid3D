using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System;
using System.IO;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public class Shader : IDisposable
    {
        public int Handle { get; private set; }
        public string? Name { get; private set; }
        public string? VertexPath { get; private set; }
        public string? FragmentPath { get; private set; }
        private readonly System.Collections.Generic.Dictionary<string, int> _uniformLocations = new System.Collections.Generic.Dictionary<string, int>();

        public Shader(string vertexPath, string fragmentPath) : this(vertexPath, fragmentPath, null) { }

        public Shader(string computePath)
        {
            Name = Path.GetFileNameWithoutExtension(computePath);
            if (Renderer.IsVulkan) return;

            string? source = ResourceManager.LoadVFileText(computePath);
            if (source == null && File.Exists(computePath))
                source = File.ReadAllText(computePath);

            if (Renderer.IsVulkan) return;
            int computeShader = GL.CreateShader(ShaderType.ComputeShader);
            GL.ShaderSource(computeShader, source);
            GL.CompileShader(computeShader);
            CheckShaderCompileStatus(computeShader);

            Handle = GL.CreateProgram();
            GL.AttachShader(Handle, computeShader);
            GL.LinkProgram(Handle);
            CheckProgramLinkStatus(Handle);

            GL.DetachShader(Handle, computeShader);
            GL.DeleteShader(computeShader);
        }

        public Shader(string vertexPath, string fragmentPath, string? geometryPath)
        {
            VertexPath = vertexPath;
            FragmentPath = fragmentPath;
            Name = Path.GetFileNameWithoutExtension(fragmentPath);

            if (Renderer.IsVulkan) return;

            // Try VFS/Project first (ResourceManager handles normalized paths and disk priority)
            string? vertexShaderSource = ResourceManager.LoadVFileText(vertexPath);
            string? fragmentShaderSource = ResourceManager.LoadVFileText(fragmentPath);
            string? geometryShaderSource = null;

            if (geometryPath != null)
            {
                geometryShaderSource = ResourceManager.LoadVFileText(geometryPath);
                if (geometryShaderSource == null && File.Exists(geometryPath))
                    geometryShaderSource = File.ReadAllText(geometryPath);
            }

            // If not found in project context, check for absolute or bin-relative path
            if (vertexShaderSource == null && File.Exists(vertexPath))
                vertexShaderSource = File.ReadAllText(vertexPath);

            if (fragmentShaderSource == null && File.Exists(fragmentPath))
                fragmentShaderSource = File.ReadAllText(fragmentPath);

            if (vertexShaderSource == null || fragmentShaderSource == null)
            {
                throw new Exception($"Error loading shader sources: {vertexPath}, {fragmentPath}. (Project Root: '{ProjectInfo.CurrentProjectPath}')");
            }
                
            Init(vertexShaderSource, fragmentShaderSource, geometryShaderSource);
        }

        public Shader(string vertexSource, string fragmentSource, string name, bool isRawSource)
        {
            Name = name;
            Init(vertexSource, fragmentSource);
        }

        private void Init(string vertexShaderSource, string fragmentShaderSource, string? geometryShaderSource = null)
        {   
            if (Renderer.IsVulkan) return;
            int vertexShader = GL.CreateShader(ShaderType.VertexShader);
            GL.ShaderSource(vertexShader, vertexShaderSource);
            GL.CompileShader(vertexShader);
            CheckShaderCompileStatus(vertexShader);

            int geometryShader = 0;
            if (geometryShaderSource != null)
            {
                geometryShader = GL.CreateShader(ShaderType.GeometryShader);
                GL.ShaderSource(geometryShader, geometryShaderSource);
                GL.CompileShader(geometryShader);
                CheckShaderCompileStatus(geometryShader);
            }

            int fragmentShader = GL.CreateShader(ShaderType.FragmentShader);
            GL.ShaderSource(fragmentShader, fragmentShaderSource);
            GL.CompileShader(fragmentShader);
            CheckShaderCompileStatus(fragmentShader);

            Handle = GL.CreateProgram();
            GL.AttachShader(Handle, vertexShader);
            if (geometryShader != 0) GL.AttachShader(Handle, geometryShader);
            GL.AttachShader(Handle, fragmentShader);
            GL.LinkProgram(Handle);
            CheckProgramLinkStatus(Handle);

            GL.DetachShader(Handle, vertexShader);
            if (geometryShader != 0) GL.DetachShader(Handle, geometryShader);
            GL.DetachShader(Handle, fragmentShader);
            
            GL.DeleteShader(vertexShader);
            if (geometryShader != 0) GL.DeleteShader(geometryShader);
            GL.DeleteShader(fragmentShader);
        }

        public void Use()
        {
            GL.UseProgram(Handle);
        }

        public int GetUniformLocation(string name)
        {
            if (_uniformLocations.TryGetValue(name, out int location))
            {
                return location;
            }
            location = GL.GetUniformLocation(Handle, name);
            _uniformLocations[name] = location;
            return location;
        }

        public void SetInt(string name, int value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform1(Handle, location, value);
        }

        public void SetUInt(string name, uint value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.Uniform1(location, value);
        }

        public void SetBool(string name, bool value)
        {
            SetInt(name, value ? 1 : 0);
        }

        public void SetFloat(string name, float value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform1(Handle, location, value);
        }

        public void SetVector2(string name, Vector2 value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform2(Handle, location, value);
        }

        public void SetVector2i(string name, Vector2i value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform2(Handle, location, value.X, value.Y);
        }

        public void SetVector3i(string name, Vector3i value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform3(Handle, location, value.X, value.Y, value.Z);
        }

        public void SetVector3(string name, Vector3 value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform3(Handle, location, value);
        }

        public void SetVector4(string name, Vector4 value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniform4(Handle, location, value);
        }

        public void SetMatrix4(string name, Matrix4 value)
        {
            int location = GetUniformLocation(name);
            if (location != -1) GL.ProgramUniformMatrix4(Handle, location, false, ref value);
        }

        public void SetMatrix4Array(string name, Matrix4[] values)
        {
            int location = GetUniformLocation(name);
            if (location != -1)
            {
                unsafe
                {
                    fixed (Matrix4* ptr = values)
                    {
                        GL.ProgramUniformMatrix4(Handle, location, values.Length, false, (float*)ptr);
                    }
                }
            }
        }

        private void CheckShaderCompileStatus(int shader)
        {
            GL.GetShader(shader, ShaderParameter.CompileStatus, out int success);
            if (success == 0)
            {
                string infoLog = GL.GetShaderInfoLog(shader);
                throw new Exception($"Error compiling shader: {infoLog}");  
            }
        } 

        private void CheckProgramLinkStatus(int program)
        {
            GL.GetProgram(program, GetProgramParameterName.LinkStatus, out int success);
            if (success == 0)
            {
                string infoLog = GL.GetProgramInfoLog(program);
                throw new Exception($"Error linking program: {infoLog}");
            }
        }

        public void Dispose()
        {
            if (Handle != 0)
            {
                GL.DeleteProgram(Handle);
                Handle = 0;
            }
        }
    }
}
 