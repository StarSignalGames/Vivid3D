using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Hierarchical Scene View RMB context menu (Unity/Blender-style nested menus).
    /// Radial pie menus are not used — the editor already has <see cref="IVerticalMenu"/> with submenus.
    /// </summary>
    public static class SceneViewContextMenu
    {
        private static IVerticalMenu? _menu;
        private static IFolderNamePopup? _renamePopup;

        /// <param name="priorSelection">
        /// Selection before RMB retarget — used for Parent Under Selection / Parent Selection Under This.
        /// </param>
        public static void Show(
            GameUI ui,
            Vector2 screenPos,
            GraphNode? target,
            Vector3? hitWorldPos,
            SceneView sceneView,
            IReadOnlyList<GraphNode>? priorSelection = null)
        {
            if (ui == null) return;

            if (_menu == null)
                _menu = new IVerticalMenu();

            _menu.ClearItems();
            Build(_menu, target, hitWorldPos, sceneView, ui, priorSelection);

            if (_menu.Children.Count == 0)
                return;

            if (!ui.Roots.Contains(_menu))
                ui.AddControl(_menu);

            _menu.Open(screenPos);
            _menu.Focus();
        }

        private static void CloseMenu()
        {
            GameUI.ActiveContextMenu = null;
            _menu?.Close();
        }

        private static void Build(
            IVerticalMenu menu,
            GraphNode? target,
            Vector3? hitWorldPos,
            SceneView sceneView,
            GameUI ui,
            IReadOnlyList<GraphNode>? priorSelection)
        {
            bool hasTarget = target != null && EditorNodeCommands.CanDeleteNode(target);
            var prior = priorSelection?.Where(n => n != null && EditorNodeCommands.CanDeleteNode(n)).ToList()
                ?? new List<GraphNode>();

            if (hasTarget)
            {
                menu.AddItem(new IMenuItem
                {
                    Text = target!.Name,
                    IsEnabled = false
                });
                menu.AddSeparator();

                menu.AddItem(new IMenuItem(Loc.T("Focus"), () =>
                {
                    sceneView.FrameOnNode(target!);
                    CloseMenu();
                }));
                menu.AddItem(new IMenuItem(Loc.T("Rename…"), () =>
                {
                    CloseMenu();
                    OpenRename(ui, target!);
                }));
                menu.AddSeparator();

                menu.AddItem(new IMenuItem(Loc.T("Cut"), () =>
                {
                    EditorGlobals.SelectedNode = target;
                    EditorNodeCommands.CopySelectedNode();
                    EditorNodeCommands.DeleteNode(target);
                    CloseMenu();
                }) { ShortcutText = "Ctrl+X" });
                menu.AddItem(new IMenuItem(Loc.T("Copy"), () =>
                {
                    EditorGlobals.SelectedNode = target;
                    EditorNodeCommands.CopySelectedNode();
                    CloseMenu();
                }) { ShortcutText = "Ctrl+C" });
            }

            var pasteItem = new IMenuItem(Loc.T("Paste"), () =>
            {
                EditorNodeCommands.PasteNode();
                CloseMenu();
            })
            {
                ShortcutText = "Ctrl+V",
                IsEnabled = (GameInputSafeClipboard()).StartsWith(EditorNodeCommands.NodeClipboardPrefix, StringComparison.Ordinal)
            };
            menu.AddItem(pasteItem);

            if (hasTarget)
            {
                menu.AddItem(new IMenuItem(Loc.T("Duplicate"), () =>
                {
                    EditorGlobals.SelectedNode = target;
                    EditorNodeCommands.DuplicateSelectedNode();
                    CloseMenu();
                }) { ShortcutText = "Ctrl+D" });
                menu.AddItem(new IMenuItem(Loc.T("Delete"), () =>
                {
                    EditorNodeCommands.DeleteNode(target);
                    CloseMenu();
                }) { ShortcutText = "Del" });
                menu.AddItem(new IMenuItem(Loc.T("Merge Selected Nodes"), () =>
                {
                    EditorNodeCommands.MergeSelectedNodes();
                    CloseMenu();
                })
                {
                    IsEnabled = EditorNodeCommands.CanMergeSelectedNodes()
                });
                menu.AddSeparator();

                menu.AddItem(new IMenuItem(Loc.T("Transform"), null) { SubMenu = BuildTransformMenu(target!, sceneView) });
                menu.AddItem(new IMenuItem(Loc.T("Hierarchy"), null) { SubMenu = BuildHierarchyMenu(target!, prior) });
                menu.AddItem(new IMenuItem(Loc.T("Visibility"), null) { SubMenu = BuildVisibilityMenu(target!) });
                menu.AddItem(new IMenuItem(Loc.T("Select"), null) { SubMenu = BuildSelectMenu(target!) });
                menu.AddSeparator();
            }
            else if (EditorGlobals.SelectedNode != null && EditorNodeCommands.CanDeleteNode(EditorGlobals.SelectedNode))
            {
                menu.AddItem(new IMenuItem(Loc.T("Focus Selection"), () =>
                {
                    sceneView.FrameOnNode(EditorGlobals.SelectedNode!);
                    CloseMenu();
                }));
                if (EditorNodeCommands.CanMergeSelectedNodes())
                {
                    menu.AddItem(new IMenuItem(Loc.T("Merge Selected Nodes"), () =>
                    {
                        EditorNodeCommands.MergeSelectedNodes();
                        CloseMenu();
                    }));
                }
                menu.AddSeparator();
            }

            menu.AddItem(new IMenuItem(Loc.T("Create"), null) { SubMenu = BuildCreateMenu(hitWorldPos) });
        }

        private static IVerticalMenu BuildTransformMenu(GraphNode target, SceneView sceneView)
        {
            var m = new IVerticalMenu();
            m.AddItem(new IMenuItem(Loc.T("Reset Rotation"), () =>
            {
                EditorNodeCommands.ResetNodeRotation(target);
                CloseMenu();
            }));
            m.AddItem(new IMenuItem(Loc.T("Reset Transform"), () =>
            {
                EditorNodeCommands.ResetNodeTransform(target);
                CloseMenu();
            }));
            m.AddItem(new IMenuItem(Loc.T("Snap To Ground"), () =>
            {
                EditorNodeCommands.SnapNodeToGround(target);
                CloseMenu();
            }));
            m.AddSeparator();
            m.AddItem(new IMenuItem(Loc.T("Align Node To Camera"), () =>
            {
                EditorGlobals.SelectedNode = target;
                EditorNodeCommands.AlignSelectedNodeToEditorCamera(sceneView);
                CloseMenu();
            }));
            m.AddItem(new IMenuItem(Loc.T("Align Camera To Node"), () =>
            {
                EditorGlobals.SelectedNode = target;
                EditorNodeCommands.AlignEditorCameraToSelectedNode(sceneView);
                CloseMenu();
            }));
            m.AddSeparator();
            m.AddItem(new IMenuItem(Loc.T("Copy World Transform"), () =>
            {
                EditorNodeCommands.CopyNodeWorldTransform(target);
                CloseMenu();
            }));
            m.AddItem(new IMenuItem(Loc.T("Paste World Transform"), () =>
            {
                EditorNodeCommands.PasteNodeWorldTransform(target);
                CloseMenu();
            })
            {
                IsEnabled = EditorNodeCommands.CanPasteWorldTransform
            });
            return m;
        }

        private static IVerticalMenu BuildHierarchyMenu(GraphNode target, List<GraphNode> priorSelection)
        {
            var m = new IVerticalMenu();
            bool isRoot = target.Parent == null
                && EditorGlobals.CurrentGraph != null
                && EditorGlobals.CurrentGraph.Roots.Contains(target);

            m.AddItem(new IMenuItem(Loc.T("Make Root"), () =>
            {
                EditorNodeCommands.MakeNodeRoot(target);
                CloseMenu();
            })
            {
                IsEnabled = !isRoot
            });

            GraphNode? priorPrimary = priorSelection.Count > 0 ? priorSelection[0] : null;
            // Prefer a prior node that isn't the RMB target (multi-select may include target).
            GraphNode? parentCandidate = priorSelection.FirstOrDefault(n => !ReferenceEquals(n, target)) ?? priorPrimary;
            bool canParentUnderSel = parentCandidate != null
                && !ReferenceEquals(parentCandidate, target)
                && EditorNodeCommands.CanDeleteNode(parentCandidate);

            m.AddItem(new IMenuItem(Loc.T("Parent Under Selection"), () =>
            {
                EditorNodeCommands.ParentNodeUnder(target, parentCandidate);
                CloseMenu();
            })
            {
                IsEnabled = canParentUnderSel
            });

            var others = priorSelection.Where(n => !ReferenceEquals(n, target)).ToList();
            bool canParentSelUnder = others.Count > 0;

            m.AddItem(new IMenuItem(Loc.T("Parent Selection Under This"), () =>
            {
                foreach (var n in others)
                    EditorNodeCommands.ParentNodeUnder(n, target);
                CloseMenu();
            })
            {
                IsEnabled = canParentSelUnder
            });
            return m;
        }

        private static IVerticalMenu BuildVisibilityMenu(GraphNode target)
        {
            var m = new IVerticalMenu();
            m.AddItem(new IMenuItem(Loc.T("Visible"), () =>
            {
                EditorNodeCommands.ToggleNodeVisible(target);
                CloseMenu();
            })
            {
                IsCheckable = true,
                IsChecked = target.IsVisible
            });
            m.AddItem(new IMenuItem(Loc.T("Active"), () =>
            {
                EditorNodeCommands.SetNodeActive(target, !target.IsActive);
                CloseMenu();
            })
            {
                IsCheckable = true,
                IsChecked = target.IsActive
            });
            m.AddItem(new IMenuItem(Loc.T("Is Static"), () =>
            {
                EditorNodeCommands.SetNodeStatic(target, !target.IsStatic);
                CloseMenu();
            })
            {
                IsCheckable = true,
                IsChecked = target.IsStatic
            });
            m.AddItem(new IMenuItem(Loc.T("Cast Shadows"), () =>
            {
                EditorNodeCommands.SetNodeCastShadows(target, !target.CastShadows);
                CloseMenu();
            })
            {
                IsCheckable = true,
                IsChecked = target.CastShadows
            });
            m.AddSeparator();
            m.AddItem(new IMenuItem(Loc.T("Hide Others"), () =>
            {
                EditorNodeCommands.HideUnselected(target);
                CloseMenu();
            }));
            m.AddItem(new IMenuItem(Loc.T("Show All"), () =>
            {
                EditorNodeCommands.ShowAllNodes();
                CloseMenu();
            }));
            m.AddItem(new IMenuItem(Loc.T("Restore Hidden"), () =>
            {
                EditorNodeCommands.RestoreHiddenFromHideOthers();
                CloseMenu();
            }));
            return m;
        }

        private static IVerticalMenu BuildSelectMenu(GraphNode target)
        {
            var m = new IVerticalMenu();
            m.AddItem(new IMenuItem(Loc.T("Select Parent"), () =>
            {
                EditorNodeCommands.SelectParent(target);
                CloseMenu();
            })
            {
                IsEnabled = target.Parent is GraphNode p && EditorNodeCommands.CanDeleteNode(p)
            });
            m.AddItem(new IMenuItem(Loc.T("Select Children"), () =>
            {
                EditorNodeCommands.SelectChildren(target);
                CloseMenu();
            }));
            return m;
        }

        private static IVerticalMenu BuildCreateMenu(Vector3? at)
        {
            var create = new IVerticalMenu();
            create.AddItem(new IMenuItem
            {
                Text = Loc.T("Transform Node"),
                Icon = ProceduralIcons.Node,
                OnClick = () => { EditorSceneSpawn.CreateTransform(at); CloseMenu(); }
            });
            create.AddItem(new IMenuItem
            {
                Text = Loc.T("Camera"),
                OnClick = () => { EditorSceneSpawn.CreateCamera(at); CloseMenu(); }
            });
            create.AddItem(new IMenuItem
            {
                Text = Loc.T("FPS Controller"),
                OnClick = () => { EditorSceneSpawn.CreateFpsController(at); CloseMenu(); }
            });
            create.AddItem(new IMenuItem
            {
                Text = Loc.T("3D Sound"),
                OnClick = () => { EditorSceneSpawn.CreateSound(at); CloseMenu(); }
            });

            var lights = new IVerticalMenu();
            lights.AddItem(new IMenuItem(Loc.T("Point"), () => { EditorSceneSpawn.CreateLight(Light3DType.Point, at); CloseMenu(); }));
            lights.AddItem(new IMenuItem(Loc.T("Spot"), () => { EditorSceneSpawn.CreateLight(Light3DType.Spot, at); CloseMenu(); }));
            lights.AddItem(new IMenuItem(Loc.T("Directional"), () => { EditorSceneSpawn.CreateLight(Light3DType.Directional, at); CloseMenu(); }));
            create.AddItem(new IMenuItem(Loc.T("Add Light"), null) { SubMenu = lights });

            var prims = new IVerticalMenu();
            foreach (string t in new[] { "Cube", "Sphere", "Plane", "Grid", "Torus", "Capsule", "Pyramid" })
            {
                string type = t;
                prims.AddItem(new IMenuItem(Loc.T(type), () => { EditorSceneSpawn.CreatePrimitive(type, at); CloseMenu(); }));
            }
            create.AddItem(new IMenuItem(Loc.T("Add Primitive"), null) { SubMenu = prims });

            var collisions = new IVerticalMenu();
            collisions.AddItem(new IMenuItem(Loc.T("Box"), () => { EditorSceneSpawn.CreateCollisionBox(at); CloseMenu(); }));
            create.AddItem(new IMenuItem(Loc.T("Collisions"), null) { SubMenu = collisions });

            var water = new IVerticalMenu();
            water.AddItem(new IMenuItem(Loc.T("Water Plane"), () => { EditorSceneSpawn.CreateWaterPlane(at); CloseMenu(); }));
            create.AddItem(new IMenuItem(Loc.T("Water"), null) { SubMenu = water });

            return create;
        }

        private static void OpenRename(GameUI ui, GraphNode node)
        {
            if (_renamePopup != null)
            {
                ui.RemoveControl(_renamePopup);
                _renamePopup = null;
            }

            _renamePopup = new IFolderNamePopup(Loc.T("Rename Node"), node.Name);
            _renamePopup.SetHint(Loc.T("Node display name"));
            _renamePopup.OnApply = name =>
            {
                EditorNodeCommands.RenameNode(node, name);
                if (_renamePopup != null)
                {
                    ui.RemoveControl(_renamePopup);
                    _renamePopup = null;
                }
            };
            _renamePopup.OnClosed = () =>
            {
                if (_renamePopup != null)
                {
                    ui.RemoveControl(_renamePopup);
                    _renamePopup = null;
                }
            };
            _renamePopup.Position = new Vector2(
                Math.Max(40f, ui.Size.X * 0.5f - 110f),
                Math.Max(80f, ui.Size.Y * 0.35f));
            ui.AddControl(_renamePopup);
            _renamePopup.FocusInput();
        }

        private static string GameInputSafeClipboard()
        {
            try { return Virtual3D.Input.GameInput.ClipboardString ?? ""; }
            catch { return ""; }
        }
    }
}
