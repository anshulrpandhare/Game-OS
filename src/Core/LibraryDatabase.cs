using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Playnite.SDK.Models;

namespace GameOS.Core
{
    public class LibraryFileModel
    {
        public int SchemaVersion { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public List<Game> Games { get; set; }

        public LibraryFileModel()
        {
            SchemaVersion = 1;
            UpdatedUtc = DateTime.UtcNow;
            Games = new List<Game>();
        }
    }

    public class LibraryDatabase
    {
        private readonly object _sync = new object();
        private readonly PortablePaths _paths;

        public List<Game> Games { get; private set; }
        public AppConfig Config { get; private set; }

        public LibraryDatabase(PortablePaths paths)
        {
            _paths = paths;
            Games = new List<Game>();
            Config = new AppConfig();
        }

        public void Load()
        {
            lock (_sync)
            {
                if (File.Exists(_paths.ConfigFilePath))
                {
                    try
                    {
                        var loadedCfg = JsonHelper.Deserialize<AppConfig>(File.ReadAllText(_paths.ConfigFilePath));
                        if (loadedCfg != null) Config = loadedCfg;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("Failed to load config.json", ex);
                    }
                }

                if (Config.ScanPaths == null) Config.ScanPaths = new List<ScanPathEntry>();
                ResolveScanPaths();

                if (File.Exists(_paths.LibraryFilePath))
                {
                    try
                    {
                        var lib = JsonHelper.Deserialize<LibraryFileModel>(File.ReadAllText(_paths.LibraryFilePath));
                        if (lib != null && lib.Games != null)
                        {
                            Games = lib.Games;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("Failed to load library.json", ex);
                    }
                }

                RefreshRuntimeGameStates();
            }
        }

        public void SaveLibrary()
        {
            lock (_sync)
            {
                var model = new LibraryFileModel
                {
                    SchemaVersion = 1,
                    UpdatedUtc = DateTime.UtcNow,
                    Games = Games
                };
                JsonHelper.WriteJsonAtomic(_paths.LibraryFilePath, model);
            }
        }

        public void SaveConfig()
        {
            lock (_sync)
            {
                JsonHelper.WriteJsonAtomic(_paths.ConfigFilePath, Config);
            }
        }

        public void ResolveScanPaths()
        {
            foreach (var sp in Config.ScanPaths)
            {
                string resolved = _paths.ResolvePortablePath(sp.Path, sp.RelativeToAppDrive, sp.DriveVolumeSerial);
                if (!string.IsNullOrEmpty(resolved))
                {
                    sp.Path = resolved;
                }
            }
        }

        public void RefreshRuntimeGameStates()
        {
            foreach (var g in Games)
            {
                if (g.CandidateExes == null) g.CandidateExes = new List<GameCandidateExe>();
                if (g.Sessions == null) g.Sessions = new List<PlaySession>();
                if (g.Genres == null) g.Genres = new List<string>();
                if (g.Developers == null) g.Developers = new List<string>();
                if (g.Publishers == null) g.Publishers = new List<string>();

                string resolvedDir = _paths.ResolvePortablePath(g.InstallDirectory, g.RelativeToAppDrive, g.DriveVolumeSerial);
                g.ResolvedInstallDir = resolvedDir;
                g.DriveAvailable = !string.IsNullOrEmpty(resolvedDir) && Directory.Exists(resolvedDir);

                if (!string.IsNullOrEmpty(g.SelectedExePath))
                {
                    string exeRel = _paths.MakeDriveRelativeIfSameDrive(g.SelectedExePath);
                    if (string.IsNullOrEmpty(exeRel) && !string.IsNullOrEmpty(g.RelativeToAppDrive) && !string.IsNullOrEmpty(g.InstallDirectory))
                    {
                        // Rebase SelectedExePath if InstallDirectory moved drive letters
                        if (g.SelectedExePath.StartsWith(g.InstallDirectory, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(resolvedDir))
                        {
                            string tail = g.SelectedExePath.Substring(g.InstallDirectory.Length).TrimStart('\\', '/');
                            g.ResolvedExePath = Path.Combine(resolvedDir, tail);
                        }
                        else
                        {
                            g.ResolvedExePath = g.SelectedExePath;
                        }
                    }
                    else
                    {
                        g.ResolvedExePath = _paths.ResolvePortablePath(g.SelectedExePath, exeRel, g.DriveVolumeSerial);
                    }
                }

                // Also update candidate exe existence for current drive state
                foreach (var c in g.CandidateExes)
                {
                    if (!string.IsNullOrEmpty(resolvedDir) && !string.IsNullOrEmpty(c.RelativePath))
                    {
                        string rebased = Path.Combine(resolvedDir, c.RelativePath);
                        if (File.Exists(rebased))
                        {
                            c.FullPath = rebased;
                            c.Exists = true;
                            continue;
                        }
                    }
                    c.Exists = !string.IsNullOrEmpty(c.FullPath) && File.Exists(c.FullPath);
                }

                g.IsInstalled = g.DriveAvailable && !string.IsNullOrEmpty(g.ResolvedExePath) && File.Exists(g.ResolvedExePath);
            }
        }

        public Game GetById(Guid id)
        {
            lock (_sync)
            {
                return Games.FirstOrDefault(g => g.Id == id);
            }
        }

        public void AddOrUpdateGames(List<Game> scanned, out int added, out int updated, List<Game> newlyAdded)
        {
            added = 0;
            updated = 0;
            lock (_sync)
            {
                foreach (var sg in scanned)
                {
                    Game existing = FindMatchingGame(sg);
                    if (existing == null)
                    {
                        Games.Add(sg);
                        newlyAdded.Add(sg);
                        added++;
                    }
                    else
                    {
                        MergeScannedGame(existing, sg);
                        updated++;
                    }
                }
                RefreshRuntimeGameStates();
            }
            SaveLibrary();
        }

        private Game FindMatchingGame(Game candidate)
        {
            string normDir = NormalizePath(candidate.InstallDirectory);
            string normExe = NormalizePath(candidate.SelectedExePath);

            foreach (var g in Games)
            {
                if (!string.IsNullOrEmpty(normExe) && string.Equals(NormalizePath(g.SelectedExePath), normExe, StringComparison.OrdinalIgnoreCase))
                {
                    return g;
                }
                if (!string.IsNullOrEmpty(normDir) && string.Equals(NormalizePath(g.InstallDirectory), normDir, StringComparison.OrdinalIgnoreCase))
                {
                    // Same folder: check if multi-game pack shares parent directory
                    if (string.Equals(g.Name, candidate.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        return g;
                    }
                    if (!string.IsNullOrEmpty(g.SelectedExePath) && candidate.CandidateExes != null &&
                        candidate.CandidateExes.Any(c => string.Equals(NormalizePath(c.FullPath), NormalizePath(g.SelectedExePath), StringComparison.OrdinalIgnoreCase)))
                    {
                        return g;
                    }
                }
            }
            return null;
        }

        private void MergeScannedGame(Game existing, Game scanned)
        {
            existing.InstallDirectory = scanned.InstallDirectory;
            existing.RelativeToAppDrive = scanned.RelativeToAppDrive ?? existing.RelativeToAppDrive;
            existing.DriveVolumeSerial = !string.IsNullOrEmpty(scanned.DriveVolumeSerial) ? scanned.DriveVolumeSerial : existing.DriveVolumeSerial;
            existing.InstallSize = scanned.InstallSize > 0 ? scanned.InstallSize : existing.InstallSize;
            existing.CandidateExes = scanned.CandidateExes ?? existing.CandidateExes;

            // Only overwrite SelectedExePath if user's chosen exe no longer exists
            if (string.IsNullOrEmpty(existing.SelectedExePath) || !File.Exists(existing.SelectedExePath))
            {
                existing.SelectedExePath = scanned.SelectedExePath;
                existing.WorkingDirectory = scanned.WorkingDirectory;
            }

            if (string.IsNullOrEmpty(existing.UninstallerPath) && !string.IsNullOrEmpty(scanned.UninstallerPath))
            {
                existing.UninstallerPath = scanned.UninstallerPath;
                existing.HasUninstaller = scanned.HasUninstaller;
            }
            if (string.IsNullOrEmpty(existing.UninstallString) && !string.IsNullOrEmpty(scanned.UninstallString))
            {
                existing.UninstallString = scanned.UninstallString;
                existing.HasUninstaller = true;
            }

            if (string.IsNullOrEmpty(existing.Icon) && !string.IsNullOrEmpty(scanned.Icon))
                existing.Icon = scanned.Icon;
            if (string.IsNullOrEmpty(existing.CoverImage) && !string.IsNullOrEmpty(scanned.CoverImage))
                existing.CoverImage = scanned.CoverImage;
            if (string.IsNullOrEmpty(existing.Source) && !string.IsNullOrEmpty(scanned.Source))
                existing.Source = scanned.Source;

            existing.Modified = DateTime.UtcNow;
        }

        public bool RemoveGame(Guid id)
        {
            bool removed;
            lock (_sync)
            {
                removed = Games.RemoveAll(g => g.Id == id) > 0;
            }
            if (removed) SaveLibrary();
            return removed;
        }

        public LibraryStats ComputeStats()
        {
            lock (_sync)
            {
                var stats = new LibraryStats
                {
                    TotalGames = Games.Count,
                    InstalledGames = Games.Count(g => g.IsInstalled),
                    FitGirlGames = Games.Count(g => string.Equals(g.Source, "FitGirl Repack", StringComparison.OrdinalIgnoreCase)),
                    RunningGames = Games.Count(g => g.IsRunning),
                    TotalInstallSizeBytes = Games.Sum(g => g.InstallSize),
                    TotalPlaytimeSeconds = (ulong)Games.Sum(g => (long)g.Playtime),
                    TotalPlayCount = (ulong)Games.Sum(g => (long)g.PlayCount)
                };

                var top = Games.OrderByDescending(g => g.Playtime).FirstOrDefault();
                if (top != null && top.Playtime > 0)
                {
                    stats.MostPlayedGameName = top.Name;
                    stats.MostPlayedSeconds = top.Playtime;
                }

                // Drive stats
                try
                {
                    foreach (DriveInfo d in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (!d.IsReady) continue;
                            if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;

                            string root = d.RootDirectory.FullName;
                            var gamesOnDrive = Games.Where(g =>
                            {
                                string p = !string.IsNullOrEmpty(g.ResolvedInstallDir) ? g.ResolvedInstallDir : g.InstallDirectory;
                                return !string.IsNullOrEmpty(p) && p.StartsWith(root, StringComparison.OrdinalIgnoreCase);
                            }).ToList();

                            stats.Drives.Add(new DriveStat
                            {
                                DriveRoot = root,
                                VolumeLabel = string.IsNullOrEmpty(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                                DriveType = d.DriveType.ToString(),
                                IsAppDrive = string.Equals(root, _paths.AppDriveRoot, StringComparison.OrdinalIgnoreCase),
                                TotalSizeBytes = d.TotalSize,
                                FreeSpaceBytes = d.AvailableFreeSpace,
                                GamesSizeBytes = gamesOnDrive.Sum(g => g.InstallSize),
                                GameCount = gamesOnDrive.Count
                            });
                        }
                        catch { }
                    }
                }
                catch { }

                stats.RecentSessions = Games
                    .SelectMany(g => (g.Sessions ?? new List<PlaySession>()).Select(s => new GamePlaySessionSummary
                    {
                        GameId = g.Id,
                        GameName = g.Name,
                        StartedUtc = s.StartedUtc,
                        DurationSeconds = s.DurationSeconds,
                        ExeUsed = s.ExeUsed
                    }))
                    .OrderByDescending(s => s.StartedUtc)
                    .Take(15)
                    .ToList();

                return stats;
            }
        }

        private static string NormalizePath(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            return p.TrimEnd('\\', '/').ToLowerInvariant();
        }
    }
}
