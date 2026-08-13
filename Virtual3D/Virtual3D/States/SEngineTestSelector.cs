using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Core;
using Font = Virtual3D.Draw.Font;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System.IO;
using System;

namespace VirtualEditor.States
{
    public class SEngineTestSelector : State
    {
        private Draw2D? _renderer;
        private IWindow? _selectorWindow;
        private IListView? _testList;
        private TextButton? _backBtn;

        public override void InitState()
        {
            base.InitState();

            _renderer = new Draw2D(Window.FramebufferSize.X, Window.FramebufferSize.Y);

            // Create main selector window
            _selectorWindow = new IWindow
            {
                Title = "3D Engine Test Selector",
                Size = new Vector2(450, 600),
                Position = new Vector2((Window.ClientSize.X - 450) / 2, (Window.ClientSize.Y - 600) / 2),
                ShowTitleBar = true,
                ShowCloseButton = false,
                IsDraggable = true,
                GlassTitleBar = true,
                GlassContent = true,
                BackgroundColor = new Vector4(0.08f, 0.08f, 0.1f, 0.9f),
                FooterHeight = 0,
                EnableScrollbar = false
            };

            // Define layout constants
            float winWidth = _selectorWindow.Size.X;
            float winHeight = _selectorWindow.Size.Y;
            float titleHeight = _selectorWindow.TitleBarHeight;
            float btnHeight = 40;
            float margin = 10;
            float listHeight = winHeight - titleHeight - btnHeight - (margin * 3);

            _testList = new IListView
            {
                Position = new Vector2(margin, margin),
                Size = new Vector2(winWidth - (margin * 2) - 2, listHeight)
            };
            _testList.OnItemDoubleClicked = (idx, tag) => {
                if (tag is Action launchAction) launchAction();
            };
            
            _selectorWindow.AddChild(_testList, false);

            // Add tests to the list
            _testList.AddItem("SVulkanTest1 (Vulkan 3D Start)", (Action)(() => Window.PushState(new SVulkanTest1())));
            _testList.AddItem("S3DEngineTest", (Action)(() => Window.PushState(new S3DEngineTest())));
            _testList.AddItem("SAnimationTest1", (Action)(() => Window.PushState(new SAnimationTest1())));
            _testList.AddItem("SScreenSpaceReflections", (Action)(() => Window.PushState(new SScreenSpaceReflections())));
            _testList.AddItem("SWaterSim", (Action)(() => Window.PushState(new SWaterSim())));
            _testList.AddItem("SPickTest", (Action)(() => Window.PushState(new SPickTest())));
            _testList.AddItem("SGlobalIllum", (Action)(() => Window.PushState(new SGlobalIllum())));
            _testList.AddItem("SPathFinding", (Action)(() => Window.PushState(new SPathFinding())));
            _testList.AddItem("SMaterialTest", (Action)(() => Window.PushState(new SMaterialTest())));
            _testList.AddItem("STestLogicGraph1", (Action)(() => Window.PushState(new STestLogicGraph1())));
            _testList.AddItem("SVideoPlayback", (Action)(() => Window.PushState(new SVideoPlayback())));
            _testList.AddItem("SRayTracingTest1", (Action)(() => Window.PushState(new SRayTracingTest1())));
            _testList.AddItem("SHybridRendererTest", (Action)(() => Window.PushState(new SHybridRendererTest())));
            _testList.AddItem("SAnimationRTTest1", (Action)(() => Window.PushState(new SAnimationRTTest1())));
            _testList.AddItem("SECSTest1", (Action)(() => Window.PushState(new SECSTest1())));
            _testList.AddItem("SPhysicsTest1", (Action)(() => Window.PushState(new SPhysicsTest1())));

            _backBtn = new TextButton
            {
                Text = "Back to Editor",
                Size = new Vector2(240, btnHeight), 
                Position = new Vector2((winWidth - 240) / 2, winHeight - btnHeight - margin),
                TextScale = 0.9f,
                ShowBody = true,
                NormalColor = new Vector4(0.25f, 0.25f, 0.3f, 0.8f),
                IsInternal = true // Bypass the window's auto-scroller content root
            };
            _backBtn.OnClick = () => Window.PopState();
            _selectorWindow.AddChild(_backBtn, false);

            UI.AddControl(_selectorWindow);
        }

        public override void RenderState(FrameEventArgs args)
        {
            base.RenderState(args);
            if (_renderer != null)
            {
                _renderer.Begin();
                UI.Render(_renderer);
                _renderer.End();
            }
        }

        public override void ResizeState(ResizeEventArgs e)
        {
            base.ResizeState(e);
            _renderer?.Resize(Window.FramebufferSize.X, Window.FramebufferSize.Y);
            if (_selectorWindow != null)
            {
                // Make the window 90% of the screen size but not smaller than its initial size
                float targetWidth = Math.Max(450, e.Width * 0.9f);
                float targetHeight = Math.Max(600, e.Height * 0.9f);
                _selectorWindow.Size = new Vector2(targetWidth, targetHeight);
                _selectorWindow.Position = new Vector2((e.Width - _selectorWindow.Size.X) / 2, (e.Height - _selectorWindow.Size.Y) / 2);
                
                if (_testList != null)
                {
                    float margin = 10;
                    float btnHeight = 40;
                    float listHeight = _selectorWindow.Size.Y - _selectorWindow.TitleBarHeight - btnHeight - (margin * 3);
                    _testList.Size = new Vector2(_selectorWindow.Size.X - (margin * 2) - 2, listHeight);
                }

                if (_backBtn != null)
                {
                    float margin = 10;
                    float btnHeight = 40;
                    _backBtn.Position = new Vector2((_selectorWindow.Size.X - 240) / 2, _selectorWindow.Size.Y - btnHeight - margin);
                }
            }
        }
    }
}
