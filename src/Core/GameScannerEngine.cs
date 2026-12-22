using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Playnite.SDK.Models;

namespace GameOS.Core
{
    public class GameScannerEngine
    {
        private readonly PortablePaths _paths;

        private static readonly string[] PrunedDirNames = new string[]
        {
            "_redist", "commonredist", "directx", "vcredist", "support",
            "temp-fitgirl", "monobleedingedge", "crashreports", "crashdumps",
            "logs", "driver_amd", "driver_intel", "driver_nvidia", "sounddata",
            "videos", "data_win32", "redist", "redistributables", "installers",
            "__installer", "easyanticheat", "battleye", "$recycle.bin",
            "system volume information", "windows", "programdata"
        };

        private static readonly Regex HardExcludedExeRegex = new Regex(
            @"(^unins\d*\.exe$|uninstall|dxwebsetup|dxsetup|vcredist|vc_redist|quicksfv|unitycrashhandler|crashhandler|crashreport|firewallinstall|gdfinstall|^pbsvc|ue4prereq|ueprereq|oalinst|physx|dotnet|ndp\d|easyanticheat_setup|battleye|repair\.exe$|^setup\.exe$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SecondaryUtilityExeRegex = new Regex(
            @"(updater|editor|config|settings|benchmark|diagnostic|modmanager|saveeditor|dedicatedserver|server\.exe$|launcher|autorun)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] CommonGameFolderNames = new string[]
        {
            "Games",
            "FitGirl Repacks",
            "FitGirl",
            "Repacks",
            "PC Games",
            "SteamLibrary\\steamapps\\common",
            "Program Files (x86)\\Steam\\steamapps\\common",
            "Program Files\\Epic Games"
        };

        public GameScannerEngine(PortablePaths paths)
        {
            _paths = paths;
        }

        public ScanResult ScanAll(AppConfig config, LibraryDatabase db)
        {
            var sw = Stopwatch.StartNew();
            var result = new ScanResult();
            var discoveredGames = new List<Game>();

            // 1. Gather Registry uninstall metadata & Desktop shortcuts for enrichment
            var uninstallEntries = config.ScanRegistry ? GetUninstallPrograms() : new List<UninstallProgram>();
            var desktopShortcuts = GetDesktopShortcuts();

            // 2. Determine roots to scan
            var rootsToScan = new List<string>();
            if (config.ScanPaths != null)
            {
                foreach (var sp in config.ScanPaths)
                {
                    if (!sp.Enabled || string.IsNullOrEmpty(sp.Path)) continue;
                    string resolved = _paths.ResolvePortablePath(sp.Path, sp.RelativeToAppDrive, sp.DriveVolumeSerial);
                    if (Directory.Exists(resolved))
                    {
                        AddUniqueRoot(rootsToScan, resolved);
                    }
                }
            }

            if (config.AutoDiscoverDrives)
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    if (!drive.IsReady) continue;
                    if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) continue;

                    foreach (string sub in CommonGameFolderNames)
                    {
                        string candidate = Path.Combine(drive.RootDirectory.FullName, sub);
                        if (Directory.Exists(candidate))
                        {
                            AddUniqueRoot(rootsToScan, candidate);
                        }
                    }

                    // If running from a removable/external hard drive, also inspect its top-level directories
                    // that aren't Windows system folders or GameOS itself
                    if (drive.DriveType == DriveType.Removable)
                    {
                        try
                        {
                            foreach (string topDir in Directory.GetDirectories(drive.RootDirectory.FullName))
                            {
                                string name = Path.GetFileName(topDir);
                                if (IsAppOrSystemFolder(name, topDir)) continue;
                                // If topDir looks like a game directly (contains executables or unins000.exe)
                                if (LooksLikeSingleGameDir(topDir))
                                {
                                    AddUniqueRoot(rootsToScan, drive.RootDirectory.FullName);
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            result.ScannedRoots.AddRange(rootsToScan);
            result.TotalScannedRoots = rootsToScan.Count;

            // 3. Scan each root folder
            foreach (string root in rootsToScan)
            {
                try
                {
                    ScanRootDirectory(root, uninstallEntries, desktopShortcuts, discoveredGames, result.SkippedFolders);
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Error scanning root: " + root, ex);
                }
            }

            // 4. Steam & Epic Storefront manifests (if enabled)
            if (config.ScanSteamAndEpic)
            {
                ScanSteamApps(discoveredGames);
                ScanEpicApps(discoveredGames);
            }

            // 5. Deduplicate discovered games by SelectedExePath / InstallDirectory + Name
            var deduped = DeduplicateGames(discoveredGames);

            int added, updated;
            db.AddOrUpdateGames(deduped, out added, out updated, result.NewlyAdded);
            result.AddedCount = added;
            result.UpdatedCount = updated;

            config.LastScanUtc = DateTime.UtcNow;
            db.SaveConfig();

            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        private void ScanRootDirectory(
            string root,
            List<UninstallProgram> uninstallEntries,
            List<Program> desktopShortcuts,
            List<Game> output,
            List<string> skippedFolders)
        {
            foreach (string gameDir in Directory.GetDirectories(root))
            {
                string folderName = Path.GetFileName(gameDir);
                if (IsAppOrSystemFolder(folderName, gameDir)) continue;
                if (IsPrunedDir(folderName)) continue;

                // Check if this folder is a multi-game bundle (like "Far Cry 3 - Duology")
                // i.e., top-level folder has no direct game EXE, OR has multiple child subfolders with their own game clusters
                var subGameClusters = DetectSubGameClusters(gameDir);
                if (subGameClusters.Count >= 2)
                {
                    string sharedUnins = FindUninstallerInDir(gameDir);
                    var sharedReg = FindMatchingUninstall(gameDir, folderName, uninstallEntries);
                    long totalDirSize = ComputeDirectorySize(gameDir);
                    long approxPerGameSize = subGameClusters.Count > 0 ? totalDirSize / subGameClusters.Count : totalDirSize;

                    foreach (string subDir in subGameClusters)
                    {
                        var g = BuildGameFromDirectory(
                            subDir,
                            Path.GetFileName(subDir),
                            uninstallEntries,
                            desktopShortcuts,
                            sharedUnins,
                            sharedReg,
                            approxPerGameSize);

                        if (g != null)
                        {
                            if (File.Exists(Path.Combine(gameDir, "unins000.exe")) || File.Exists(Path.Combine(gameDir, "_Redist", "QuickSFV.EXE")))
                            {
                                g.Source = "FitGirl Repack";
                            }
                            output.Add(g);
                        }
                    }
                    continue;
                }

                // Single game folder
                var game = BuildGameFromDirectory(gameDir, folderName, uninstallEntries, desktopShortcuts, null, null, -1);
                if (game != null)
                {
                    output.Add(game);
                }
                else
                {
                    skippedFolders.Add(gameDir + " (no launchable executable)");
                }
            }
        }

        private List<string> DetectSubGameClusters(string parentDir)
        {
            var clusters = new List<string>();
            try
            {
                // If root itself has a non-excluded primary exe (excluding FitGirl-Launcher/Play.bat), it's a single game
                var rootExes = Directory.GetFiles(parentDir, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(f => !HardExcludedExeRegex.IsMatch(Path.GetFileName(f)))
                    .Where(f => !Path.GetFileName(f).Equals("FitGirl-Launcher.exe", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (rootExes.Count > 0) return clusters;

                foreach (string child in Directory.GetDirectories(parentDir))
                {
                    string cname = Path.GetFileName(child);
                    if (IsPrunedDir(cname)) continue;
                    // Common single-game structural folders should NOT split into multiple games
                    if (cname.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                        cname.Equals("binaries", StringComparison.OrdinalIgnoreCase) ||
                        cname.Equals("engine", StringComparison.OrdinalIgnoreCase) ||
                        cname.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                        cname.Equals("dlc", StringComparison.OrdinalIgnoreCase) ||
                        cname.StartsWith("dlc_", StringComparison.OrdinalIgnoreCase) ||
                        cname.Equals("x64", StringComparison.OrdinalIgnoreCase) ||
                        cname.Equals("win64", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var childExes = CollectCandidateFiles(child, 3);
                    bool hasRealGameExe = childExes.Any(f =>
                    {
                        string fn = Path.GetFileName(f);
                        return f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                               !HardExcludedExeRegex.IsMatch(fn) &&
                               !SecondaryUtilityExeRegex.IsMatch(fn);
                    });

                    if (hasRealGameExe)
                    {
                        clusters.Add(child);
                    }
                }
            }
            catch { }

            return clusters;
        }

        private Game BuildGameFromDirectory(
            string gameDir,
            string rawFolderName,
            List<UninstallProgram> uninstallEntries,
            List<Program> desktopShortcuts,
            string fallbackUninstallerPath,
            UninstallProgram fallbackReg,
            long overrideSizeBytes)
        {
            var rawFiles = CollectCandidateFiles(gameDir, 4);
            var fitGirlInfo = ParseFitGirlMetadata(gameDir);

            // Check desktop shortcuts pointing inside this gameDir
            var matchingShortcut = desktopShortcuts.FirstOrDefault(s =>
                !string.IsNullOrEmpty(s.Path) &&
                s.Path.StartsWith(gameDir, StringComparison.OrdinalIgnoreCase));

            var candidates = ScoreAndRankExecutables(gameDir, rawFolderName, rawFiles, fitGirlInfo, matchingShortcut);
            if (candidates.Count == 0)
            {
                return null;
            }

            var best = candidates[0];
            var regEntry = fallbackReg ?? FindMatchingUninstall(gameDir, rawFolderName, uninstallEntries);
            string uninstallerPath = FindUninstallerInDir(gameDir) ?? fallbackUninstallerPath;

            bool isFitGirl = fitGirlInfo.IsFitGirl ||
                             File.Exists(Path.Combine(gameDir, "_Redist", "QuickSFV.EXE")) ||
                             (uninstallerPath != null && File.Exists(Path.Combine(Path.GetDirectoryName(uninstallerPath), "unins000.dat")));

            string cleanName = CleanGameName(
                regEntry != null && !string.IsNullOrEmpty(regEntry.DisplayName) && !rawFolderName.Contains("Blood Dragon")
                    ? regEntry.DisplayName
                    : rawFolderName);

            // For multi-game pack child (e.g. Far Cry 3 inside Far Cry 3 - Duology), prefer subfolder name
            if (!string.IsNullOrEmpty(fallbackUninstallerPath))
            {
                cleanName = CleanGameName(rawFolderName);
            }

            long sizeBytes = overrideSizeBytes >= 0 ? overrideSizeBytes : ComputeDirectorySize(gameDir);
            string driveRoot = Path.GetPathRoot(gameDir);
            string volSerial = PortablePaths.GetVolumeSerial(driveRoot);
            string relToApp = _paths.MakeDriveRelativeIfSameDrive(gameDir);

            var game = new Game
            {
                Name = cleanName,
                SortingName = cleanName,
                InstallDirectory = gameDir,
                ResolvedInstallDir = gameDir,
                RelativeToAppDrive = relToApp,
                DriveVolumeSerial = volSerial,
                SelectedExePath = best.FullPath,
                ResolvedExePath = best.FullPath,
                WorkingDirectory = Path.GetDirectoryName(best.FullPath),
                CandidateExes = candidates,
                InstallSize = sizeBytes,
                Source = isFitGirl ? "FitGirl Repack" : "Local PC",
                UninstallerPath = uninstallerPath,
                UninstallString = regEntry != null ? regEntry.UninstallString : null,
                HasUninstaller = !string.IsNullOrEmpty(uninstallerPath) || (regEntry != null && !string.IsNullOrEmpty(regEntry.UninstallString)),
                IsInstalled = true,
                DriveAvailable = true
            };

            if (regEntry != null && !string.IsNullOrEmpty(regEntry.Publisher))
            {
                game.Publishers.Add(regEntry.Publisher);
            }

            if (!string.IsNullOrEmpty(fitGirlInfo.CoverImagePath) && File.Exists(fitGirlInfo.CoverImagePath))
            {
                game.CoverImage = fitGirlInfo.CoverImagePath;
            }
            if (!string.IsNullOrEmpty(fitGirlInfo.IconPath) && File.Exists(fitGirlInfo.IconPath))
            {
                game.Icon = fitGirlInfo.IconPath;
            }

            return game;
        }

        private List<string> CollectCandidateFiles(string dir, int maxDepth, int currentDepth = 0)
        {
            var results = new List<string>();
            if (currentDepth > maxDepth) return results;

            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(file);
                    if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                        (currentDepth == 0 && Path.GetFileName(file).Equals("Play.bat", StringComparison.OrdinalIgnoreCase)))
                    {
                        results.Add(file);
                    }
                }

                if (currentDepth < maxDepth)
                {
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        string subName = Path.GetFileName(sub);
                        if (IsPrunedDir(subName)) continue;
                        if (subName.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)) continue;
                        results.AddRange(CollectCandidateFiles(sub, maxDepth, currentDepth + 1));
                    }
                }
            }
            catch { }

            return results;
        }

        private List<GameCandidateExe> ScoreAndRankExecutables(
            string gameDir,
            string folderName,
            List<string> files,
            FitGirlMetadata fgMeta,
            Program desktopShortcut)
        {
            var scored = new List<GameCandidateExe>();
            string normalizedFolder = NormalizeToken(folderName);

            bool hasUnityPlayer = File.Exists(Path.Combine(gameDir, "UnityPlayer.dll"));
            bool hasUnrealMarkers = Directory.Exists(Path.Combine(gameDir, "Engine", "Binaries"));

            foreach (string filePath in files)
            {
                string fileName = Path.GetFileName(filePath);
                if (HardExcludedExeRegex.IsMatch(fileName)) continue;

                FileInfo fi;
                try { fi = new FileInfo(filePath); }
                catch { continue; }

                string relPath = filePath.Length > gameDir.Length
                    ? filePath.Substring(gameDir.Length).TrimStart('\\', '/')
                    : fileName;

                string productName = "";
                string fileDesc = "";
                if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var fvi = FileVersionInfo.GetVersionInfo(filePath);
                        productName = fvi.ProductName != null ? fvi.ProductName.Trim() : "";
                        fileDesc = fvi.FileDescription != null ? fvi.FileDescription.Trim() : "";
                    }
                    catch { }
                }

                int score = 0;
                string category = "Primary";

                // 1. Depth preference (root or bin/ or Binaries/Win64/)
                int depth = relPath.Count(c => c == '\\' || c == '/');
                if (depth == 0) score += 25;
                else if (depth == 1) score += 18;
                else if (depth == 2 && relPath.IndexOf("Binaries", StringComparison.OrdinalIgnoreCase) >= 0) score += 22;

                // 2. Folder-name similarity (huge signal for Silksong, Far Cry 3, etc.)
                string baseNoExt = Path.GetFileNameWithoutExtension(fileName);
                string normExe = NormalizeToken(baseNoExt);
                if (normExe == normalizedFolder) score += 60;
                else if (normalizedFolder.Contains(normExe) && normExe.Length >= 4) score += 45;
                else if (normExe.Contains(normalizedFolder) && normalizedFolder.Length >= 4) score += 45;
                else
                {
                    int tokenHits = TokenOverlapScore(folderName, baseNoExt);
                    score += tokenHits * 15;
                }

                // 3. PE metadata match
                if (!string.IsNullOrEmpty(productName) && TokenOverlapScore(folderName, productName) > 0)
                {
                    score += 20;
                }

                // 4. Graphics API / 64-bit preference
                if (baseNoExt.IndexOf("d3d11", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    baseNoExt.IndexOf("dx11", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    baseNoExt.IndexOf("dx12", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    baseNoExt.IndexOf("vulkan", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 18;
                    category = baseNoExt.IndexOf("12", StringComparison.OrdinalIgnoreCase) >= 0 ? "DirectX 12" : "DirectX 11";
                }
                if (baseNoExt.IndexOf("Win64-Shipping", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    baseNoExt.EndsWith("64", StringComparison.OrdinalIgnoreCase))
                {
                    score += 15;
                }

                // 5. Engine markers
                if (hasUnityPlayer && depth == 0 && fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    score += 35;
                }
                if (hasUnrealMarkers && baseNoExt.IndexOf("Shipping", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 35;
                }

                // 6. Desktop shortcut target bonus (e.g., FitGirl-Launcher.exe when main exe is wrapped)
                if (desktopShortcut != null && string.Equals(desktopShortcut.Path, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    score += 25;
                }

                // 7. Size heuristic (small bonus for > 5MB, WITHOUT rejecting small stub EXEs like Unity/Ubisoft!)
                if (fi.Length > 5 * 1024 * 1024) score += 12;
                else if (fi.Length > 100 * 1024) score += 4;

                // 8. Secondary utilities & FitGirl-Launcher penalty (ranked below real game EXE if one exists)
                if (fileName.Equals("FitGirl-Launcher.exe", StringComparison.OrdinalIgnoreCase))
                {
                    score -= 10;
                    category = "FitGirl Launcher";
                }
                else if (fileName.Equals("Play.bat", StringComparison.OrdinalIgnoreCase))
                {
                    score -= 15;
                    category = "Batch Launcher";
                }
                else if (SecondaryUtilityExeRegex.IsMatch(fileName))
                {
                    score -= 80;
                    if (fileName.IndexOf("editor", StringComparison.OrdinalIgnoreCase) >= 0) category = "Editor";
                    else if (fileName.IndexOf("updater", StringComparison.OrdinalIgnoreCase) >= 0) category = "Updater";
                    else if (fileName.IndexOf("benchmark", StringComparison.OrdinalIgnoreCase) >= 0) category = "Benchmark";
                    else category = "Utility";
                }

                scored.Add(new GameCandidateExe
                {
                    FileName = fileName,
                    FullPath = filePath,
                    RelativePath = relPath,
                    SizeBytes = fi.Length,
                    Score = score,
                    Category = category,
                    ProductName = productName,
                    FileDescription = fileDesc,
                    Exists = true
                });
            }

            return scored.OrderByDescending(c => c.Score).ThenBy(c => c.RelativePath.Length).ToList();
        }

        private class FitGirlMetadata
        {
            public bool IsFitGirl;
            public string CoverImagePath;
            public string IconPath;
            public string PlayTarget;
        }

        private FitGirlMetadata ParseFitGirlMetadata(string gameDir)
        {
            var meta = new FitGirlMetadata();
            try
            {
                string iniPath = Path.Combine(gameDir, "FitGirl-Launcher.ini");
                if (File.Exists(iniPath))
                {
                    meta.IsFitGirl = true;
                    foreach (string line in File.ReadAllLines(iniPath))
                    {
                        if (line.StartsWith("Photo.File=", StringComparison.OrdinalIgnoreCase))
                        {
                            string val = line.Substring("Photo.File=".Length).Replace("<APP_PATH>", gameDir).Trim();
                            if (File.Exists(val)) meta.CoverImagePath = val;
                        }
                        else if (line.StartsWith("Icon.File=", StringComparison.OrdinalIgnoreCase))
                        {
                            string val = line.Substring("Icon.File=".Length).Replace("<APP_PATH>", gameDir).Trim();
                            if (File.Exists(val)) meta.IconPath = val;
                        }
                    }
                }

                if (string.IsNullOrEmpty(meta.CoverImagePath))
                {
                    string gameJpg = Path.Combine(gameDir, "game.jpg");
                    if (File.Exists(gameJpg)) meta.CoverImagePath = gameJpg;
                }
                if (string.IsNullOrEmpty(meta.IconPath))
                {
                    string iconIco = Path.Combine(gameDir, "icon.ico");
                    if (File.Exists(iconIco)) meta.IconPath = iconIco;
                }

                string playBat = Path.Combine(gameDir, "Play.bat");
                if (File.Exists(playBat))
                {
                    meta.IsFitGirl = true;
                    meta.PlayTarget = File.ReadAllText(playBat).Trim();
                }

                if (File.Exists(Path.Combine(gameDir, "unins000.exe")))
                {
                    meta.IsFitGirl = true;
                }
            }
            catch { }
            return meta;
        }

        private void ScanSteamApps(List<Game> output)
        {
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    if (!drive.IsReady) continue;
                    string[] steamRoots = new string[]
                    {
                        Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "Steam", "steamapps"),
                        Path.Combine(drive.RootDirectory.FullName, "SteamLibrary", "steamapps")
                    };

                    foreach (string steamapps in steamRoots)
                    {
                        if (!Directory.Exists(steamapps)) continue;
                        foreach (string acf in Directory.GetFiles(steamapps, "appmanifest_*.acf"))
                        {
                            try
                            {
                                string text = File.ReadAllText(acf);
                                string appId = MatchAcfField(text, "appid");
                                string name = MatchAcfField(text, "name");
                                string installDirName = MatchAcfField(text, "installdir");
                                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(installDirName)) continue;
                                if (name.IndexOf("Steamworks Common", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                                string fullInstallDir = Path.Combine(steamapps, "common", installDirName);
                                if (!Directory.Exists(fullInstallDir)) continue;

                                var files = CollectCandidateFiles(fullInstallDir, 4);
                                var candidates = ScoreAndRankExecutables(fullInstallDir, name, files, new FitGirlMetadata(), null);
                                if (candidates.Count == 0) continue;

                                int parsedId = 0;
                                int.TryParse(appId, out parsedId);

                                output.Add(new Game
                                {
                                    Name = CleanGameName(name),
                                    SortingName = CleanGameName(name),
                                    GameId = appId,
                                    SteamAppId = parsedId > 0 ? (int?)parsedId : null,
                                    InstallDirectory = fullInstallDir,
                                    ResolvedInstallDir = fullInstallDir,
                                    SelectedExePath = candidates[0].FullPath,
                                    ResolvedExePath = candidates[0].FullPath,
                                    WorkingDirectory = Path.GetDirectoryName(candidates[0].FullPath),
                                    CandidateExes = candidates,
                                    InstallSize = ComputeDirectorySize(fullInstallDir),
                                    Source = "Steam",
                                    IsInstalled = true,
                                    DriveAvailable = true
                                });
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
        }

        private void ScanEpicApps(List<Game> output)
        {
            try
            {
                string manifestDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "Epic", "EpicGamesLauncher", "Data", "Manifests");
                if (!Directory.Exists(manifestDir)) return;

                foreach (string itemFile in Directory.GetFiles(manifestDir, "*.item"))
                {
                    try
                    {
                        var dict = JsonHelper.Deserialize<Dictionary<string, object>>(File.ReadAllText(itemFile));
                        if (dict == null) continue;
                        string displayName = dict.ContainsKey("DisplayName") ? Convert.ToString(dict["DisplayName"]) : null;
                        string installLocation = dict.ContainsKey("InstallLocation") ? Convert.ToString(dict["InstallLocation"]) : null;
                        string launchExe = dict.ContainsKey("LaunchExecutable") ? Convert.ToString(dict["LaunchExecutable"]) : null;
                        if (string.IsNullOrEmpty(displayName) || string.IsNullOrEmpty(installLocation) || !Directory.Exists(installLocation)) continue;

                        var files = CollectCandidateFiles(installLocation, 4);
                        var candidates = ScoreAndRankExecutables(installLocation, displayName, files, new FitGirlMetadata(), null);
                        string primaryExe = !string.IsNullOrEmpty(launchExe) ? Path.Combine(installLocation, launchExe) : (candidates.Count > 0 ? candidates[0].FullPath : null);
                        if (string.IsNullOrEmpty(primaryExe) || !File.Exists(primaryExe)) continue;

                        output.Add(new Game
                        {
                            Name = CleanGameName(displayName),
                            SortingName = CleanGameName(displayName),
                            InstallDirectory = installLocation,
                            ResolvedInstallDir = installLocation,
                            SelectedExePath = primaryExe,
                            ResolvedExePath = primaryExe,
                            WorkingDirectory = Path.GetDirectoryName(primaryExe),
                            CandidateExes = candidates,
                            InstallSize = ComputeDirectorySize(installLocation),
                            Source = "Epic Games",
                            IsInstalled = true,
                            DriveAvailable = true
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Adapted from Playnite.Common.Programs.GetUninstallProgsFromView.
        /// </summary>
        public static List<UninstallProgram> GetUninstallPrograms()
        {
            var progs = new List<UninstallProgram>();
            if (Path.DirectorySeparatorChar == '/') return progs;
            if (Environment.Is64BitOperatingSystem)
            {
                ReadRegistryView(RegistryView.Registry64, progs);
            }
            ReadRegistryView(RegistryView.Registry32, progs);
            return progs;
        }

        private static void ReadRegistryView(RegistryView view, List<UninstallProgram> progs)
        {
            const string subKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var keyList = root.OpenSubKey(subKeyPath))
                    {
                        if (keyList == null) continue;
                        foreach (string keyName in keyList.GetSubKeyNames())
                        {
                            try
                            {
                                using (var prog = keyList.OpenSubKey(keyName))
                                {
                                    if (prog == null) continue;
                                    string displayName = Convert.ToString(prog.GetValue("DisplayName"));
                                    string installLoc = Convert.ToString(prog.GetValue("InstallLocation"));
                                    string uninst = Convert.ToString(prog.GetValue("UninstallString"));
                                    if (string.IsNullOrEmpty(displayName) && string.IsNullOrEmpty(installLoc)) continue;

                                    progs.Add(new UninstallProgram
                                    {
                                        DisplayName = displayName,
                                        DisplayIcon = Convert.ToString(prog.GetValue("DisplayIcon")),
                                        DisplayVersion = Convert.ToString(prog.GetValue("DisplayVersion")),
                                        InstallLocation = installLoc,
                                        Publisher = Convert.ToString(prog.GetValue("Publisher")),
                                        UninstallString = uninst,
                                        RegistryKeyName = keyName
                                    });
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
        }

        private List<Program> GetDesktopShortcuts()
        {
            var list = new List<Program>();
            if (Path.DirectorySeparatorChar == '/') return list;

            string[] dirs = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };

            object shell = null;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return list;
                shell = Activator.CreateInstance(shellType);
                foreach (string d in dirs)
                {
                    if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
                    foreach (string lnk in Directory.GetFiles(d, "*.lnk"))
                    {
                        try
                        {
                            object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                            string target = Convert.ToString(shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null));
                            string workDir = Convert.ToString(shortcut.GetType().InvokeMember("WorkingDirectory", BindingFlags.GetProperty, null, shortcut, null));
                            if (!string.IsNullOrEmpty(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                list.Add(new Program
                                {
                                    Name = Path.GetFileNameWithoutExtension(lnk),
                                    Path = target,
                                    WorkDir = workDir
                                });
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return list;
        }

        private static UninstallProgram FindMatchingUninstall(string gameDir, string folderName, List<UninstallProgram> entries)
        {
            string normDir = gameDir.TrimEnd('\\', '/');
            foreach (var e in entries)
            {
                if (!string.IsNullOrEmpty(e.InstallLocation))
                {
                    string eDir = e.InstallLocation.Trim().Trim('"').TrimEnd('\\', '/');
                    if (string.Equals(eDir, normDir, StringComparison.OrdinalIgnoreCase))
                    {
                        return e;
                    }
                }
            }
            return entries.FirstOrDefault(e =>
                !string.IsNullOrEmpty(e.DisplayName) &&
                !string.IsNullOrEmpty(e.UninstallString) &&
                e.UninstallString.IndexOf("unins000", StringComparison.OrdinalIgnoreCase) >= 0 &&
                TokenOverlapScore(folderName, e.DisplayName) >= 2);
        }

        private static string FindUninstallerInDir(string dir)
        {
            string unins = Path.Combine(dir, "unins000.exe");
            if (File.Exists(unins)) return unins;
            try
            {
                var found = Directory.GetFiles(dir, "unins*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (!string.IsNullOrEmpty(found)) return found;
            }
            catch { }
            return null;
        }

        private bool LooksLikeSingleGameDir(string dir)
        {
            try
            {
                if (File.Exists(Path.Combine(dir, "unins000.exe"))) return true;
                return Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                    .Any(f => !HardExcludedExeRegex.IsMatch(Path.GetFileName(f)));
            }
            catch { return false; }
        }

        private bool IsAppOrSystemFolder(string folderName, string fullPath)
        {
            if (string.Equals(fullPath.TrimEnd('\\'), _paths.ApplicationPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return true;
            if (folderName.StartsWith("$") || folderName.StartsWith(".")) return true;
            return folderName.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                   folderName.Equals("Program Files", StringComparison.OrdinalIgnoreCase) ||
                   folderName.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                   folderName.Equals("Users", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPrunedDir(string dirName)
        {
            return PrunedDirNames.Any(p => p.Equals(dirName, StringComparison.OrdinalIgnoreCase));
        }

        private static void AddUniqueRoot(List<string> list, string path)
        {
            string norm = path.TrimEnd('\\', '/');
            if (!list.Any(x => x.TrimEnd('\\', '/').Equals(norm, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(norm);
            }
        }

        private static List<Game> DeduplicateGames(List<Game> games)
        {
            var unique = new List<Game>();
            var seenExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in games)
            {
                if (string.IsNullOrEmpty(g.SelectedExePath)) continue;
                if (seenExe.Add(g.SelectedExePath))
                {
                    unique.Add(g);
                }
            }
            return unique;
        }

        public static long ComputeDirectorySize(string dir)
        {
            long size = 0;
            try
            {
                var di = new DirectoryInfo(dir);
                foreach (var fi in di.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    try { size += fi.Length; } catch { }
                }
            }
            catch { }
            return size;
        }

        public static string CleanGameName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "Unknown Game";
            string s = raw.Trim();
            s = Regex.Replace(s, @"\[[^\]]*FitGirl[^\]]*\]", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\([^\)]*FitGirl[^\)]*\)", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b(FitGirl\s*Repack|Repack|MULTi\d+|v\d+(\.\d+)+)\b", "", RegexOptions.IgnoreCase);
            s = s.Replace(" - ", ": ");
            s = Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '-', ':');
            if (s.Equals("Assassins Creed Odyssey", StringComparison.OrdinalIgnoreCase)) s = "Assassin's Creed Odyssey";
            return string.IsNullOrEmpty(s) ? raw : s;
        }

        private static string NormalizeToken(string s)
        {
            return Regex.Replace(s ?? "", @"[^a-zA-Z0-9]", "").ToLowerInvariant();
        }

        private static int TokenOverlapScore(string a, string b)
        {
            var ta = Regex.Split((a ?? "").ToLowerInvariant(), @"[^a-z0-9]+").Where(x => x.Length >= 2).Distinct().ToList();
            var tb = Regex.Split((b ?? "").ToLowerInvariant(), @"[^a-z0-9]+").Where(x => x.Length >= 2).Distinct().ToList();
            return ta.Count(x => tb.Contains(x));
        }

        private static string MatchAcfField(string acf, string key)
        {
            var m = Regex.Match(acf, "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }
    }
}
