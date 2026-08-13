using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.Core;
using OpenTK.Mathematics;
using System;
using System.Linq;

namespace Virtual3D.UI
{
    public class IHistoryWindow : IWindow
    {
        private IScrollContainer _scroller;
        private IVBox _listContainer;

        public IHistoryWindow()
        {
            Title = "Undo History";
            Size = new Vector2(250, 400);
            ShowTitleBar = true;
            IsDraggable = true;
            IsResizable = true;
            EnableScrollbar = false;
            BackgroundColor = new Vector4(0.09f, 0.09f, 0.11f, 1.0f);

            _scroller = new IScrollContainer
            {
                Position = new Vector2(0, 0),
                Size = new Vector2(Size.X, Size.Y),
                HorizontalAnchor = UIAnchorX.Stretch,
                VerticalAnchor = UIAnchorY.Stretch,
                ClipsContent = true
            };

            _listContainer = new IVBox { Interval = 2, Padding = new Vector4(4), AutoSizeChildren = false };
            _scroller.SetContent(_listContainer);
            AddChild(_scroller);

            // Listen to history changes
            HistoryManager.OnHistoryChanged += RefreshHistoryList;

            RefreshHistoryList();
        }

        public override void Dispose()
        {
            HistoryManager.OnHistoryChanged -= RefreshHistoryList;
            base.Dispose();
        }

        protected override void LayoutControls()
        {
            base.LayoutControls();
            if (_scroller != null)
            {
                float offset = GetContentOffset();
                _scroller.Position = Vector2.Zero;
                _scroller.Size = Size - new Vector2(2, offset + 1);
            }
        }

        private void RefreshHistoryList()
        {
            _listContainer.ClearChildren();

            var undoList = HistoryManager.GetUndoDescriptions().ToList();
            var redoList = HistoryManager.GetRedoDescriptions().ToList();

            // "Base State" item (before any operations)
            var baseBtn = new IButton
            {
                Text = "[ Original State ]",
                Size = new Vector2(Size.X - 16, 22),
                TextScale = 0.75f,
                OnClick = () =>
                {
                    int toUndo = HistoryManager.UndoCount;
                    for (int k = 0; k < toUndo; k++) HistoryManager.Undo();
                },
                BackgroundColor = undoList.Count == 0 ? new Vector4(0.2f, 0.35f, 0.2f, 1.0f) : new Vector4(0.12f, 0.12f, 0.15f, 1.0f),
                HoverColor = new Vector4(0.25f, 0.35f, 0.5f, 1.0f)
            };
            _listContainer.AddChild(baseBtn);

            // Undo items
            for (int i = 0; i < undoList.Count; i++)
            {
                int targetUndoIndex = i; // capture index
                bool isCurrentActive = (i == undoList.Count - 1);
                var btn = new IButton
                {
                    Text = undoList[i],
                    Size = new Vector2(Size.X - 16, 22),
                    TextScale = 0.75f,
                    OnClick = () =>
                    {
                        int currentCount = HistoryManager.UndoCount;
                        int desiredCount = targetUndoIndex + 1;
                        if (currentCount > desiredCount)
                        {
                            int diff = currentCount - desiredCount;
                            for (int k = 0; k < diff; k++) HistoryManager.Undo();
                        }
                    },
                    BackgroundColor = isCurrentActive ? new Vector4(0.15f, 0.3f, 0.45f, 1.0f) : new Vector4(0.15f, 0.15f, 0.18f, 1.0f),
                    HoverColor = new Vector4(0.25f, 0.35f, 0.5f, 1.0f)
                };
                _listContainer.AddChild(btn);
            }

            // Redo items (greyed out)
            for (int j = 0; j < redoList.Count; j++)
            {
                int targetRedoSteps = j + 1;
                var btn = new IButton
                {
                    Text = redoList[j],
                    Size = new Vector2(Size.X - 16, 22),
                    TextScale = 0.75f,
                    OnClick = () =>
                    {
                        for (int k = 0; k < targetRedoSteps; k++) HistoryManager.Redo();
                    },
                    BackgroundColor = new Vector4(0.1f, 0.1f, 0.12f, 0.6f),
                    HoverColor = new Vector4(0.2f, 0.25f, 0.35f, 0.8f),
                    TextColor = new Vector4(0.5f, 0.5f, 0.5f, 1.0f)
                };
                _listContainer.AddChild(btn);
            }

            float contentH = _listContainer.GetContentHeight();
            _listContainer.Size = new Vector2(Size.X, contentH);
        }
    }
}
