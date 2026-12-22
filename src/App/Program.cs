using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using GameOS.Core;

namespace GameOS.App
{
    internal static class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            // Ensure bundled DLLs or native WebView2Loader.dll resolve cleanly
            SetupPortableRuntimeResolution();

            var paths = new PortablePaths();
            AppLogger.Init(paths.LogFilePath);
            AppLogger.Info("GameOS started. Portable=" + paths.IsPortable + " | Path=" + paths.ApplicationPath);

            // Optional CLI headless scan & verify mode for automated testing: GameOS.exe --scan-only
            if (args != null && args.Any(a => a.Equals("--scan-only", StringComparison.OrdinalIgnoreCase)))
            {
                var db = new LibraryDatabase(paths);
                db.Load();
                var scanner = new GameScannerEngine(paths);
                var meta = new IconAndMetadataService(paths);
                var res = scanner.ScanAll(db.Config, db);
                foreach (var g in db.Games)
                {
                    meta.EnsureLocalIconAndArtwork(g);
                    if (db.Config.AutoFetchMetadata && !db.Config.OfflineOnlyMode) meta.FetchOnlineMetadata(g, false, false);
                }
                db.SaveLibrary();
                Console.WriteLine(JsonHelper.Serialize(new
                {
                    portable = paths.IsPortable,
                    scannedRoots = res.ScannedRoots,
                    skippedFolders = res.SkippedFolders,
                    added = res.AddedCount,
                    updated = res.UpdatedCount,
                    games = db.Games.Select(g => new
                    {
                        g.Name,
                        g.Source,
                        g.SelectedExePath,
                        candidatesCount = g.CandidateExes != null ? g.CandidateExes.Count : 0,
                        g.HasUninstaller,
                        g.InstallSize
                    }).ToList()
                }));
                return 0;
            }

            string verifyDir = null;
            if (args != null)
            {
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i].Equals("--verify-ui", StringComparison.OrdinalIgnoreCase))
                        verifyDir = args[i + 1];
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(paths, verifyDir));
            return 0;
        }

        private static void SetupPortableRuntimeResolution()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string runtimeExtractDir = Path.Combine(Path.GetTempPath(), "GameOS_Runtime_v1");

            // Load managed DLLs from app folder OR embedded resources
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string simpleName = new AssemblyName(e.Name).Name + ".dll";
                string localFile = Path.Combine(baseDir, simpleName);
                if (File.Exists(localFile)) return Assembly.LoadFrom(localFile);

                var execAsm = Assembly.GetExecutingAssembly();
                foreach (string resName in execAsm.GetManifestResourceNames())
                {
                    if (resName.EndsWith(simpleName, StringComparison.OrdinalIgnoreCase))
                    {
                        using (var s = execAsm.GetManifestResourceStream(resName))
                        {
                            if (s == null) return null;
                            byte[] bytes = new byte[s.Length];
                            s.Read(bytes, 0, bytes.Length);
                            return Assembly.Load(bytes);
                        }
                    }
                }
                return null;
            };

            // Ensure native WebView2Loader.dll is available
            string localLoader = Path.Combine(baseDir, "WebView2Loader.dll");
            if (!File.Exists(localLoader))
            {
                var execAsm = Assembly.GetExecutingAssembly();
                foreach (string resName in execAsm.GetManifestResourceNames())
                {
                    if (resName.EndsWith("WebView2Loader.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(runtimeExtractDir);
                        string target = Path.Combine(runtimeExtractDir, "WebView2Loader.dll");
                        if (!File.Exists(target))
                        {
                            using (var s = execAsm.GetManifestResourceStream(resName))
                            using (var fs = File.Create(target))
                            {
                                if (s != null) s.CopyTo(fs);
                            }
                        }
                        SetDllDirectory(runtimeExtractDir);
                        break;
                    }
                }
            }
        }
    }
}
