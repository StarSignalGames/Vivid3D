using System;
using System.IO;
using Virtual3D.Core;

namespace VirtualEditor.Utils
{
    public static class ProjectTemplate
    {
        public static bool Create(string projectPath, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                error = "Project path is empty.";
                return false;
            }

            try
            {
                Directory.CreateDirectory(projectPath);
                Directory.CreateDirectory(Path.Combine(projectPath, "States"));
                Directory.CreateDirectory(Path.Combine(projectPath, "scenes"));
                Directory.CreateDirectory(Path.Combine(projectPath, "graphs"));
                Directory.CreateDirectory(Path.Combine(projectPath, "ui"));
                Directory.CreateDirectory(Path.Combine(projectPath, "materials"));
                Directory.CreateDirectory(Path.Combine(projectPath, "content"));

                string statePath = Path.Combine(projectPath, "States", "GameMain.cs");
                if (!File.Exists(statePath))
                {
                    File.WriteAllText(statePath,
@"using OpenTK.Windowing.Common;
using Virtual3D.States;

namespace Game
{
    public class GameMain : State
    {
        public override void InitState()
        {
            base.InitState();
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
        }
    }
}
");
                }

                string scenePath = Path.Combine(projectPath, "scenes", "Main.scene");
                if (!File.Exists(scenePath))
                    File.WriteAllText(scenePath, "{\n  \"Roots\": []\n}\n");

                string infoPath = Path.Combine(projectPath, "project.info");
                if (!File.Exists(infoPath) || string.IsNullOrWhiteSpace(File.ReadAllText(infoPath)))
                    File.WriteAllText(infoPath, "States/GameMain.cs\n");

                EngineSettings.Load(projectPath);
                EngineSettings.Save(projectPath);

                EditorGlobals.RefreshGameProject(projectPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
