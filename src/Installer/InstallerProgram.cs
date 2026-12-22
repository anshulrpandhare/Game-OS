using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("GameOS Setup")]
[assembly: AssemblyDescription("GameOS Portable Setup Wizard")]
[assembly: AssemblyProduct("GameOS")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace GameOS.Installer
{
    /// <summary>
    /// Standard Windows Setup Wizard (Welcome -> Destination -> Installing -> Complete).
    /// Self-contained (<1 MB) portable installer that runs on any 64-bit Windows 10/11 system.
    /// </summary>
    public class WizardForm : Form
    {
        private Panel _headerPanel;
        private Label _hdrTitle;
        private Label _hdrSub;
        private PictureBox _hdrIcon;

        private Panel _pageWelcome;
        private Panel _pageDest;
        private Panel _pageProgress;
        private Panel _pageFinish;

        private Label _sysReadyLbl;
        private ComboBox _driveCombo;
        private TextBox _pathBox;
        private Label _spaceLbl;
        private CheckBox _shortcutChk;

        private ProgressBar _progressBar;
        private Label _progressLbl;

        private Label _finishDescLbl;
        private CheckBox _launchChk;

        private Button _backBtn;
        private Button _nextBtn;
        private Button _cancelBtn;

        private int _step = 0; // 0=Welcome, 1=Dest, 2=Installing, 3=Finish
        private string _installedExePath;
        private string _installedDir;

        public WizardForm()
        {
            Text = "Setup — GameOS";
            ClientSize = new Size(504, 376);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = SystemColors.Control;
            ForeColor = SystemColors.ControlText;
            Font = new Font("Segoe UI", 9f);

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            BuildHeader();
            BuildPages();
            BuildFooter();
            PopulateDrives();
            RefreshSystemStatus();
            ShowStep(0);
        }

        private void BuildHeader()
        {
            _headerPanel = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(504, 62),
                BackColor = Color.White
            };

            _hdrTitle = new Label
            {
                Location = new Point(22, 11),
                Size = new Size(400, 22),
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.Black,
                UseMnemonic = false
            };

            _hdrSub = new Label
            {
                Location = new Point(32, 34),
                Size = new Size(390, 20),
                Font = new Font("Segoe UI", 8.75f),
                ForeColor = Color.FromArgb(80, 80, 80),
                UseMnemonic = false
            };

            _hdrIcon = new PictureBox
            {
                Location = new Point(440, 10),
                Size = new Size(42, 42),
                SizeMode = PictureBoxSizeMode.Zoom
            };
            if (Icon != null)
            {
                try
                {
                    using (var large = new Icon(Icon, 128, 128))
                    {
                        _hdrIcon.Image = large.ToBitmap();
                    }
                }
                catch { }
            }

            var topDivider = new Label
            {
                Location = new Point(0, 61),
                Size = new Size(504, 1),
                BorderStyle = BorderStyle.Fixed3D
            };

            _headerPanel.Controls.AddRange(new Control[] { _hdrTitle, _hdrSub, _hdrIcon, topDivider });
            Controls.Add(_headerPanel);
        }

        private void BuildPages()
        {
            // PAGE 0: Welcome
            _pageWelcome = new Panel { Location = new Point(0, 0), Size = new Size(504, 325), BackColor = Color.White };
            var wIcon = new PictureBox
            {
                Location = new Point(28, 26),
                Size = new Size(48, 48),
                SizeMode = PictureBoxSizeMode.Zoom
            };
            if (Icon != null)
            {
                try { using (var large = new Icon(Icon, 128, 128)) { wIcon.Image = large.ToBitmap(); } } catch { }
            }
            var wTitle = new Label
            {
                Text = "Welcome to the GameOS Setup Wizard",
                Font = new Font("Segoe UI", 12f, FontStyle.Bold),
                Location = new Point(88, 36),
                Size = new Size(396, 28),
                UseMnemonic = false
            };
            var wBody = new Label
            {
                Text = "This wizard will install GameOS portably onto your computer or external hard drive.\r\n\r\n" +
                       "GameOS automatically detects installed PC & FitGirl Repack games, stores artwork and playtime stats inside its own folder, and leaves zero registry clutter.\r\n\r\n" +
                       "Click Next to choose your destination folder, or Cancel to exit Setup.",
                Location = new Point(28, 88),
                Size = new Size(448, 165),
                UseMnemonic = false
            };
            _sysReadyLbl = new Label
            {
                Location = new Point(28, 266),
                Size = new Size(448, 24),
                Font = new Font("Segoe UI", 8.75f, FontStyle.Bold),
                UseMnemonic = false
            };
            _pageWelcome.Controls.AddRange(new Control[] { wIcon, wTitle, wBody, _sysReadyLbl });

            // PAGE 1: Select Destination Location
            _pageDest = new Panel { Location = new Point(0, 64), Size = new Size(504, 260), Visible = false };
            var dPrompt = new Label
            {
                Text = "Select the drive or folder where Setup should install GameOS.",
                Location = new Point(28, 20),
                Size = new Size(448, 22),
                UseMnemonic = false
            };
            var dQuickLbl = new Label
            {
                Text = "Target Drive:",
                Location = new Point(28, 52),
                AutoSize = true
            };
            _driveCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(28, 72),
                Size = new Size(448, 24)
            };
            var dPathLbl = new Label
            {
                Text = "Destination Folder:",
                Location = new Point(28, 108),
                AutoSize = true
            };
            _pathBox = new TextBox
            {
                Location = new Point(28, 128),
                Size = new Size(360, 23)
            };
            _pathBox.TextChanged += (s, e) => UpdateSpaceLabel();

            var browseBtn = new Button
            {
                Text = "Browse...",
                Location = new Point(394, 127),
                Size = new Size(82, 25)
            };
            browseBtn.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Choose a folder to install GameOS";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        string p = dlg.SelectedPath.TrimEnd('\\');
                        if (!p.EndsWith("GameOS", StringComparison.OrdinalIgnoreCase))
                            p = Path.Combine(p, "GameOS");
                        _pathBox.Text = p;
                    }
                }
            };

            _shortcutChk = new CheckBox
            {
                Text = "Create a desktop shortcut",
                Checked = true,
                Location = new Point(28, 168),
                AutoSize = true
            };

            _spaceLbl = new Label
            {
                Location = new Point(28, 212),
                Size = new Size(448, 34),
                ForeColor = Color.FromArgb(75, 75, 75),
                UseMnemonic = false
            };

            _pageDest.Controls.AddRange(new Control[]
            {
                dPrompt, dQuickLbl, _driveCombo, dPathLbl, _pathBox, browseBtn, _shortcutChk, _spaceLbl
            });

            // PAGE 2: Installing
            _pageProgress = new Panel { Location = new Point(0, 64), Size = new Size(504, 260), Visible = false };
            var pDesc = new Label
            {
                Text = "Please wait while Setup installs GameOS to your selected destination.",
                Location = new Point(28, 28),
                Size = new Size(448, 22),
                UseMnemonic = false
            };
            _progressLbl = new Label
            {
                Text = "Preparing installation...",
                Location = new Point(28, 72),
                Size = new Size(448, 20),
                UseMnemonic = false
            };
            _progressBar = new ProgressBar
            {
                Location = new Point(28, 98),
                Size = new Size(448, 22),
                Style = ProgressBarStyle.Continuous
            };
            _pageProgress.Controls.AddRange(new Control[] { pDesc, _progressLbl, _progressBar });

            // PAGE 3: Finish
            _pageFinish = new Panel { Location = new Point(0, 0), Size = new Size(504, 325), BackColor = Color.White, Visible = false };
            var fTitle = new Label
            {
                Text = "Completing the GameOS Setup Wizard",
                Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),
                Location = new Point(28, 28),
                Size = new Size(448, 30),
                UseMnemonic = false
            };
            _finishDescLbl = new Label
            {
                Location = new Point(28, 74),
                Size = new Size(448, 96),
                UseMnemonic = false
            };
            _launchChk = new CheckBox
            {
                Text = "Launch GameOS",
                Checked = true,
                Location = new Point(28, 186),
                AutoSize = true
            };
            _pageFinish.Controls.AddRange(new Control[] { fTitle, _finishDescLbl, _launchChk });

            Controls.AddRange(new Control[] { _pageWelcome, _pageDest, _pageProgress, _pageFinish });
        }

        private void BuildFooter()
        {
            var bottomDivider = new Label
            {
                Location = new Point(0, 326),
                Size = new Size(504, 1),
                BorderStyle = BorderStyle.Fixed3D
            };

            _backBtn = new Button { Text = "< Back", Location = new Point(236, 339), Size = new Size(78, 25) };
            _nextBtn = new Button { Text = "Next >", Location = new Point(316, 339), Size = new Size(78, 25) };
            _cancelBtn = new Button { Text = "Cancel", Location = new Point(406, 339), Size = new Size(78, 25) };

            _backBtn.Click += (s, e) => { if (_step == 1) ShowStep(0); };
            _nextBtn.Click += NextBtn_Click;
            _cancelBtn.Click += (s, e) => Close();

            AcceptButton = _nextBtn;
            CancelButton = _cancelBtn;

            Controls.AddRange(new Control[] { bottomDivider, _backBtn, _nextBtn, _cancelBtn });
        }

        private void ShowStep(int step)
        {
            _step = step;
            _pageWelcome.Visible = (step == 0);
            _pageDest.Visible = (step == 1);
            _pageProgress.Visible = (step == 2);
            _pageFinish.Visible = (step == 3);

            if (step == 0)
            {
                _headerPanel.Visible = false;
                _pageWelcome.Top = 0;
                _pageWelcome.Height = 325;
                _backBtn.Enabled = false;
                _nextBtn.Text = "Next >";
                _nextBtn.Enabled = true;
                _cancelBtn.Enabled = true;
            }
            else if (step == 1)
            {
                _headerPanel.Visible = true;
                _hdrTitle.Text = "Select Destination Location";
                _hdrSub.Text = "Where should GameOS be installed?";
                _backBtn.Enabled = true;
                _nextBtn.Text = "Install";
                _nextBtn.Enabled = true;
                _cancelBtn.Enabled = true;
                UpdateSpaceLabel();
            }
            else if (step == 2)
            {
                _headerPanel.Visible = true;
                _hdrTitle.Text = "Installing";
                _hdrSub.Text = "Please wait while Setup installs GameOS.";
                _backBtn.Enabled = false;
                _nextBtn.Enabled = false;
                _cancelBtn.Enabled = false;
            }
            else if (step == 3)
            {
                _headerPanel.Visible = false;
                _pageFinish.Top = 0;
                _pageFinish.Height = 325;
                _backBtn.Visible = false;
                _nextBtn.Text = "Finish";
                _nextBtn.Enabled = true;
                _cancelBtn.Enabled = false;
            }
        }

        private void RefreshSystemStatus()
        {
            if (!Environment.Is64BitOperatingSystem)
            {
                _sysReadyLbl.Text = "Warning: 64-bit Windows 10 or 11 is required.";
                _sysReadyLbl.ForeColor = Color.Firebrick;
                return;
            }

            if (InstallerEngine.IsWebView2RuntimeInstalled())
            {
                _sysReadyLbl.Text = "Ready: 64-bit Windows & WebView2 Runtime detected.";
                _sysReadyLbl.ForeColor = Color.FromArgb(16, 110, 64);
            }
            else
            {
                _sysReadyLbl.Text = "Note: Setup will install WebView2 Runtime automatically if needed.";
                _sysReadyLbl.ForeColor = Color.FromArgb(146, 94, 0);
            }
        }

        private void PopulateDrives()
        {
            var items = new List<DriveChoice>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                double freeGb = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                string label = string.IsNullOrEmpty(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
                items.Add(new DriveChoice
                {
                    Display = string.Format("{0} ({1} · {2}) — {3:F1} GB free", d.RootDirectory.FullName, label, d.DriveType, freeGb),
                    InstallPath = Path.Combine(d.RootDirectory.FullName, "GameOS")
                });
            }

            _driveCombo.DataSource = items;
            _driveCombo.DisplayMember = "Display";
            _driveCombo.SelectedIndexChanged += (s, e) =>
            {
                var sel = _driveCombo.SelectedItem as DriveChoice;
                if (sel != null) _pathBox.Text = sel.InstallPath;
            };

            if (items.Count > 0)
            {
                int preferredIdx = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    if (!items[i].InstallPath.StartsWith("C:", StringComparison.OrdinalIgnoreCase))
                    {
                        preferredIdx = i;
                        break;
                    }
                }
                _driveCombo.SelectedIndex = preferredIdx;
                _pathBox.Text = items[preferredIdx].InstallPath;
            }
            else
            {
                _pathBox.Text = @"C:\GameOS";
            }
        }

        private void UpdateSpaceLabel()
        {
            try
            {
                string p = (_pathBox.Text ?? "").Trim();
                string root = Path.GetPathRoot(p);
                if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
                {
                    var di = new DriveInfo(root);
                    double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    _spaceLbl.Text = string.Format("At least 2.5 MB of free disk space is required.\r\nAvailable space on {0}: {1:F1} GB", root, freeGb);
                    return;
                }
            }
            catch { }
            _spaceLbl.Text = "At least 2.5 MB of free disk space is required.";
        }

        private async void NextBtn_Click(object sender, EventArgs e)
        {
            if (_step == 0)
            {
                ShowStep(1);
                return;
            }

            if (_step == 1)
            {
                string dest = (_pathBox.Text ?? "").Trim();
                if (string.IsNullOrEmpty(dest))
                {
                    MessageBox.Show(this, "Please select a destination folder.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (!Environment.Is64BitOperatingSystem)
                {
                    MessageBox.Show(this, "GameOS requires 64-bit Windows 10 or Windows 11.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                if (InstallerEngine.IsGameOSRunningIn(dest))
                {
                    var ans = MessageBox.Show(
                        this,
                        "GameOS is currently running from:\n" + dest + "\n\nClose it automatically and continue?",
                        Text,
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (ans != DialogResult.Yes) return;
                    InstallerEngine.StopRunningGameOSIn(dest);
                }

                ShowStep(2);
                bool createShortcut = _shortcutChk.Checked;

                var result = await Task.Run(() =>
                    InstallerEngine.Install(dest, createShortcut, true, (pct, msg) =>
                    {
                        if (!IsDisposed)
                        {
                            BeginInvoke((Action)(() =>
                            {
                                _progressBar.Value = Math.Max(0, Math.Min(100, pct));
                                _progressLbl.Text = msg;
                            }));
                        }
                    }));

                if (!result.Success)
                {
                    if (result.RequiresElevation)
                    {
                        var elev = MessageBox.Show(
                            this,
                            result.Message + "\n\nRestart Setup as Administrator to install there?",
                            Text,
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning);
                        if (elev == DialogResult.Yes)
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = Application.ExecutablePath,
                                    Verb = "runas",
                                    UseShellExecute = true
                                });
                                Close();
                                return;
                            }
                            catch { }
                        }
                    }
                    else
                    {
                        MessageBox.Show(this, result.Message, "Setup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    ShowStep(1);
                    return;
                }

                _installedDir = result.InstallDirectory;
                _installedExePath = result.ExecutablePath;
                _finishDescLbl.Text =
                    "Setup has finished installing GameOS on your drive:\r\n" +
                    _installedDir + "\r\n\r\n" +
                    "Click Finish to exit Setup.";
                ShowStep(3);
                return;
            }

            if (_step == 3)
            {
                if (_launchChk.Checked && !string.IsNullOrEmpty(_installedExePath) && File.Exists(_installedExePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _installedExePath,
                        WorkingDirectory = Path.GetDirectoryName(_installedExePath),
                        UseShellExecute = true
                    });
                }
                Close();
            }
        }

        private class DriveChoice
        {
            public string Display { get; set; }
            public string InstallPath { get; set; }
        }
    }

    public class InstallResult
    {
        public bool Success { get; set; }
        public bool RequiresElevation { get; set; }
        public string InstallDirectory { get; set; }
        public string ExecutablePath { get; set; }
        public string Message { get; set; }
    }

    public static class InstallerEngine
    {
        private const string WebView2ClientGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        private const string WebView2BootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

        public static bool IsWebView2RuntimeInstalled()
        {
            try
            {
                string[] keys = new string[]
                {
                    @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + WebView2ClientGuid,
                    @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + WebView2ClientGuid
                };

                foreach (string k in keys)
                {
                    using (var hklm = Registry.LocalMachine.OpenSubKey(k))
                    {
                        if (hklm != null && !string.IsNullOrEmpty(Convert.ToString(hklm.GetValue("pv"))))
                            return true;
                    }
                    using (var hkcu = Registry.CurrentUser.OpenSubKey(k))
                    {
                        if (hkcu != null && !string.IsNullOrEmpty(Convert.ToString(hkcu.GetValue("pv"))))
                            return true;
                    }
                }
            }
            catch { }

            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft", "EdgeWebView", "Application");
            return Directory.Exists(appDir);
        }

        public static bool IsGameOSRunningIn(string destDir)
        {
            string normDest = NormalizeDir(destDir);
            foreach (var p in Process.GetProcessesByName("GameOS"))
            {
                try
                {
                    if (p.MainModule != null &&
                        NormalizeDir(Path.GetDirectoryName(p.MainModule.FileName))
                            .Equals(normDest, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            return false;
        }

        public static void StopRunningGameOSIn(string destDir)
        {
            string normDest = NormalizeDir(destDir);
            foreach (var p in Process.GetProcessesByName("GameOS"))
            {
                try
                {
                    if (p.MainModule != null &&
                        NormalizeDir(Path.GetDirectoryName(p.MainModule.FileName))
                            .Equals(normDest, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        public static InstallResult Install(string dest, bool createShortcut, bool ensureWebView2, Action<int, string> onProgress)
        {
            try
            {
                string fullDest = Path.GetFullPath(dest);
                string normRoot = fullDest.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                if (onProgress != null) onProgress(10, "Checking destination permissions...");
                try
                {
                    Directory.CreateDirectory(fullDest);
                    string probe = Path.Combine(fullDest, ".write_probe_" + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                }
                catch (UnauthorizedAccessException)
                {
                    return new InstallResult
                    {
                        Success = false,
                        RequiresElevation = true,
                        Message = "Write permission denied for '" + fullDest + "'."
                    };
                }

                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(fullDest));
                    if (drive.IsReady && drive.AvailableFreeSpace < 25L * 1024L * 1024L)
                    {
                        return new InstallResult
                        {
                            Success = false,
                            Message = "Not enough free space on " + drive.Name + " (need at least 25 MB)."
                        };
                    }
                }
                catch { }

                if (onProgress != null) onProgress(22, "Preparing portable package...");
                string zipTemp = Path.Combine(Path.GetTempPath(), "GameOS_payload_" + Guid.NewGuid().ToString("N") + ".zip");

                try
                {
                    using (var resStream = OpenPayloadStream())
                    {
                        if (resStream == null)
                            return new InstallResult { Success = false, Message = "Embedded payload.zip resource is missing." };

                        using (var fs = File.Create(zipTemp))
                        {
                            resStream.CopyTo(fs);
                        }
                    }

                    using (var archive = ZipFile.OpenRead(zipTemp))
                    {
                        int total = Math.Max(1, archive.Entries.Count);
                        int done = 0;

                        foreach (var entry in archive.Entries)
                        {
                            done++;
                            if (string.IsNullOrEmpty(entry.Name)) continue;

                            if (entry.FullName.StartsWith("Data/", StringComparison.OrdinalIgnoreCase) ||
                                entry.FullName.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string outPath = Path.GetFullPath(Path.Combine(fullDest, entry.FullName));
                            if (!outPath.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
                                continue;

                            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                            entry.ExtractToFile(outPath, true);

                            int pct = 25 + (int)((done / (double)total) * 55.0);
                            if (onProgress != null) onProgress(pct, "Extracting " + entry.Name + "...");
                        }
                    }
                }
                finally
                {
                    try { if (File.Exists(zipTemp)) File.Delete(zipTemp); } catch { }
                }

                string cfgPath = Path.Combine(fullDest, "portable.cfg");
                File.WriteAllText(cfgPath, "PORTABLE=1" + Environment.NewLine + "UPDATED=" + DateTime.UtcNow.ToString("o"));

                string exePath = Path.Combine(fullDest, "GameOS.exe");
                if (!File.Exists(exePath))
                {
                    return new InstallResult { Success = false, Message = "Extraction completed, but GameOS.exe was not found." };
                }

                if (createShortcut)
                {
                    if (onProgress != null) onProgress(85, "Creating desktop shortcut...");
                    CreateDesktopShortcut(exePath);
                }

                if (ensureWebView2 && !IsWebView2RuntimeInstalled())
                {
                    if (onProgress != null) onProgress(90, "Setting up Microsoft Edge WebView2 Runtime...");
                    InstallWebView2Bootstrapper();
                }

                if (onProgress != null) onProgress(100, "Installation complete.");
                return new InstallResult
                {
                    Success = true,
                    InstallDirectory = fullDest,
                    ExecutablePath = exePath,
                    Message = "Installed cleanly to " + fullDest
                };
            }
            catch (Exception ex)
            {
                return new InstallResult { Success = false, Message = ex.Message };
            }
        }

        private static void InstallWebView2Bootstrapper()
        {
            string tempExe = Path.Combine(Path.GetTempPath(), "MicrosoftEdgeWebview2Setup_" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
                using (var wc = new WebClient())
                {
                    wc.DownloadFile(WebView2BootstrapperUrl, tempExe);
                }
                using (var p = Process.Start(new ProcessStartInfo
                {
                    FileName = tempExe,
                    Arguments = "/silent /install",
                    UseShellExecute = true
                }))
                {
                    if (p != null) p.WaitForExit(180000);
                }
            }
            catch { }
            finally
            {
                try { if (File.Exists(tempExe)) File.Delete(tempExe); } catch { }
            }
        }

        private static Stream OpenPayloadStream()
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
            {
                if (name.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase))
                {
                    return asm.GetManifestResourceStream(name);
                }
            }
            return null;
        }

        private static void CreateDesktopShortcut(string exePath)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string lnkPath = Path.Combine(desktop, "GameOS.lnk");
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                shortcut.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { exePath });
                shortcut.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(exePath) });
                shortcut.GetType().InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { exePath + ",0" });
                shortcut.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "GameOS" });
                shortcut.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch { }
        }

        private static string NormalizeDir(string p)
        {
            return (p ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }

            if (args != null && args.Length >= 2)
            {
                string dest = null;
                bool shortcut = true;
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].Equals("--install-to", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        dest = args[i + 1];
                    else if (args[i].Equals("--no-shortcut", StringComparison.OrdinalIgnoreCase))
                        shortcut = false;
                }

                if (!string.IsNullOrEmpty(dest))
                {
                    var res = InstallerEngine.Install(dest, shortcut, false, null);
                    Console.WriteLine((res.Success ? "OK: " : "FAIL: ") + res.Message);
                    return res.Success ? 0 : 1;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new WizardForm());
            return 0;
        }
    }
}
