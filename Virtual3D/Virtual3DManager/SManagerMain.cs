using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.Draw;
using Virtual3D.Core;
using Virtual3D.Manager.UI;
using Font = Virtual3D.Draw.Font;
using OpenTK.Windowing.Common;
using OpenTK.Mathematics;
using System.IO;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows.Forms;

namespace Virtual3D.Manager
{
    public class ProjectEntry
    {
        public string Name { get; set; } = "";
        public string Author { get; set; } = "";
        public string Description { get; set; } = "";
        public string ImagePath { get; set; } = "";
        public string FolderPath { get; set; } = "";
    }

    public class ManagerSettings
    {
        public string EditorPath { get; set; } = "";
    }

    public class FadeOverlay : UIControl
    {
        private float _alpha = 1.0f;
        private double _elapsed = 0;
        private string _message;

        public FadeOverlay(string message)
        {
            _message = message;
            Size = new Vector2(300, 50);
            IsEnabled = false; // Ignore inputs so clicking works underneath
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            _elapsed += args.Time;
            if (_elapsed > 1.5) // Start fade-out after 1.5s
            {
                _alpha = Math.Max(0, 1.0f - (float)(_elapsed - 1.5) * 2.0f); // Fade over 0.5s
            }
            if (_alpha <= 0)
            {
                Parent?.RemoveChild(this);
                if (OwnerUI != null) OwnerUI.RemoveControl(this);
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            Vector4 bgCol = new Vector4(0.05f, 0.05f, 0.08f, 0.85f * _alpha);
            Vector4 borderCol = new Vector4(0.25f, 0.45f, 0.75f, 0.8f * _alpha);
            renderer.DrawRoundedRect(Vector2.Zero, Size, bgCol, 6f);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, borderCol, 6f, 1.5f);

            Font? drawFont = font ?? GameUI.CurrentFont;
            if (drawFont != null)
            {
                float textScale = 0.9f;
                Vector2 textSize = drawFont.MeasureString(_message, textScale);
                float x = (Size.X - textSize.X) * 0.5f;
                float y = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                drawFont.DrawString(renderer, _message, new Vector2(x, y), textScale, new Vector4(0.4f, 0.9f, 0.4f, _alpha));
            }
        }
    }

    public class SManagerMain : State
    {
        private Draw2D? _renderer;
        private IWindow? _managerWindow;
        private ManagerHubView? _hubView;
        private List<ProjectEntry> _projects = new List<ProjectEntry>();
        private List<ProjectEntry> _sampleProjects = new List<ProjectEntry>();

        // Create/Edit Dialog elements
        private IWindow? _dialogWindow;
        private TextInput? _nameInput;
        private TextInput? _authorInput;
        private ITextEditor? _descInput;
        private TextInput? _imageInput;
        private IImage? _previewImageControl;

        public override void InitState()
        {
            base.InitState();

            _renderer = new Draw2D(Window.ClientSize.X, Window.ClientSize.Y);

            // Set up basic UI font
            string fontPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game/UI/menufont.ttf");
            if (File.Exists(fontPath))
            {
                GameUI.CurrentFont = new Font(fontPath, 20);
            }

            // Set Theme
            GameUI.CurrentTheme = new ThemeModernDark();

            // Load projects.info data
            LoadProjectsInfo();
            LoadSampleProjects();

            // Full-screen in-app shell (never promoted to a separate OS window)
            _managerWindow = new IWindow
            {
                Title = "Virtual3D Manager",
                Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y),
                Position = Vector2.Zero,
                ShowTitleBar = false,
                ShowCloseButton = false,
                ShowMaximizeButton = false,
                ShowMinimizeButton = false,
                IsDraggable = false,
                DragsOSWindow = false,
                CanBeOSWindow = false,
                IsResizable = false,
                GlassTitleBar = false,
                GlassContent = false,
                DisableScrollbar = true,
                BackgroundColor = Vector4.Zero
            };

            _hubView = new ManagerHubView
            {
                OnCreateProject = ExecuteBrowseAndCreateProject,
                OnAddProject = ExecuteBrowseAndAddProject,
                OnEditProject = OpenEditProjectDialog,
                OnOpenProject = RunProject,
                OnDeleteProject = ConfirmDeleteProject
            };
            _hubView.RefreshProjects(_projects);
            _hubView.RefreshSampleProjects(_sampleProjects);
            _hubView.SetEditorPath(DiscoverEditorPath());
            _hubView.HandleResize(new Vector2(Window.ClientSize.X, Window.ClientSize.Y));

            _managerWindow.AddChild(_hubView);
            UI.AddControl(_managerWindow);
        }

        public override void UpdateState(FrameEventArgs args)
        {
            base.UpdateState(args);

            if (_managerWindow != null && _hubView != null)
            {
                _managerWindow.Size = new Vector2(Window.ClientSize.X, Window.ClientSize.Y);
                _hubView.HandleResize(_managerWindow.Size);
            }
        }

        private void RebuildProjectsListUI()
        {
            _hubView?.RefreshProjects(_projects);
        }

        private void LoadSampleProjects()
        {
            _sampleProjects.Clear();

            string sampleRoot = VirtualInstall.ResolveSampleProjectsPath();
            if (string.IsNullOrEmpty(sampleRoot))
            {
                if (VirtualInstall.IsDevelopmentRuntime)
                    Console.WriteLine("[SampleProjects] Sample projects are only available from an installed Virtual3D layout.");
                else
                    Console.WriteLine("[SampleProjects] V3D_Path is not set; sample projects unavailable.");
                return;
            }

            if (!Directory.Exists(sampleRoot))
            {
                Console.WriteLine($"[SampleProjects] Folder not found: {sampleRoot}");
                return;
            }

            foreach (string folder in Directory.GetDirectories(sampleRoot))
            {
                string folderName = Path.GetFileName(folder);
                if (string.IsNullOrWhiteSpace(folderName))
                    continue;

                var entry = new ProjectEntry
                {
                    Name = folderName,
                    Author = "Virtual3D",
                    Description = "Sample project.",
                    FolderPath = folder
                };

                TryApplySampleProjectImage(entry, folder);
                _sampleProjects.Add(entry);
            }

            _sampleProjects.Sort((a, b) =>
                string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            Console.WriteLine($"[SampleProjects] Loaded {_sampleProjects.Count} project(s) from {sampleRoot}");
        }

        private static void TryApplySampleProjectImage(ProjectEntry entry, string folder)
        {
            string[] imageCandidates =
            {
                Path.Combine(folder, "project.png"),
                Path.Combine(folder, "project.jpg"),
                Path.Combine(folder, "project.jpeg"),
                Path.Combine(folder, "banner.png"),
                Path.Combine(folder, "banner.jpg")
            };

            foreach (string candidate in imageCandidates)
            {
                if (!File.Exists(candidate))
                    continue;

                entry.ImagePath = candidate;
                return;
            }
        }

        private string GetSettingsPath()
        {
            return VirtualInstall.ResolveWritableFilePath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"));
        }

        private ManagerSettings LoadSettings()
        {
            string path = GetSettingsPath();
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    var settings = JsonSerializer.Deserialize<ManagerSettings>(json);
                    if (settings != null) return settings;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Settings] Failed to load settings: {ex.Message}");
                }
            }
            return new ManagerSettings();
        }

        private void SaveSettings(ManagerSettings settings)
        {
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(settings, options);
                File.WriteAllText(GetSettingsPath(), json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Settings] Failed to save settings: {ex.Message}");
            }
        }

        private string DiscoverEditorPath()
        {
            if (VirtualInstall.TryResolveInstalledEditorPath(out string installedEditor))
            {
                var settings = LoadSettings();
                settings.EditorPath = installedEditor;
                SaveSettings(settings);
                Console.WriteLine($"[Settings] Using installed editor at: {installedEditor}");
                return installedEditor;
            }

            var savedSettings = LoadSettings();
            if (!string.IsNullOrEmpty(savedSettings.EditorPath) && File.Exists(savedSettings.EditorPath))
            {
                return savedSettings.EditorPath;
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] searchPaths = new string[]
            {
                Path.Combine(baseDir, "VirtualEditor.exe"),
                Path.GetFullPath(Path.Combine(baseDir, "../../../../Virtual3D/bin/x64/Debug/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../../../Virtual3D/bin/x64/Debug/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../../Virtual3D/bin/x64/Debug/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../Virtual3D/bin/x64/Debug/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../Virtual3D/bin/Debug/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../../../../Virtual3D/bin/x64/Release/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../../../Virtual3D/bin/x64/Release/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../../Virtual3D/bin/x64/Release/net11.0-windows10.0.19041.0/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../Editor/VirtualEditor.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "../VirtualEditor/VirtualEditor.exe"))
            };

            foreach (var path in searchPaths)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        savedSettings.EditorPath = path;
                        SaveSettings(savedSettings);
                        Console.WriteLine($"[Settings] Auto-discovered Editor at: {path}");
                        return path;
                    }
                }
                catch {}
            }

            return "";
        }

        private void RunProject(ProjectEntry entry)
        {
            string editorPath = DiscoverEditorPath();
            if (string.IsNullOrEmpty(editorPath) || !File.Exists(editorPath))
            {
                UI.Post(() =>
                {
                    using (var dialog = new OpenFileDialog())
                    {
                        dialog.Filter = "VirtualEditor Executable (VirtualEditor.exe)|VirtualEditor.exe|All Executables (*.exe)|*.exe";
                        dialog.Title = "Locate VirtualEditor.exe Executable";
                        if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.FileName))
                        {
                            string selectedPath = dialog.FileName;
                            var settings = LoadSettings();
                            settings.EditorPath = selectedPath;
                            SaveSettings(settings);
                            LaunchEditor(selectedPath, entry.FolderPath);
                        }
                    }
                });
            }
            else
            {
                LaunchEditor(editorPath, entry.FolderPath);
            }
        }

        private void LaunchEditor(string editorPath, string projectPath)
        {
            try
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = editorPath,
                    Arguments = $"\"{projectPath}\"",
                    UseShellExecute = true
                };
                System.Diagnostics.Process.Start(startInfo);
                ShowSuccessOverlay("Launching Editor...");
            }
            catch (Exception ex)
            {
                IMessageBox.Show(UI, "Launch Error", $"Failed to launch editor:\n{ex.Message}");
            }
        }

        private void ExecuteBrowseAndCreateProject()
        {
            UI.Post(() =>
            {
                using (var dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "Select empty folder for new project";
                    if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    {
                        string folder = dialog.SelectedPath;

                        // Check if folder is not empty
                        if (Directory.Exists(folder))
                        {
                            var entries = Directory.GetFileSystemEntries(folder);
                            if (entries.Length > 0)
                            {
                                IMessageBox.Show(UI, "Folder Not Empty", "The selected folder is not empty. Please select an empty folder.");
                                return;
                            }
                        }
                        else
                        {
                            try
                            {
                                Directory.CreateDirectory(folder);
                            }
                            catch (Exception ex)
                            {
                                IMessageBox.Show(UI, "Error", $"Failed to create folder:\n{ex.Message}");
                                return;
                            }
                        }

                        // Folder is empty and valid, proceed to details configuration
                        OpenProjectFormDialog(null, folder);
                    }
                }
            });
        }

        private void ExecuteBrowseAndAddProject()
        {
            UI.Post(() =>
            {
                using (var dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "Select project folder to add";
                    if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    {
                        string folder = dialog.SelectedPath;

                        // Check if project is already registered
                        if (_projects.Exists(p => string.Equals(Path.GetFullPath(p.FolderPath), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)))
                        {
                            IMessageBox.Show(UI, "Duplicate Project", "This project folder is already registered in the project list.");
                            return;
                        }

                        // Pre-populate details with folder name
                        string folderName = Path.GetFileName(folder);
                        if (string.IsNullOrEmpty(folderName))
                        {
                            folderName = "Imported Project";
                        }

                        // Open the form dialog to confirm/edit details
                        OpenProjectFormDialog(new ProjectEntry
                        {
                            Name = folderName,
                            Author = "Developer",
                            Description = "An imported project.",
                            FolderPath = folder
                        }, folder);
                    }
                }
            });
        }

        private void ConfirmDeleteProject(ProjectEntry entry)
        {
            UI.Post(() =>
            {
                var result = MessageBox.Show(
                    $"Remove \"{entry.Name}\" from the project list?\n\nThis will not delete any files on disk.",
                    "Remove Project",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (result == DialogResult.Yes)
                    ExecuteDeleteProject(entry);
            });
        }

        private void ExecuteDeleteProject(ProjectEntry entry)
        {
            _projects.Remove(entry);
            SaveProjectsInfo();
            RebuildProjectsListUI();
            ShowSuccessOverlay("Project removed.");
        }

        private void OpenEditProjectDialog(ProjectEntry entry)
        {
            OpenProjectFormDialog(entry, entry.FolderPath);
        }

        private void OpenProjectFormDialog(ProjectEntry? existingEntry, string folderPath)
        {
            bool isEdit = existingEntry != null && _projects.Contains(existingEntry);
            _dialogWindow = new IWindow
            {
                Title = isEdit ? "Edit Project Details" : (existingEntry != null ? "Add Existing Project" : "Create New Project"),
                Size = new Vector2(520, 500),
                Position = new Vector2((Window.ClientSize.X - 520) * 0.5f, (Window.ClientSize.Y - 500) * 0.5f),
                ShowTitleBar = true,
                ShowCloseButton = true,
                IsDraggable = true,
                IsResizable = false,
                CanBeOSWindow = false,
                DisableScrollbar = true,
                BackgroundColor = new Vector4(0.09f, 0.10f, 0.12f, 0.98f)
            };
            _dialogWindow.OnClose = () => { UI.RemoveControl(_dialogWindow); _dialogWindow = null; };

            var dialogVBox = new IVBox
            {
                Position = new Vector2(20, 16),
                Size = new Vector2(480, 468),
                Interval = 12,
                AutoSizeChildren = false
            };

            // Selected Folder Display (Read-Only)
            var folderRow = new IHBox
            {
                Size = new Vector2(420, 24),
                Interval = 12,
                AutoSizeChildren = false
            };
            var folderLabel = new TextLabel
            {
                Text = "Project Folder:",
                Size = new Vector2(110, 20),
                TextScale = 0.8f,
                TextColor = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                HorizontalAlignment = UIAlignment.Right
            };
            folderRow.AddChild(folderLabel);
            var folderVal = new TextLabel
            {
                Text = folderPath,
                Size = new Vector2(280, 20),
                TextScale = 0.75f,
                TextColor = new Vector4(0.4f, 0.8f, 0.4f, 1.0f) // Soft green highlight
            };
            folderRow.AddChild(folderVal);
            dialogVBox.AddChild(folderRow);

            // Inputs
            _nameInput = CreateLabeledInput(dialogVBox, "Project Name:", existingEntry != null ? existingEntry.Name : "My Game");
            _authorInput = CreateLabeledInput(dialogVBox, "Author Name:", existingEntry != null ? existingEntry.Author : "Developer");
            // Description Multiline Editor
            var descRow = new IHBox
            {
                Size = new Vector2(420, 66),
                Interval = 12,
                AutoSizeChildren = false
            };
            var descLabel = new TextLabel
            {
                Text = "Description:",
                Size = new Vector2(110, 60),
                TextScale = 0.8f,
                TextColor = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                HorizontalAlignment = UIAlignment.Right
            };
            descRow.AddChild(descLabel);

            _descInput = new ITextEditor
            {
                FullText = existingEntry != null ? existingEntry.Description : "My cool game description",
                Size = new Vector2(280, 60),
                TextScale = 0.8f,
                WordWrap = true,
                ShowScrollbar = true
            };
            descRow.AddChild(_descInput);
            dialogVBox.AddChild(descRow);
            
            _imageInput = CreateLabeledInputWithBrowse(dialogVBox, "Project Image:", existingEntry != null ? existingEntry.ImagePath : "", () => BrowseForImage());
            _imageInput.OnTextChanged = (text) => UpdateImagePreview(text);

            // Preview Image block (128x128)
            var imageRow = new IHBox
            {
                Size = new Vector2(420, 134),
                Interval = 12,
                AutoSizeChildren = false
            };
            var previewLabel = new TextLabel
            {
                Text = "Image Preview:",
                Size = new Vector2(110, 24),
                TextScale = 0.8f,
                TextColor = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                HorizontalAlignment = UIAlignment.Right
            };
            imageRow.AddChild(previewLabel);

            _previewImageControl = new IImage
            {
                Size = new Vector2(128, 128),
                ShowBorder = true,
                BorderColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f),
                KeepAspectRatio = true
            };
            imageRow.AddChild(_previewImageControl);
            dialogVBox.AddChild(imageRow);

            // Buttons row
            var buttonsRow = new IHBox
            {
                Size = new Vector2(428, 36),
                Interval = 12,
                AutoSizeChildren = false
            };

            var finalCreateBtn = new TextButton
            {
                Text = isEdit ? "Save Details" : (existingEntry != null ? "Add Project" : "Create Project"),
                Size = new Vector2(140, 32),
                ShowBody = true
            };
            finalCreateBtn.OnClick = () => {
                if (isEdit)
                {
                    ExecuteSaveProject(existingEntry!);
                }
                else
                {
                    ExecuteCreateProject(folderPath);
                }
            };
            buttonsRow.AddChild(finalCreateBtn);

            var cancelBtn = new TextButton
            {
                Text = "Cancel",
                Size = new Vector2(100, 32),
                ShowBody = true
            };
            cancelBtn.OnClick = () => { UI.RemoveControl(_dialogWindow); _dialogWindow = null; };
            buttonsRow.AddChild(cancelBtn);
            dialogVBox.AddChild(buttonsRow);

            _dialogWindow.AddChild(dialogVBox);
            UI.AddControl(_dialogWindow);

            // Trigger preview load if editing or adding
            if (existingEntry != null && !string.IsNullOrEmpty(existingEntry.ImagePath))
            {
                UpdateImagePreview(existingEntry.ImagePath);
            }
        }

        private TextInput CreateLabeledInput(IVBox parent, string labelText, string initialText, float height = 24)
        {
            var row = new IHBox
            {
                Size = new Vector2(420, height + 6),
                Interval = 12,
                AutoSizeChildren = false
            };

            var label = new TextLabel
            {
                Text = labelText,
                Size = new Vector2(110, height),
                TextScale = 0.8f,
                TextColor = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                HorizontalAlignment = UIAlignment.Right
            };
            row.AddChild(label);

            var input = new TextInput
            {
                Text = initialText,
                Size = new Vector2(280, height),
                TextScale = 0.8f
            };
            row.AddChild(input);
            parent.AddChild(row);

            return input;
        }

        private TextInput CreateLabeledInputWithBrowse(IVBox parent, string labelText, string initialText, Action onBrowse)
        {
            var row = new IHBox
            {
                Size = new Vector2(420, 30),
                Interval = 12,
                AutoSizeChildren = false
            };

            var label = new TextLabel
            {
                Text = labelText,
                Size = new Vector2(110, 24),
                TextScale = 0.8f,
                TextColor = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                HorizontalAlignment = UIAlignment.Right
            };
            row.AddChild(label);

            var input = new TextInput
            {
                Text = initialText,
                Size = new Vector2(200, 24),
                TextScale = 0.8f
            };
            row.AddChild(input);

            var browseBtn = new TextButton
            {
                Text = "Browse...",
                Size = new Vector2(68, 24),
                TextScale = 0.75f,
                ShowBody = true
            };
            browseBtn.OnClick = onBrowse;
            row.AddChild(browseBtn);
            
            parent.AddChild(row);

            return input;
        }

        private void BrowseForImage()
        {
            UI.Post(() =>
            {
                using (var dialog = new OpenFileDialog())
                {
                    dialog.Filter = "Image Files (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|All Files (*.*)|*.*";
                    dialog.Title = "Select Project Banner Image";
                    if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.FileName))
                    {
                        if (_imageInput != null)
                        {
                            _imageInput.Text = dialog.FileName;
                            UpdateImagePreview(dialog.FileName);
                        }
                    }
                }
            });
        }

        private void UpdateImagePreview(string filePath)
        {
            if (_previewImageControl == null) return;
            if (File.Exists(filePath))
            {
                try
                {
                    var tex = new Tex2D(filePath);
                    tex.IsGuiPreview = true;
                    _previewImageControl.Image = tex;
                }
                catch
                {
                    _previewImageControl.Image = null;
                }
            }
            else
            {
                _previewImageControl.Image = null;
            }
        }

        private void ShowSuccessOverlay(string message)
        {
            var overlay = new FadeOverlay(message);
            overlay.Position = new Vector2((Window.ClientSize.X - overlay.Size.X) * 0.5f, (Window.ClientSize.Y - overlay.Size.Y) * 0.5f - 50);
            UI.AddControl(overlay);
        }

        private void ExecuteCreateProject(string folder)
        {
            string name = _nameInput?.Text ?? "";
            string author = _authorInput?.Text ?? "";
            string desc = _descInput?.FullText ?? "";
            string image = _imageInput?.Text ?? "";

            if (string.IsNullOrWhiteSpace(name))
            {
                IMessageBox.Show(UI, "Error", "Project name cannot be empty.");
                return;
            }

            // Create entry
            var entry = new ProjectEntry
            {
                Name = name,
                Author = author,
                Description = desc,
                ImagePath = image,
                FolderPath = folder
            };

            _projects.Add(entry);
            SaveProjectsInfo();

            // Close dialog
            if (_dialogWindow != null)
            {
                UI.RemoveControl(_dialogWindow);
                _dialogWindow = null;
            }

            RebuildProjectsListUI();
            ShowSuccessOverlay("Success! Project Created.");
        }

        private void ExecuteSaveProject(ProjectEntry entry)
        {
            string name = _nameInput?.Text ?? "";
            string author = _authorInput?.Text ?? "";
            string desc = _descInput?.FullText ?? "";
            string image = _imageInput?.Text ?? "";

            if (string.IsNullOrWhiteSpace(name))
            {
                IMessageBox.Show(UI, "Error", "Project name cannot be empty.");
                return;
            }

            entry.Name = name;
            entry.Author = author;
            entry.Description = desc;
            entry.ImagePath = image;

            SaveProjectsInfo();

            if (_dialogWindow != null)
            {
                UI.RemoveControl(_dialogWindow);
                _dialogWindow = null;
            }

            RebuildProjectsListUI();
            ShowSuccessOverlay("Success! Project Saved.");
        }

        private string GetProjectsInfoPath()
        {
            return VirtualInstall.ResolveWritableFilePath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "projects.info"));
        }

        private void LoadProjectsInfo()
        {
            _projects.Clear();
            string path = GetProjectsInfoPath();
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    var list = JsonSerializer.Deserialize<List<ProjectEntry>>(json);
                    if (list != null)
                    {
                        _projects.AddRange(list);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Projects] Failed to load projects.info: {ex.Message}");
                }
            }
        }

        private void SaveProjectsInfo()
        {
            string path = GetProjectsInfoPath();
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(_projects, options);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Projects] Failed to save projects.info: {ex.Message}");
            }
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
            GameManager.ScreenSize = new Vector2(e.Width, e.Height);
            _renderer?.Resize(e.Width, e.Height);
            if (_managerWindow != null)
                _managerWindow.Size = new Vector2(e.Width, e.Height);
            _hubView?.HandleResize(new Vector2(e.Width, e.Height));
        }
    }
}
