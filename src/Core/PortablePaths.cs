using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Playnite.SDK;

namespace GameOS.Core
{
    /// <summary>
    /// Portable path manager adapted from Playnite's PlaynitePaths.cs,
    /// enhanced with portable drive-letter remapping for external hard drives.
    /// </summary>
    public class PortablePaths : IPlaynitePathsAPI
    {
        public bool IsPortable { get; private set; }
        public string ApplicationPath { get; private set; }
        public string ConfigurationPath { get; private set; }
        public string ExtensionsDataPath { get; private set; }

        public string DataRootPath { get; private set; }
        public string LibraryFilePath { get; private set; }
        public string ConfigFilePath { get; private set; }
        public string CachePath { get; private set; }
        public string ArtworkCachePath { get; private set; }
        public string IconsCachePath { get; private set; }
        public string LogsPath { get; private set; }
        public string LogFilePath { get; private set; }
        public string AppDriveRoot { get; private set; }
        public string AppDriveVolumeSerial { get; private set; }

        public PortablePaths() : this(AppDomain.CurrentDomain.BaseDirectory)
        {
        }

        public PortablePaths(string baseDirectory)
        {
            ApplicationPath = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string uninstallerPath = Path.Combine(ApplicationPath, "unins000.exe");
            string portableFlag = Path.Combine(ApplicationPath, "portable.cfg");

            // Playnite convention: portable if portable.cfg exists OR no unins000.exe is present
            IsPortable = File.Exists(portableFlag) || !File.Exists(uninstallerPath);

            if (IsPortable)
            {
                DataRootPath = Path.Combine(ApplicationPath, "Data");
            }
            else
            {
                DataRootPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GameOS");
            }

            ConfigurationPath = DataRootPath;
            ExtensionsDataPath = Path.Combine(DataRootPath, "ExtensionsData");
            LibraryFilePath = Path.Combine(DataRootPath, "library.json");
            ConfigFilePath = Path.Combine(DataRootPath, "config.json");
            CachePath = Path.Combine(DataRootPath, "cache");
            ArtworkCachePath = Path.Combine(CachePath, "artwork");
            IconsCachePath = Path.Combine(CachePath, "icons");
            LogsPath = Path.Combine(DataRootPath, "logs");
            LogFilePath = Path.Combine(LogsPath, "gameos.log");

            AppDriveRoot = Path.GetPathRoot(ApplicationPath) ?? "C:\\";
            AppDriveVolumeSerial = GetVolumeSerial(AppDriveRoot);

            EnsureDirectories();
        }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(DataRootPath);
            Directory.CreateDirectory(CachePath);
            Directory.CreateDirectory(ArtworkCachePath);
            Directory.CreateDirectory(IconsCachePath);
            Directory.CreateDirectory(LogsPath);
        }

        public string MakeDriveRelativeIfSameDrive(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            try
            {
                string root = Path.GetPathRoot(fullPath);
                if (!string.IsNullOrEmpty(root) &&
                    string.Equals(root, AppDriveRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return fullPath.Substring(root.Length);
                }
            }
            catch { }
            return null;
        }

        public string ResolvePortablePath(string storedPath, string relativeToAppDrive, string volumeSerial)
        {
            if (!string.IsNullOrEmpty(storedPath) && (File.Exists(storedPath) || Directory.Exists(storedPath)))
            {
                return storedPath;
            }

            // If stored on the same portable drive and Windows assigned a new drive letter on another PC:
            if (!string.IsNullOrEmpty(relativeToAppDrive))
            {
                string candidateOnAppDrive = Path.Combine(AppDriveRoot, relativeToAppDrive);
                if (File.Exists(candidateOnAppDrive) || Directory.Exists(candidateOnAppDrive))
                {
                    return candidateOnAppDrive;
                }
            }

            // Also search mounted drives by Volume Serial if the drive letter changed
            if (!string.IsNullOrEmpty(volumeSerial) && !string.IsNullOrEmpty(storedPath))
            {
                string storedRoot = Path.GetPathRoot(storedPath);
                if (!string.IsNullOrEmpty(storedRoot) && storedPath.Length > storedRoot.Length)
                {
                    string tail = storedPath.Substring(storedRoot.Length);
                    foreach (DriveInfo drive in DriveInfo.GetDrives())
                    {
                        if (!drive.IsReady) continue;
                        string serial = GetVolumeSerial(drive.RootDirectory.FullName);
                        if (string.Equals(serial, volumeSerial, StringComparison.OrdinalIgnoreCase))
                        {
                            string remapped = Path.Combine(drive.RootDirectory.FullName, tail);
                            if (File.Exists(remapped) || Directory.Exists(remapped))
                            {
                                return remapped;
                            }
                        }
                    }
                }
            }

            return storedPath;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GetVolumeInformation(
            string rootPathName,
            StringBuilder volumeNameBuffer,
            int volumeNameSize,
            out uint volumeSerialNumber,
            out uint maximumComponentLength,
            out uint fileSystemFlags,
            StringBuilder fileSystemNameBuffer,
            int nFileSystemNameSize);

        public static string GetVolumeSerial(string rootPath)
        {
            if (string.IsNullOrEmpty(rootPath)) return "";
            try
            {
                uint serial;
                uint maxComp;
                uint flags;
                StringBuilder volName = new StringBuilder(261);
                StringBuilder fsName = new StringBuilder(261);
                if (GetVolumeInformation(rootPath, volName, volName.Capacity, out serial, out maxComp, out flags, fsName, fsName.Capacity))
                {
                    return serial.ToString("X8");
                }
            }
            catch { }
            return "";
        }
    }
}
