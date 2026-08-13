using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Settings
{
    public partial class Form1 : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public short dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmNup;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll")]
        public static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

        private string _settingsFilePath = "";

        public Form1()
        {
            InitializeComponent();
            _settingsFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.info");
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            PopulateResolutions();
            LoadSettings();
        }

        private void PopulateResolutions()
        {
            var resolutions = new HashSet<string>();
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            int i = 0;

            try
            {
                while (EnumDisplaySettings(null, i, ref dm))
                {
                    // Filter out refresh rates, only get unique resolutions >= 1024x720
                    if (dm.dmPelsWidth >= 1024 && dm.dmPelsHeight >= 720)
                    {
                        resolutions.Add($"{dm.dmPelsWidth}x{dm.dmPelsHeight}");
                    }
                    i++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error enumerating display settings: " + ex.Message);
            }

            // Fallbacks
            if (resolutions.Count == 0)
            {
                var bounds = Screen.PrimaryScreen.Bounds;
                resolutions.Add($"{bounds.Width}x{bounds.Height}");
                resolutions.Add("1920x1080");
                resolutions.Add("1600x900");
                resolutions.Add("1280x720");
            }

            // Sort descending by width, then height
            var sorted = resolutions.Select(r => {
                var parts = r.Split('x');
                return new { Width = int.Parse(parts[0]), Height = int.Parse(parts[1]), Raw = r };
            })
            .OrderByDescending(r => r.Width)
            .ThenByDescending(r => r.Height)
            .Select(r => r.Raw)
            .ToList();

            cmbResolution.Items.Clear();
            foreach (var res in sorted)
            {
                cmbResolution.Items.Add(res);
            }

            if (cmbResolution.Items.Count > 0)
            {
                // Default to primary screen size if in list, otherwise first item
                var bounds = Screen.PrimaryScreen.Bounds;
                string primaryStr = $"{bounds.Width}x{bounds.Height}";
                int idx = cmbResolution.Items.IndexOf(primaryStr);
                cmbResolution.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }

        private void LoadSettings()
        {
            if (File.Exists(_settingsFilePath))
            {
                try
                {
                    int width = 1920;
                    int height = 1080;
                    bool fullscreen = true;

                    foreach (var line in File.ReadLines(_settingsFilePath))
                    {
                        var parts = line.Split('=');
                        if (parts.Length == 2)
                        {
                            string key = parts[0].Trim().ToLower();
                            string val = parts[1].Trim();

                            if (key == "width") int.TryParse(val, out width);
                            else if (key == "height") int.TryParse(val, out height);
                            else if (key == "fullscreen") fullscreen = (val == "1" || val.ToLower() == "true");
                        }
                    }

                    chkFullscreen.Checked = fullscreen;

                    string resStr = $"{width}x{height}";
                    int idx = cmbResolution.Items.IndexOf(resStr);
                    if (idx >= 0)
                    {
                        cmbResolution.SelectedIndex = idx;
                    }
                    else
                    {
                        // Add if not in list
                        cmbResolution.Items.Insert(0, resStr);
                        cmbResolution.SelectedIndex = 0;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Failed to load settings.info: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void SaveSettings()
        {
            try
            {
                string selectedRes = cmbResolution.SelectedItem?.ToString() ?? "1920x1080";
                var parts = selectedRes.Split('x');
                int width = int.Parse(parts[0]);
                int height = int.Parse(parts[1]);
                int fullscreen = chkFullscreen.Checked ? 1 : 0;

                using (var writer = new StreamWriter(_settingsFilePath, false))
                {
                    writer.WriteLine($"width={width}");
                    writer.WriteLine($"height={height}");
                    writer.WriteLine($"fullscreen={fullscreen}");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to save settings: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void chkFullscreen_CheckedChanged(object sender, EventArgs e)
        {
            // If fullscreen is true, we could optionally restrict resolution combobox.
            // But since EnumDisplaySettings already enumerates display hardware settings,
            // we will keep all options available.
        }

        private void btnRun_Click(object sender, EventArgs e)
        {
            SaveSettings();

            // Find and run the launcher wrapper exe
            string currentDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] exeFiles = Directory.GetFiles(currentDir, "*.exe");
            string launcherPath = "";

            foreach (var exe in exeFiles)
            {
                string name = Path.GetFileName(exe);
                if (!name.Equals("Settings.exe", StringComparison.OrdinalIgnoreCase) && 
                    !name.Equals("Settings.IntelliPlay.exe", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("vshost"))
                {
                    launcherPath = exe;
                    break;
                }
            }

            if (!string.IsNullOrEmpty(launcherPath) && File.Exists(launcherPath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = launcherPath,
                        WorkingDirectory = currentDir,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to launch game executable '{Path.GetFileName(launcherPath)}':\n{ex.Message}", "Launch Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
            else
            {
                MessageBox.Show("Could not find the game launcher executable (e.g. VirtualWar.exe) in the settings folder.", "Launcher Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            Application.Exit();
        }

        private void btnClose_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }
    }
}
