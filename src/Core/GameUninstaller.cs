using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Playnite.SDK.Models;

namespace GameOS.Core
{
    public class UninstallOutcome
    {
        public bool Success { get; set; }
        public bool RemovedFromLibrary { get; set; }
        public string Message { get; set; }
    }

    public class GameUninstaller
    {
        private readonly LibraryDatabase _db;

        public GameUninstaller(LibraryDatabase db)
        {
            _db = db;
        }

        /// <summary>
        /// Mode: "uninstaller" (runs unins000.exe / registry uninstaller),
        ///       "deleteFolder" (deletes install folder permanently),
        ///       "libraryOnly" (removes from GameOS library without touching disk).
        /// </summary>
        public async Task<UninstallOutcome> UninstallAsync(Guid gameId, string mode)
        {
            var game = _db.GetById(gameId);
            if (game == null)
            {
                return new UninstallOutcome { Success = false, Message = "Game not found." };
            }

            if (game.IsRunning)
            {
                return new UninstallOutcome { Success = false, Message = "Close the running game before uninstalling." };
            }

            if (string.Equals(mode, "libraryOnly", StringComparison.OrdinalIgnoreCase))
            {
                _db.RemoveGame(gameId);
                return new UninstallOutcome
                {
                    Success = true,
                    RemovedFromLibrary = true,
                    Message = game.Name + " removed from library (files kept on disk)."
                };
            }

            string installDir = !string.IsNullOrEmpty(game.ResolvedInstallDir) ? game.ResolvedInstallDir : game.InstallDirectory;

            if (string.Equals(mode, "deleteFolder", StringComparison.OrdinalIgnoreCase))
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
                        {
                            Directory.Delete(installDir, true);
                        }
                        _db.RemoveGame(gameId);
                        return new UninstallOutcome
                        {
                            Success = true,
                            RemovedFromLibrary = true,
                            Message = "Deleted folder and removed " + game.Name + "."
                        };
                    }
                    catch (Exception ex)
                    {
                        return new UninstallOutcome
                        {
                            Success = false,
                            Message = "Failed to delete folder: " + ex.Message
                        };
                    }
                });
            }

            // Default: run official uninstaller (e.g., FitGirl Inno Setup unins000.exe or Registry UninstallString)
            return await Task.Run(() =>
            {
                try
                {
                    string uninsExe = game.UninstallerPath;
                    string args = "";

                    if ((string.IsNullOrEmpty(uninsExe) || !File.Exists(uninsExe)) && !string.IsNullOrEmpty(installDir))
                    {
                        string candidate = Path.Combine(installDir, "unins000.exe");
                        if (File.Exists(candidate)) uninsExe = candidate;
                    }

                    if (string.IsNullOrEmpty(uninsExe) || !File.Exists(uninsExe))
                    {
                        if (!string.IsNullOrEmpty(game.UninstallString))
                        {
                            ParseCommandLine(game.UninstallString, out uninsExe, out args);
                        }
                    }

                    if (string.IsNullOrEmpty(uninsExe) || !File.Exists(uninsExe))
                    {
                        return new UninstallOutcome
                        {
                            Success = false,
                            Message = "No unins000.exe or system uninstaller found. Choose 'Delete Game Folder' or 'Remove from Library'."
                        };
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = uninsExe,
                        Arguments = args,
                        WorkingDirectory = Path.GetDirectoryName(uninsExe),
                        UseShellExecute = true
                    };

                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit();
                    }

                    // Check if the game's executable/folder is gone after uninstaller finished
                    string exe = !string.IsNullOrEmpty(game.ResolvedExePath) ? game.ResolvedExePath : game.SelectedExePath;
                    bool stillExists = (!string.IsNullOrEmpty(exe) && File.Exists(exe)) ||
                                       (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir) && Directory.GetFiles(installDir, "*.exe").Length > 0);

                    if (!stillExists)
                    {
                        _db.RemoveGame(gameId);
                        return new UninstallOutcome
                        {
                            Success = true,
                            RemovedFromLibrary = true,
                            Message = game.Name + " uninstalled cleanly."
                        };
                    }

                    _db.RefreshRuntimeGameStates();
                    _db.SaveLibrary();
                    return new UninstallOutcome
                    {
                        Success = true,
                        RemovedFromLibrary = false,
                        Message = "Uninstaller closed. Files still exist (uninstall may have been cancelled)."
                    };
                }
                catch (Exception ex)
                {
                    return new UninstallOutcome
                    {
                        Success = false,
                        Message = "Uninstaller error: " + ex.Message
                    };
                }
            });
        }

        private static void ParseCommandLine(string cmd, out string exe, out string args)
        {
            cmd = (cmd ?? "").Trim();
            exe = "";
            args = "";
            if (cmd.StartsWith("\""))
            {
                int endQuote = cmd.IndexOf('"', 1);
                if (endQuote > 1)
                {
                    exe = cmd.Substring(1, endQuote - 1);
                    args = cmd.Substring(endQuote + 1).Trim();
                    return;
                }
            }
            int space = cmd.IndexOf(' ');
            if (space > 0)
            {
                exe = cmd.Substring(0, space);
                args = cmd.Substring(space + 1).Trim();
            }
            else
            {
                exe = cmd;
            }
        }
    }
}
