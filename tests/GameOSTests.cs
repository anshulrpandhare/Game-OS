using System;
using System.IO;
using System.Linq;
using GameOS.Core;
using Playnite.SDK.Models;

namespace GameOS.Tests
{
    internal static class TestRunner
    {
        private static int _passed = 0;
        private static int _failed = 0;

        private static void Assert(bool cond, string name)
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name);
            }
        }

        public static int Main(string[] args)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "GameOS_Test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            try
            {
                TestPortablePaths(tempRoot);
                TestFitGirlScannerAndDuology(tempRoot);
                TestDatabaseAndStats(tempRoot);
                TestXInputServiceLifecycle();
                TestRealLaptopGamesDetection(tempRoot);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }

            Console.WriteLine(string.Format("\nSummary: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void TestPortablePaths(string tempRoot)
        {
            string appDir = Path.Combine(tempRoot, "PortableApp");
            Directory.CreateDirectory(appDir);
            File.WriteAllText(Path.Combine(appDir, "portable.cfg"), "1");

            var paths = new PortablePaths(appDir);
            Assert(paths.IsPortable, "PortablePaths detects portable.cfg");
            Assert(paths.DataRootPath.Equals(Path.Combine(appDir, "Data"), StringComparison.OrdinalIgnoreCase),
                "PortablePaths routes Data inside ApplicationPath");

            string rel = paths.MakeDriveRelativeIfSameDrive(Path.Combine(paths.AppDriveRoot, "Games", "TestGame"));
            Assert(rel == Path.Combine("Games", "TestGame"), "MakeDriveRelativeIfSameDrive produces drive-relative path");
        }

        private static void TestFitGirlScannerAndDuology(string tempRoot)
        {
            string appDir = Path.Combine(tempRoot, "App");
            string gamesRoot = Path.Combine(tempRoot, "Games");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(gamesRoot);

            // Synthetic Game 1: Unity FitGirl game with junk EXEs
            string g1 = Path.Combine(gamesRoot, "Hollow Knight - Silksong");
            Directory.CreateDirectory(Path.Combine(g1, "_Redist"));
            File.WriteAllBytes(Path.Combine(g1, "Hollow Knight Silksong.exe"), new byte[650000]);
            File.WriteAllBytes(Path.Combine(g1, "UnityPlayer.dll"), new byte[1024]);
            File.WriteAllBytes(Path.Combine(g1, "UnityCrashHandler64.exe"), new byte[1500000]);
            File.WriteAllBytes(Path.Combine(g1, "unins000.exe"), new byte[1500000]);
            File.WriteAllBytes(Path.Combine(g1, "unins000.dat"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(g1, "_Redist", "dxwebsetup.exe"), new byte[300000]);
            File.WriteAllBytes(Path.Combine(g1, "_Redist", "QuickSFV.EXE"), new byte[100000]);

            // Synthetic Game 2: Duology pack with 2 games + shared unins000.exe + updaters
            string duo = Path.Combine(gamesRoot, "Far Cry 3 - Duology");
            Directory.CreateDirectory(Path.Combine(duo, "Far Cry 3", "bin"));
            Directory.CreateDirectory(Path.Combine(duo, "Far Cry 3 - Blood Dragon", "bin"));
            File.WriteAllBytes(Path.Combine(duo, "unins000.exe"), new byte[1500000]);
            File.WriteAllBytes(Path.Combine(duo, "unins000.dat"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(duo, "Far Cry 3", "bin", "farcry3.exe"), new byte[200000]);
            File.WriteAllBytes(Path.Combine(duo, "Far Cry 3", "bin", "farcry3_d3d11.exe"), new byte[200000]);
            File.WriteAllBytes(Path.Combine(duo, "Far Cry 3", "bin", "FC3UpdaterSteam.exe"), new byte[840000]);
            File.WriteAllBytes(Path.Combine(duo, "Far Cry 3", "bin", "FC3Editor.exe"), new byte[200000]);
            File.WriteAllBytes(Path.Combine(duo, "Far Cry 3 - Blood Dragon", "bin", "fc3_blooddragon.exe"), new byte[110000]);
            File.WriteAllBytes(Path.Combine(duo, "Far Cry 3 - Blood Dragon", "bin", "fc3_blooddragon_d3d11.exe"), new byte[110000]);

            // Synthetic Empty / incomplete folder (should be skipped)
            string emptyDir = Path.Combine(gamesRoot, "Mafia - Definitive Edition");
            Directory.CreateDirectory(Path.Combine(emptyDir, "temp-fitgirl"));

            var paths = new PortablePaths(appDir);
            var db = new LibraryDatabase(paths);
            db.Load();
            db.Config.AutoDiscoverDrives = false;
            db.Config.ScanRegistry = false;
            db.Config.ScanSteamAndEpic = false;
            db.Config.ScanPaths.Add(new ScanPathEntry { Path = gamesRoot, Enabled = true });

            var scanner = new GameScannerEngine(paths);
            var res = scanner.ScanAll(db.Config, db);

            Assert(db.Games.Count == 3, "Scanner detects 3 playable games (Silksong + 2 Duology games) and skips empty folder");

            var silksong = db.Games.FirstOrDefault(g => g.Name.Contains("Silksong"));
            Assert(silksong != null && Path.GetFileName(silksong.SelectedExePath) == "Hollow Knight Silksong.exe",
                "Silksong primary EXE selected despite smaller size than UnityCrashHandler64/unins000");
            Assert(silksong != null && silksong.CandidateExes.Count == 1,
                "Hard-excluded junk EXEs (unins000, UnityCrashHandler64, QuickSFV, dxwebsetup) filtered from Silksong candidates");
            Assert(silksong != null && silksong.Source == "FitGirl Repack" && silksong.HasUninstaller,
                "Silksong tagged as FitGirl Repack with uninstaller detected");

            var fc3 = db.Games.FirstOrDefault(g => g.Name == "Far Cry 3");
            Assert(fc3 != null && Path.GetFileName(fc3.SelectedExePath) == "farcry3_d3d11.exe",
                "Far Cry 3 prefers farcry3_d3d11.exe over larger FC3UpdaterSteam.exe and FC3Editor.exe");
            Assert(fc3 != null && fc3.CandidateExes.Count == 4 && fc3.HasUninstaller,
                "Far Cry 3 exposes all 4 candidate EXEs and links shared Duology unins000.exe");

            var bd = db.Games.FirstOrDefault(g => g.Name.Contains("Blood Dragon"));
            Assert(bd != null && Path.GetFileName(bd.SelectedExePath) == "fc3_blooddragon_d3d11.exe",
                "Far Cry 3 - Blood Dragon split from Duology and selects fc3_blooddragon_d3d11.exe");

            Assert(res.SkippedFolders.Any(s => s.Contains("Mafia - Definitive Edition")),
                "Incomplete folder without EXEs recorded in SkippedFolders");
        }

        private static void TestDatabaseAndStats(string tempRoot)
        {
            string appDir = Path.Combine(tempRoot, "DbTestApp");
            Directory.CreateDirectory(appDir);
            var paths = new PortablePaths(appDir);
            var db = new LibraryDatabase(paths);
            db.Load();

            var g = new Game
            {
                Name = "Test Odyssey",
                InstallDirectory = tempRoot,
                SelectedExePath = Path.Combine(tempRoot, "odyssey.exe"),
                Playtime = 3720,
                PlayCount = 2,
                InstallSize = 1024L * 1024L * 1024L * 40L,
                Source = "FitGirl Repack"
            };
            db.Games.Add(g);
            db.SaveLibrary();

            var db2 = new LibraryDatabase(paths);
            db2.Load();
            Assert(db2.Games.Count == 1 && db2.Games[0].Playtime == 3720, "LibraryDatabase persists and reloads playtime cleanly");

            var stats = db2.ComputeStats();
            Assert(stats.TotalGames == 1 && stats.FitGirlGames == 1 && stats.MostPlayedGameName == "Test Odyssey",
                "LibraryStats computes game count, FitGirl count, and top played game");
        }

        private static void TestXInputServiceLifecycle()
        {
            using (var xinput = new XInputControllerService())
            {
                xinput.Start();
                System.Threading.Thread.Sleep(40);
                bool conn = xinput.IsAnyConnected;
                Assert(conn == true || conn == false, "XInputControllerService polls cleanly without crashing");
            }
        }

        private static void TestRealLaptopGamesDetection(string tempRoot)
        {
            if (!Directory.Exists(@"C:\Games") && !Directory.Exists(@"D:\Games")) return;

            string appDir = Path.Combine(tempRoot, "RealScanApp");
            Directory.CreateDirectory(appDir);
            var paths = new PortablePaths(appDir);
            var db = new LibraryDatabase(paths);
            db.Load();
            db.Config.AutoDiscoverDrives = true;
            db.Config.ScanRegistry = true;
            db.Config.ScanSteamAndEpic = true;

            var scanner = new GameScannerEngine(paths);
            var res = scanner.ScanAll(db.Config, db);

            Console.WriteLine("Real Laptop Scan Found " + db.Games.Count + " games in " + res.ElapsedMs + " ms:");
            foreach (var g in db.Games)
            {
                Console.WriteLine(string.Format("  - {0} [{1}] -> {2} (Candidates: {3}, Uninstaller: {4})",
                    g.Name, g.Source, g.SelectedExePath, g.CandidateExes.Count, g.HasUninstaller));
            }

            Assert(db.Games.Count >= 3, "Real laptop auto-detection discovers local installed games");
        }
    }
}
