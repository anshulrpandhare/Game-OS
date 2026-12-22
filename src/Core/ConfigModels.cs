using System;
using System.Collections.Generic;
using Playnite.SDK.Models;

namespace GameOS.Core
{
    public class ScanPathEntry
    {
        public string Path { get; set; }
        public string RelativeToAppDrive { get; set; }
        public string DriveVolumeSerial { get; set; }
        public bool Enabled { get; set; }
        public string Label { get; set; }

        public ScanPathEntry()
        {
            Enabled = true;
        }
    }

    public class AppConfig
    {
        public List<ScanPathEntry> ScanPaths { get; set; }
        public bool AutoDiscoverDrives { get; set; }
        public bool ScanRegistry { get; set; }
        public bool ScanSteamAndEpic { get; set; }
        public bool AutoFetchMetadata { get; set; }
        public bool OfflineOnlyMode { get; set; }
        public bool StartFullscreen { get; set; }
        public bool PlayUiSounds { get; set; }
        public string ThemeAccent { get; set; }
        public DateTime? LastScanUtc { get; set; }

        public AppConfig()
        {
            ScanPaths = new List<ScanPathEntry>();
            AutoDiscoverDrives = true;
            ScanRegistry = true;
            ScanSteamAndEpic = true;
            AutoFetchMetadata = true;
            OfflineOnlyMode = false;
            StartFullscreen = true;
            PlayUiSounds = true;
            ThemeAccent = "macos-18";
        }
    }

    public class DriveStat
    {
        public string DriveRoot { get; set; }
        public string VolumeLabel { get; set; }
        public string DriveType { get; set; }
        public bool IsAppDrive { get; set; }
        public long TotalSizeBytes { get; set; }
        public long FreeSpaceBytes { get; set; }
        public long GamesSizeBytes { get; set; }
        public int GameCount { get; set; }
    }

    public class LibraryStats
    {
        public int TotalGames { get; set; }
        public int InstalledGames { get; set; }
        public int FitGirlGames { get; set; }
        public int RunningGames { get; set; }
        public long TotalInstallSizeBytes { get; set; }
        public ulong TotalPlaytimeSeconds { get; set; }
        public ulong TotalPlayCount { get; set; }
        public string MostPlayedGameName { get; set; }
        public ulong MostPlayedSeconds { get; set; }
        public List<DriveStat> Drives { get; set; }
        public List<GamePlaySessionSummary> RecentSessions { get; set; }

        public LibraryStats()
        {
            Drives = new List<DriveStat>();
            RecentSessions = new List<GamePlaySessionSummary>();
        }
    }

    public class GamePlaySessionSummary
    {
        public Guid GameId { get; set; }
        public string GameName { get; set; }
        public DateTime StartedUtc { get; set; }
        public long DurationSeconds { get; set; }
        public string ExeUsed { get; set; }
    }

    public class ScanResult
    {
        public int AddedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int TotalScannedRoots { get; set; }
        public List<string> ScannedRoots { get; set; }
        public List<string> SkippedFolders { get; set; }
        public List<Game> NewlyAdded { get; set; }
        public long ElapsedMs { get; set; }

        public ScanResult()
        {
            ScannedRoots = new List<string>();
            SkippedFolders = new List<string>();
            NewlyAdded = new List<Game>();
        }
    }
}
