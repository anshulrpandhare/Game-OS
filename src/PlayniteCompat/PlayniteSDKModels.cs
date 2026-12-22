using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Playnite.SDK
{
    /// <summary>
    /// Describes paths API aligned with Playnite.SDK.IPlaynitePathsAPI.
    /// </summary>
    public interface IPlaynitePathsAPI
    {
        bool IsPortable { get; }
        string ApplicationPath { get; }
        string ConfigurationPath { get; }
        string ExtensionsDataPath { get; }
    }
}

namespace Playnite.SDK.Models
{
    public enum TrackingMode
    {
        Default = 0,
        Process = 1,
        Directory = 2,
        OriginalProcess = 3,
        ProcessName = 4
    }

    public enum GameActionType
    {
        File = 0,
        URL = 1,
        Emulator = 2,
        Script = 3
    }

    /// <summary>
    /// Playnite.SDK-compatible GameAction model.
    /// </summary>
    public class GameAction
    {
        public string Name { get; set; }
        public GameActionType Type { get; set; }
        public string Path { get; set; }
        public string Arguments { get; set; }
        public string WorkingDir { get; set; }
        public bool IsPlayAction { get; set; }
        public TrackingMode TrackingMode { get; set; }
        public string TrackingPath { get; set; }

        public GameAction()
        {
            Type = GameActionType.File;
            TrackingMode = TrackingMode.Default;
        }
    }

    /// <summary>
    /// Playnite.SDK-compatible Program entry returned by filesystem scanner.
    /// </summary>
    public class Program
    {
        public string Path { get; set; }
        public string Arguments { get; set; }
        public string Icon { get; set; }
        public int IconIndex { get; set; }
        public string WorkDir { get; set; }
        public string Name { get; set; }
        public string AppId { get; set; }
    }

    /// <summary>
    /// Playnite.SDK-compatible Windows Registry uninstall entry.
    /// </summary>
    public class UninstallProgram
    {
        public string DisplayIcon { get; set; }
        public string DisplayName { get; set; }
        public string DisplayVersion { get; set; }
        public string InstallLocation { get; set; }
        public string Publisher { get; set; }
        public string UninstallString { get; set; }
        public string URLInfoAbout { get; set; }
        public string RegistryKeyName { get; set; }
        public string Path { get; set; }
    }

    /// <summary>
    /// Candidate executable detected inside a game folder with heuristic ranking.
    /// </summary>
    public class GameCandidateExe
    {
        public string FileName { get; set; }
        public string FullPath { get; set; }
        public string RelativePath { get; set; }
        public long SizeBytes { get; set; }
        public int Score { get; set; }
        public string Category { get; set; }
        public string ProductName { get; set; }
        public string FileDescription { get; set; }
        public bool Exists { get; set; }
    }

    /// <summary>
    /// Recorded gameplay session for stats & history.
    /// </summary>
    public class PlaySession
    {
        public DateTime StartedUtc { get; set; }
        public DateTime EndedUtc { get; set; }
        public long DurationSeconds { get; set; }
        public string ExeUsed { get; set; }
    }

    /// <summary>
    /// Playnite-compatible Game model extended with FitGirl repack, multi-EXE, and portable drive support.
    /// </summary>
    public class Game
    {
        public Guid Id { get; set; }
        public string GameId { get; set; }
        public string Name { get; set; }
        public string SortingName { get; set; }
        public string Description { get; set; }
        public string InstallDirectory { get; set; }
        public string RelativeToAppDrive { get; set; }
        public string DriveVolumeSerial { get; set; }
        public string SelectedExePath { get; set; }
        public string LaunchArguments { get; set; }
        public string WorkingDirectory { get; set; }
        public List<GameCandidateExe> CandidateExes { get; set; }
        public List<GameAction> GameActions { get; set; }

        public bool IsInstalled { get; set; }
        public bool IsCustomGame { get; set; }
        public bool Favorite { get; set; }
        public bool Hidden { get; set; }
        public ulong Playtime { get; set; } // seconds, matches Playnite SDK
        public ulong PlayCount { get; set; }
        public DateTime? LastActivity { get; set; }
        public DateTime Added { get; set; }
        public DateTime Modified { get; set; }
        public long InstallSize { get; set; } // bytes

        public string Source { get; set; } // e.g. "FitGirl Repack", "Local PC", "Steam", "Epic"
        public List<string> Genres { get; set; }
        public List<string> Developers { get; set; }
        public List<string> Publishers { get; set; }
        public int? ReleaseYear { get; set; }
        public int? CriticScore { get; set; }
        public int? SteamAppId { get; set; }

        public string Icon { get; set; }
        public string CoverImage { get; set; }
        public string BackgroundImage { get; set; }
        public string LogoImage { get; set; }

        public string UninstallerPath { get; set; }
        public string UninstallString { get; set; }
        public bool HasUninstaller { get; set; }
        public List<PlaySession> Sessions { get; set; }

        // Runtime-only transient properties (recomputed on load)
        public bool IsRunning { get; set; }
        public bool DriveAvailable { get; set; }
        public string ResolvedExePath { get; set; }
        public string ResolvedInstallDir { get; set; }

        public Game()
        {
            Id = Guid.NewGuid();
            CandidateExes = new List<GameCandidateExe>();
            GameActions = new List<GameAction>();
            Genres = new List<string>();
            Developers = new List<string>();
            Publishers = new List<string>();
            Sessions = new List<PlaySession>();
            Added = DateTime.UtcNow;
            Modified = DateTime.UtcNow;
            IsInstalled = true;
            IsCustomGame = true;
            DriveAvailable = true;
        }
    }
}
