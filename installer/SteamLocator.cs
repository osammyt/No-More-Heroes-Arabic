using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace NmhArabicInstaller
{
    public static class SteamLocator
    {
        public static bool IsValidGameDir(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            try
            {
                return File.Exists(Path.Combine(candidate.Trim().Trim('"'), "nmh.exe"));
            }
            catch
            {
                return false;
            }
        }

        public static string FindNoMoreHeroesDir()
        {
            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCandidate(string p)
            {
                if (string.IsNullOrWhiteSpace(p)) return;
                string clean = p.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
                if (clean.Length > 0 && seen.Add(clean))
                    candidates.Add(clean);
            }

            // 1. Direct Steam App 1420290 Uninstall Registry keys
            string[] uninstallKeys =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1420290",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1420290"
            };
            foreach (string subKey in uninstallKeys)
            {
                string val = ReadRegString(RegistryHive.LocalMachine, subKey, "InstallLocation");
                AddCandidate(val);
            }

            // 2. Steam Registry -> Steam roots -> libraryfolders.vdf across all drives
            var steamRoots = new List<string>();
            var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddRoot(string r)
            {
                if (string.IsNullOrWhiteSpace(r)) return;
                string clean = r.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
                if (clean.Length > 0 && Directory.Exists(clean) && seenRoots.Add(clean))
                    steamRoots.Add(clean);
            }

            AddRoot(ReadRegString(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath"));
            string steamExe = ReadRegString(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamExe");
            if (!string.IsNullOrWhiteSpace(steamExe))
                AddRoot(Path.GetDirectoryName(steamExe.Replace('/', '\\')));
            AddRoot(ReadRegString(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
            AddRoot(ReadRegString(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"));

            var steamLibs = new List<string>();
            var seenLibs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddLib(string lib)
            {
                if (string.IsNullOrWhiteSpace(lib)) return;
                string clean = lib.Trim().Trim('"').Replace(@"\\", @"\").Replace('/', '\\').TrimEnd('\\');
                if (clean.Length > 0 && Directory.Exists(clean) && seenLibs.Add(clean))
                    steamLibs.Add(clean);
            }

            var pathRegex = new Regex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            var legacyRegex = new Regex("\"\\d+\"\\s+\"([A-Za-z]:[^\"]+)\"");
            var installDirRegex = new Regex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);

            foreach (string sr in steamRoots)
            {
                AddLib(sr);
                string[] vdfs =
                {
                    Path.Combine(sr, @"steamapps\libraryfolders.vdf"),
                    Path.Combine(sr, @"config\libraryfolders.vdf")
                };
                foreach (string vdf in vdfs)
                {
                    if (!File.Exists(vdf)) continue;
                    try
                    {
                        string content = File.ReadAllText(vdf);
                        foreach (Match m in pathRegex.Matches(content))
                            AddLib(m.Groups[1].Value);
                        foreach (Match m in legacyRegex.Matches(content))
                            AddLib(m.Groups[1].Value);
                    }
                    catch { }
                }
            }

            foreach (string lib in steamLibs)
            {
                string acf = Path.Combine(lib, @"steamapps\appmanifest_1420290.acf");
                if (File.Exists(acf))
                {
                    try
                    {
                        string acfText = File.ReadAllText(acf);
                        Match m = installDirRegex.Match(acfText);
                        if (m.Success)
                            AddCandidate(Path.Combine(lib, @"steamapps\common", m.Groups[1].Value));
                    }
                    catch { }
                }
                AddCandidate(Path.Combine(lib, @"steamapps\common\No More Heroes"));
            }

            // 3. Fallback scan across all fixed drives (C:\ to Z:\)
            string[] commonRelPaths =
            {
                @"Program Files (x86)\Steam\steamapps\common\No More Heroes",
                @"Program Files\Steam\steamapps\common\No More Heroes",
                @"Steam\steamapps\common\No More Heroes",
                @"SteamLibrary\steamapps\common\No More Heroes",
                @"Games\Steam\steamapps\common\No More Heroes",
                @"Games\SteamLibrary\steamapps\common\No More Heroes",
                @"Games\No More Heroes",
                @"No More Heroes"
            };
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    foreach (string rel in commonRelPaths)
                        AddCandidate(Path.Combine(drive.RootDirectory.FullName, rel));
                }
            }
            catch { }

            foreach (string c in candidates)
            {
                if (IsValidGameDir(c))
                    return c;
            }

            return string.Empty;
        }

        private static string ReadRegString(RegistryHive hive, string subKey, string valueName)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                    using (var key = baseKey.OpenSubKey(subKey))
                    {
                        if (key != null)
                        {
                            object v = key.GetValue(valueName);
                            if (v is string s && !string.IsNullOrWhiteSpace(s))
                                return s;
                        }
                    }
                }
                catch { }
            }
            return null;
        }
    }
}
