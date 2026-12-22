using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Playnite.SDK.Models;

namespace GameOS.Core
{
    public class GameSessionEventArgs : EventArgs
    {
        public Guid GameId { get; set; }
        public bool IsRunning { get; set; }
        public ulong TotalPlaytime { get; set; }
        public ulong PlayCount { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Fast Win32 process & install-directory monitor (<400ms exit detection).
    /// Avoids slow WMI scans by using OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) + QueryFullProcessImageName.
    /// </summary>
    public class ProcessTracker
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private readonly LibraryDatabase _db;
        private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeMonitors =
            new ConcurrentDictionary<Guid, CancellationTokenSource>();

        public event EventHandler<GameSessionEventArgs> GameStateChanged;

        public ProcessTracker(LibraryDatabase db)
        {
            _db = db;
        }

        public bool LaunchGame(Guid gameId, out string error)
        {
            error = null;
            var game = _db.GetById(gameId);
            if (game == null)
            {
                error = "Game not found in library.";
                return false;
            }

            if (_activeMonitors.ContainsKey(gameId))
            {
                error = "Game is already running.";
                return false;
            }

            string exePath = !string.IsNullOrEmpty(game.ResolvedExePath) ? game.ResolvedExePath : game.SelectedExePath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                error = "Executable not found on disk: " + (exePath ?? "(empty)");
                return false;
            }

            string workDir = !string.IsNullOrEmpty(game.WorkingDirectory) && Directory.Exists(game.WorkingDirectory)
                ? game.WorkingDirectory
                : Path.GetDirectoryName(exePath);

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = game.LaunchArguments ?? "",
                    WorkingDirectory = workDir,
                    UseShellExecute = true
                };

                Process proc = Process.Start(psi);
                DateTime startedUtc = DateTime.UtcNow;

                game.IsRunning = true;
                game.PlayCount++;
                game.LastActivity = startedUtc;
                game.Modified = startedUtc;
                _db.SaveLibrary();

                RaiseStateChanged(game, true, null);

                var cts = new CancellationTokenSource();
                _activeMonitors[gameId] = cts;

                string installDir = !string.IsNullOrEmpty(game.ResolvedInstallDir) ? game.ResolvedInstallDir : game.InstallDirectory;
                int rootPid = proc != null ? proc.Id : 0;

                Task.Run(() => MonitorLoop(game, proc, rootPid, installDir, exePath, startedUtc, cts.Token));
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to launch " + game.Name, ex);
                error = ex.Message;
                game.IsRunning = false;
                RaiseStateChanged(game, false, error);
                return false;
            }
        }

        private void MonitorLoop(
            Game game,
            Process initialProcess,
            int rootPid,
            string installDir,
            string exePath,
            DateTime startedUtc,
            CancellationToken token)
        {
            var trackedPids = new HashSet<int>();
            if (rootPid > 0) trackedPids.Add(rootPid);

            string normInstallDir = string.IsNullOrEmpty(installDir)
                ? ""
                : installDir.TrimEnd('\\', '/') + "\\";

            // Brief initial grace period only if launched via .bat or launcher wrapper
            bool isWrapper = exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                             exePath.IndexOf("Launcher", StringComparison.OrdinalIgnoreCase) >= 0;
            if (isWrapper)
            {
                Thread.Sleep(900);
            }
            else
            {
                Thread.Sleep(250);
            }

            try
            {
                while (!token.IsCancellationRequested)
                {
                    bool anyAlive = false;

                    if (initialProcess != null)
                    {
                        try
                        {
                            if (!initialProcess.HasExited)
                            {
                                anyAlive = true;
                            }
                        }
                        catch { }
                    }

                    if (!anyAlive || !string.IsNullOrEmpty(normInstallDir))
                    {
                        var aliveIds = new HashSet<int>();
                        Process[] allProcs = null;
                        try
                        {
                            allProcs = Process.GetProcesses();
                            foreach (var p in allProcs)
                            {
                                try
                                {
                                    if (p.SessionId == 0) continue;

                                    if (trackedPids.Contains(p.Id))
                                    {
                                        if (!p.HasExited)
                                        {
                                            aliveIds.Add(p.Id);
                                            anyAlive = true;
                                        }
                                        continue;
                                    }

                                    if (!string.IsNullOrEmpty(normInstallDir))
                                    {
                                        string imgPath = FastGetProcessPath(p.Id);
                                        if (!string.IsNullOrEmpty(imgPath) &&
                                            imgPath.StartsWith(normInstallDir, StringComparison.OrdinalIgnoreCase))
                                        {
                                            string fn = Path.GetFileName(imgPath);
                                            if (fn.IndexOf("unins", StringComparison.OrdinalIgnoreCase) < 0 &&
                                                fn.IndexOf("crash", StringComparison.OrdinalIgnoreCase) < 0)
                                            {
                                                trackedPids.Add(p.Id);
                                                aliveIds.Add(p.Id);
                                                anyAlive = true;
                                            }
                                        }
                                    }
                                }
                                catch { }
                                finally
                                {
                                    p.Dispose();
                                }
                            }
                        }
                        catch { }

                        trackedPids = aliveIds;
                    }

                    if (!anyAlive) break;

                    // Fast 350ms wait so closing a game updates the UI almost immediately
                    if (initialProcess != null)
                    {
                        try { initialProcess.WaitForExit(350); }
                        catch { Thread.Sleep(350); }
                    }
                    else
                    {
                        Thread.Sleep(350);
                    }
                }
            }
            finally
            {
                if (initialProcess != null) initialProcess.Dispose();

                DateTime endedUtc = DateTime.UtcNow;
                long elapsedSec = Math.Max(1, (long)(endedUtc - startedUtc).TotalSeconds);

                game.IsRunning = false;
                game.Playtime += (ulong)elapsedSec;
                game.LastActivity = endedUtc;
                game.Modified = endedUtc;

                if (game.Sessions == null) game.Sessions = new List<PlaySession>();
                game.Sessions.Add(new PlaySession
                {
                    StartedUtc = startedUtc,
                    EndedUtc = endedUtc,
                    DurationSeconds = elapsedSec,
                    ExeUsed = Path.GetFileName(exePath)
                });

                _db.SaveLibrary();
                CancellationTokenSource removed;
                _activeMonitors.TryRemove(game.Id, out removed);

                RaiseStateChanged(game, false, null);
            }
        }

        private static string FastGetProcessPath(int pid)
        {
            IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(512);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(handle, 0, sb, ref size))
                {
                    return sb.ToString();
                }
            }
            catch { }
            finally
            {
                CloseHandle(handle);
            }
            return null;
        }

        private void RaiseStateChanged(Game game, bool running, string err)
        {
            var handler = GameStateChanged;
            if (handler != null)
            {
                handler(this, new GameSessionEventArgs
                {
                    GameId = game.Id,
                    IsRunning = running,
                    TotalPlaytime = game.Playtime,
                    PlayCount = game.PlayCount,
                    ErrorMessage = err
                });
            }
        }
    }
}
