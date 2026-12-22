using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GameOS.Core;
using Playnite.SDK.Models;

namespace GameOS.App
{
    public class BridgeRequest
    {
        public string reqId { get; set; }
        public string action { get; set; }
        public Dictionary<string, object> payload { get; set; }
    }

    public class BridgeResponse
    {
        public string reqId { get; set; }
        public bool ok { get; set; }
        public object data { get; set; }
        public string error { get; set; }
    }

    public class WebBridge
    {
        private readonly PortablePaths _paths;
        private readonly LibraryDatabase _db;
        private readonly GameScannerEngine _scanner;
        private readonly IconAndMetadataService _meta;
        private readonly ProcessTracker _tracker;
        private readonly GameUninstaller _uninstaller;
        private readonly XInputControllerService _xinput;
        private readonly MainForm _form;

        public event Action<string> PushEventToUi;

        public WebBridge(
            MainForm form,
            PortablePaths paths,
            LibraryDatabase db,
            GameScannerEngine scanner,
            IconAndMetadataService meta,
            ProcessTracker tracker,
            GameUninstaller uninstaller,
            XInputControllerService xinput)
        {
            _form = form;
            _paths = paths;
            _db = db;
            _scanner = scanner;
            _meta = meta;
            _tracker = tracker;
            _uninstaller = uninstaller;
            _xinput = xinput;

            _xinput.ControllerEvent += (s, e) =>
            {
                if (e.Type == "connected")
                {
                    EmitEvent("controllerStatus", new { connected = true, index = e.ControllerIndex, backend = e.Backend });
                }
                else if (e.Type == "disconnected")
                {
                    EmitEvent("controllerStatus", new { connected = false, index = e.ControllerIndex, backend = e.Backend });
                }
                else if (e.Type == "action")
                {
                    EmitEvent("controllerAction", new { action = e.Action, index = e.ControllerIndex, backend = e.Backend });
                }
            };

            _tracker.GameStateChanged += (s, e) =>
            {
                EmitEvent("gameStateChanged", new
                {
                    gameId = e.GameId.ToString(),
                    isRunning = e.IsRunning,
                    playtime = e.TotalPlaytime,
                    playCount = e.PlayCount,
                    error = e.ErrorMessage
                });
            };
        }

        private void EmitEvent(string eventName, object payload)
        {
            var handler = PushEventToUi;
            if (handler != null)
            {
                string json = JsonHelper.Serialize(new { type = "event", name = eventName, data = payload });
                handler(json);
            }
        }

        public async Task<string> HandleMessageAsync(string rawJson)
        {
            BridgeRequest req = null;
            try
            {
                req = JsonHelper.Deserialize<BridgeRequest>(rawJson);
                if (req == null) throw new Exception("Empty request");

                object result = await DispatchAsync(req.action, req.payload ?? new Dictionary<string, object>());
                return JsonHelper.Serialize(new BridgeResponse { reqId = req.reqId, ok = true, data = result });
            }
            catch (Exception ex)
            {
                AppLogger.Error("Bridge error: " + (req != null ? req.action : "unknown"), ex);
                return JsonHelper.Serialize(new BridgeResponse
                {
                    reqId = req != null ? req.reqId : "",
                    ok = false,
                    error = ex.Message
                });
            }
        }

        private async Task<object> DispatchAsync(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "getState":
                    return BuildFullState();

                case "scanLibrary":
                    return await RunScanAsync();

                case "launchGame":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    string err;
                    bool started = _tracker.LaunchGame(id, out err);
                    if (!started) throw new Exception(err ?? "Failed to start game.");
                    _xinput.PulseVibration(0, 18000, 12000, 90);
                    return new { launched = true };
                }

                case "selectGameExe":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    string exePath = GetStr(p, "exePath");
                    var g = _db.GetById(id);
                    if (g == null) throw new Exception("Game not found.");
                    if (!File.Exists(exePath)) throw new Exception("Executable does not exist: " + exePath);

                    g.SelectedExePath = exePath;
                    g.ResolvedExePath = exePath;
                    g.WorkingDirectory = Path.GetDirectoryName(exePath);
                    g.Modified = DateTime.UtcNow;
                    _db.SaveLibrary();
                    _meta.EnsureLocalIconAndArtwork(g);
                    _db.SaveLibrary();
                    return MapGameDto(g);
                }

                case "browseGameExe":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    var g = _db.GetById(id);
                    if (g == null) throw new Exception("Game not found.");

                    string chosen = _form.InvokeFileDialog(
                        !string.IsNullOrEmpty(g.ResolvedInstallDir) ? g.ResolvedInstallDir : g.InstallDirectory,
                        "Executables (*.exe;*.bat)|*.exe;*.bat|All files (*.*)|*.*");

                    if (string.IsNullOrEmpty(chosen)) return new { cancelled = true };

                    if (g.CandidateExes == null) g.CandidateExes = new List<GameCandidateExe>();
                    if (!g.CandidateExes.Any(c => string.Equals(c.FullPath, chosen, StringComparison.OrdinalIgnoreCase)))
                    {
                        var fi = new FileInfo(chosen);
                        g.CandidateExes.Insert(0, new GameCandidateExe
                        {
                            FileName = Path.GetFileName(chosen),
                            FullPath = chosen,
                            RelativePath = Path.GetFileName(chosen),
                            SizeBytes = fi.Exists ? fi.Length : 0,
                            Score = 999,
                            Category = "Custom",
                            Exists = true
                        });
                    }
                    g.SelectedExePath = chosen;
                    g.ResolvedExePath = chosen;
                    g.WorkingDirectory = Path.GetDirectoryName(chosen);
                    g.IsInstalled = File.Exists(chosen);
                    g.Modified = DateTime.UtcNow;
                    _db.SaveLibrary();
                    return new { cancelled = false, game = MapGameDto(g) };
                }

                case "toggleFavorite":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    var g = _db.GetById(id);
                    if (g == null) throw new Exception("Game not found.");
                    g.Favorite = !g.Favorite;
                    g.Modified = DateTime.UtcNow;
                    _db.SaveLibrary();
                    return new { favorite = g.Favorite };
                }

                case "openGameFolder":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    var g = _db.GetById(id);
                    if (g == null) throw new Exception("Game not found.");
                    string dir = !string.IsNullOrEmpty(g.ResolvedInstallDir) ? g.ResolvedInstallDir : g.InstallDirectory;
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new Exception("Folder not found on disk.");
                    Process.Start("explorer.exe", dir);
                    return new { opened = true };
                }

                case "uninstallGame":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    string mode = GetStr(p, "mode") ?? "uninstaller";
                    var outcome = await _uninstaller.UninstallAsync(id, mode);
                    if (!outcome.Success) throw new Exception(outcome.Message);
                    return new
                    {
                        success = outcome.Success,
                        removed = outcome.RemovedFromLibrary,
                        message = outcome.Message,
                        state = BuildFullState()
                    };
                }

                case "fetchMetadata":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    var g = _db.GetById(id);
                    if (g == null) throw new Exception("Game not found.");
                    await Task.Run(() => _meta.FetchOnlineMetadata(g, true, _db.Config.OfflineOnlyMode));
                    _db.SaveLibrary();
                    return MapGameDto(g);
                }

                case "updateGameProperties":
                {
                    Guid id = Guid.Parse(GetStr(p, "gameId"));
                    var g = _db.GetById(id);
                    if (g == null) throw new Exception("Game not found.");
                    if (p.ContainsKey("name") && !string.IsNullOrWhiteSpace(GetStr(p, "name")))
                    {
                        g.Name = GetStr(p, "name").Trim();
                        g.SortingName = g.Name;
                    }
                    if (p.ContainsKey("launchArguments"))
                    {
                        g.LaunchArguments = GetStr(p, "launchArguments") ?? "";
                    }
                    g.Modified = DateTime.UtcNow;
                    _db.SaveLibrary();
                    return MapGameDto(g);
                }

                case "addScanPath":
                {
                    string chosen = GetStr(p, "path");
                    if (string.IsNullOrEmpty(chosen))
                    {
                        chosen = _form.InvokeFolderDialog("Select a folder containing installed games or FitGirl repacks");
                    }
                    if (string.IsNullOrEmpty(chosen)) return new { cancelled = true };

                    if (_db.Config.ScanPaths.Any(x => string.Equals(x.Path.TrimEnd('\\'), chosen.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                    {
                        return new { cancelled = false, state = BuildFullState() };
                    }

                    string root = Path.GetPathRoot(chosen);
                    _db.Config.ScanPaths.Add(new ScanPathEntry
                    {
                        Path = chosen,
                        RelativeToAppDrive = _paths.MakeDriveRelativeIfSameDrive(chosen),
                        DriveVolumeSerial = PortablePaths.GetVolumeSerial(root),
                        Enabled = true,
                        Label = Path.GetFileName(chosen.TrimEnd('\\'))
                    });
                    _db.SaveConfig();
                    return new { cancelled = false, state = BuildFullState() };
                }

                case "removeScanPath":
                {
                    string target = GetStr(p, "path");
                    _db.Config.ScanPaths.RemoveAll(x => string.Equals(x.Path, target, StringComparison.OrdinalIgnoreCase));
                    _db.SaveConfig();
                    return BuildFullState();
                }

                case "toggleScanPath":
                {
                    string target = GetStr(p, "path");
                    var item = _db.Config.ScanPaths.FirstOrDefault(x => string.Equals(x.Path, target, StringComparison.OrdinalIgnoreCase));
                    if (item != null)
                    {
                        item.Enabled = !item.Enabled;
                        _db.SaveConfig();
                    }
                    return BuildFullState();
                }

                case "updateSettings":
                {
                    if (p.ContainsKey("autoDiscoverDrives")) _db.Config.AutoDiscoverDrives = Convert.ToBoolean(p["autoDiscoverDrives"]);
                    if (p.ContainsKey("scanRegistry")) _db.Config.ScanRegistry = Convert.ToBoolean(p["scanRegistry"]);
                    if (p.ContainsKey("scanSteamAndEpic")) _db.Config.ScanSteamAndEpic = Convert.ToBoolean(p["scanSteamAndEpic"]);
                    if (p.ContainsKey("autoFetchMetadata")) _db.Config.AutoFetchMetadata = Convert.ToBoolean(p["autoFetchMetadata"]);
                    if (p.ContainsKey("offlineOnlyMode")) _db.Config.OfflineOnlyMode = Convert.ToBoolean(p["offlineOnlyMode"]);
                    if (p.ContainsKey("startFullscreen")) _db.Config.StartFullscreen = Convert.ToBoolean(p["startFullscreen"]);
                    if (p.ContainsKey("playUiSounds")) _db.Config.PlayUiSounds = Convert.ToBoolean(p["playUiSounds"]);
                    _db.SaveConfig();
                    return BuildFullState();
                }

                case "toggleFullscreen":
                    _form.ToggleFullscreen();
                    return new { fullscreen = _form.IsFullscreen };

                case "minimizeApp":
                    _form.MinimizeWindow();
                    return new { ok = true };

                case "maximizeApp":
                    _form.ToggleMaximize();
                    return new { ok = true };

                case "closeApp":
                    _form.CloseWindow();
                    return new { ok = true };

                default:
                    throw new Exception("Unknown action: " + action);
            }
        }

        public async Task<object> RunScanAsync()
        {
            var scanResult = await Task.Run(() => _scanner.ScanAll(_db.Config, _db));

            // Extract local icons immediately, then enrich artwork/metadata for any missing artwork
            await Task.Run(() =>
            {
                foreach (var g in _db.Games)
                {
                    _meta.EnsureLocalIconAndArtwork(g);
                    if (_db.Config.AutoFetchMetadata && !_db.Config.OfflineOnlyMode)
                    {
                        _meta.FetchOnlineMetadata(g, false, false);
                    }
                }
                _db.SaveLibrary();
            });

            return new
            {
                scan = new
                {
                    addedCount = scanResult.AddedCount,
                    updatedCount = scanResult.UpdatedCount,
                    totalScannedRoots = scanResult.TotalScannedRoots,
                    scannedRoots = scanResult.ScannedRoots,
                    skippedFolders = scanResult.SkippedFolders,
                    elapsedMs = scanResult.ElapsedMs
                },
                state = BuildFullState()
            };
        }

        public object BuildFullState()
        {
            _db.RefreshRuntimeGameStates();
            var stats = _db.ComputeStats();

            return new
            {
                appInfo = new
                {
                    version = "1.0.0",
                    isPortable = _paths.IsPortable,
                    appPath = _paths.ApplicationPath,
                    appDrive = _paths.AppDriveRoot,
                    dataPath = _paths.DataRootPath,
                    isFullscreen = _form.IsFullscreen,
                    controllerConnected = _xinput.IsAnyConnected
                },
                config = _db.Config,
                stats = stats,
                games = _db.Games
                    .OrderByDescending(g => g.LastActivity ?? DateTime.MinValue)
                    .ThenBy(g => g.Name)
                    .Select(MapGameDto)
                    .ToList()
            };
        }

        private object MapGameDto(Game g)
        {
            return new
            {
                id = g.Id.ToString(),
                name = g.Name,
                description = g.Description ?? "",
                installDirectory = g.ResolvedInstallDir ?? g.InstallDirectory ?? "",
                selectedExePath = g.ResolvedExePath ?? g.SelectedExePath ?? "",
                selectedExeName = !string.IsNullOrEmpty(g.ResolvedExePath) ? Path.GetFileName(g.ResolvedExePath) : (!string.IsNullOrEmpty(g.SelectedExePath) ? Path.GetFileName(g.SelectedExePath) : ""),
                candidateExes = g.CandidateExes ?? new List<GameCandidateExe>(),
                isInstalled = g.IsInstalled,
                driveAvailable = g.DriveAvailable,
                isRunning = g.IsRunning,
                favorite = g.Favorite,
                playtime = g.Playtime,
                playCount = g.PlayCount,
                lastActivity = g.LastActivity.HasValue ? g.LastActivity.Value.ToString("o") : null,
                added = g.Added.ToString("o"),
                installSize = g.InstallSize,
                source = g.Source ?? "Local PC",
                genres = g.Genres ?? new List<string>(),
                developers = g.Developers ?? new List<string>(),
                publishers = g.Publishers ?? new List<string>(),
                releaseYear = g.ReleaseYear,
                criticScore = g.CriticScore,
                steamAppId = g.SteamAppId,
                hasUninstaller = g.HasUninstaller,
                launchArguments = g.LaunchArguments ?? "",
                uninstallerPath = g.UninstallerPath ?? "",
                sessions = g.Sessions ?? new List<PlaySession>(),
                iconUrl = ToCacheUrl(g.Icon),
                coverUrl = ToCacheUrl(g.CoverImage),
                heroUrl = ToCacheUrl(g.BackgroundImage),
                logoUrl = ToCacheUrl(g.LogoImage)
            };
        }

        private string ToCacheUrl(string localPath)
        {
            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath)) return "";
            if (localPath.StartsWith(_paths.CachePath, StringComparison.OrdinalIgnoreCase))
            {
                string rel = localPath.Substring(_paths.CachePath.Length).TrimStart('\\', '/').Replace('\\', '/');
                return "https://gameos.cache/" + rel;
            }
            return "";
        }

        private static string GetStr(Dictionary<string, object> p, string key)
        {
            if (p == null || !p.ContainsKey(key) || p[key] == null) return null;
            return Convert.ToString(p[key]);
        }
    }
}
