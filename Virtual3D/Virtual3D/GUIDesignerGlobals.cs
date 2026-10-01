using Virtual3D.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace VirtualEditor
{
    public static class GUIDesignerGlobals
    {
        private static readonly List<UIControl> _selectedControls = new();

        public static UIControl? CurrentControl { get; set; }
        public static UIControl? ActiveViewport { get; set; }

        /// <summary>All controls in the current designer selection (includes <see cref="CurrentControl"/> when set).</summary>
        public static IReadOnlyList<UIControl> SelectedControls => _selectedControls;

        public static float TranslateStepPx { get; set; } = 30f;
        public static float ResizeStepPx { get; set; } = 30f;
        public static float RotateStepDegrees { get; set; } = 5f;

        public static bool TranslateStepMode { get; set; }
        public static bool ResizeStepMode { get; set; }
        public static bool RotateStepMode { get; set; }

        /// <summary>Replace selection with a single control (or clear when null).</summary>
        public static void SetSelection(UIControl? control)
        {
            _selectedControls.Clear();
            CurrentControl = control;
            if (control != null)
                _selectedControls.Add(control);
        }

        /// <summary>Replace selection with multiple controls. Primary drives the gizmo/properties.</summary>
        public static void SetSelection(IReadOnlyList<UIControl> controls, UIControl? primary = null)
        {
            // Caller often passes SelectedControls itself — snapshot before Clear().
            UIControl[]? snapshot = null;
            if (controls != null)
            {
                if (ReferenceEquals(controls, _selectedControls))
                {
                    snapshot = _selectedControls.ToArray();
                }
                else
                {
                    snapshot = new UIControl[controls.Count];
                    for (int i = 0; i < controls.Count; i++)
                        snapshot[i] = controls[i]!;
                }
            }

            _selectedControls.Clear();
            if (snapshot != null)
            {
                for (int i = 0; i < snapshot.Length; i++)
                {
                    UIControl? c = snapshot[i];
                    if (c == null || _selectedControls.Contains(c))
                        continue;
                    _selectedControls.Add(c);
                }
            }

            if (primary != null && _selectedControls.Contains(primary))
                CurrentControl = primary;
            else if (primary != null && _selectedControls.Count == 0)
            {
                CurrentControl = primary;
                _selectedControls.Add(primary);
            }
            else
                CurrentControl = _selectedControls.Count > 0 ? _selectedControls[0] : null;

            if (CurrentControl != null && !_selectedControls.Contains(CurrentControl))
                _selectedControls.Insert(0, CurrentControl);
        }

        public static void ClearSelection()
        {
            _selectedControls.Clear();
            CurrentControl = null;
        }

        public static bool IsSelected(UIControl? control) =>
            control != null && _selectedControls.Contains(control);

        public static float SnapDelta(float start, float current, float step)
        {
            if (step <= 0.0001f) return current;
            return start + MathF.Round((current - start) / step) * step;
        }
    }
}
