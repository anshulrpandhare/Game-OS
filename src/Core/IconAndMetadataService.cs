using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Playnite.SDK.Models;

namespace GameOS.Core
{
    /// <summary>
    /// Offline-first icon & local game media extractor, with clean digital Steam artwork
    /// (preserving official game logos & clean square-friendly key art without DVD box borders)
    /// and 1080p/4K hero backdrop resolution upgrades.
    /// </summary>
    public class IconAndMetadataService
    {
        private readonly PortablePaths _paths;

        static IconAndMetadataService()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            }
            catch { }
        }

        public IconAndMetadataService(PortablePaths paths)
        {
            _paths = paths;
        }

        public void EnsureLocalIconAndArtwork(Game game)
        {
            try
            {
                string installDir = !string.IsNullOrEmpty(game.ResolvedInstallDir) ? game.ResolvedInstallDir : game.InstallDirectory;

                // 1. Scan local game directory for bundled artwork (works 100% offline for newly installed games!)
                if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
                {
                    if (string.IsNullOrEmpty(game.CoverImage) || !File.Exists(game.CoverImage))
                    {
                        string[] localCovers = new string[] { "cover.jpg", "cover.png", "poster.jpg", "poster.png", "folder.jpg", "game.jpg" };
                        foreach (string lc in localCovers)
                        {
                            string candidate = Path.Combine(installDir, lc);
                            if (File.Exists(candidate))
                            {
                                string dest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_cover" + Path.GetExtension(candidate));
                                File.Copy(candidate, dest, true);
                                game.CoverImage = dest;
                                break;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(game.BackgroundImage) || !File.Exists(game.BackgroundImage))
                    {
                        string[] localHeroes = new string[] { "hero.jpg", "hero.png", "background.jpg", "wallpaper.jpg", "splash.jpg", "splash.png", "splash.bmp" };
                        foreach (string lh in localHeroes)
                        {
                            string candidate = Path.Combine(installDir, lh);
                            if (File.Exists(candidate))
                            {
                                string dest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_hero" + Path.GetExtension(candidate));
                                File.Copy(candidate, dest, true);
                                game.BackgroundImage = dest;
                                break;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(game.LogoImage) || !File.Exists(game.LogoImage))
                    {
                        string candidateLogo = Path.Combine(installDir, "logo.png");
                        if (File.Exists(candidateLogo))
                        {
                            string dest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_logo.png");
                            File.Copy(candidateLogo, dest, true);
                            game.LogoImage = dest;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(game.CoverImage) && File.Exists(game.CoverImage) &&
                    !game.CoverImage.StartsWith(_paths.ArtworkCachePath, StringComparison.OrdinalIgnoreCase))
                {
                    string ext = Path.GetExtension(game.CoverImage);
                    string dest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_cover" + ext);
                    File.Copy(game.CoverImage, dest, true);
                    game.CoverImage = dest;
                }

                // 2. Extract crisp 256x256 PNG icon directly from icon.ico or SelectedExePath
                string cachedIcon = Path.Combine(_paths.IconsCachePath, game.Id.ToString("N") + ".png");
                if (!File.Exists(cachedIcon))
                {
                    if (!string.IsNullOrEmpty(game.Icon) && File.Exists(game.Icon) && game.Icon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var ico = new Icon(game.Icon, 256, 256))
                        using (var bmp = ico.ToBitmap())
                        {
                            bmp.Save(cachedIcon, ImageFormat.Png);
                            game.Icon = cachedIcon;
                        }
                    }
                    else
                    {
                        string exe = !string.IsNullOrEmpty(game.ResolvedExePath) ? game.ResolvedExePath : game.SelectedExePath;
                        if (!string.IsNullOrEmpty(exe) && File.Exists(exe) && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            if (ExtractBestExeIcon(exe, cachedIcon))
                            {
                                game.Icon = cachedIcon;
                            }
                        }
                    }
                }
                else
                {
                    game.Icon = cachedIcon;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Icon extraction failed for " + game.Name + ": " + ex.Message);
            }
        }

        public void FetchOnlineMetadata(Game game, bool forceRefresh = false, bool offlineOnly = false)
        {
            if (game == null) return;
            EnsureLocalIconAndArtwork(game);
            if (offlineOnly) return;

            bool hasCover = !string.IsNullOrEmpty(game.CoverImage) && File.Exists(game.CoverImage);
            bool hasHero = !string.IsNullOrEmpty(game.BackgroundImage) && File.Exists(game.BackgroundImage);
            bool hasLogo = !string.IsNullOrEmpty(game.LogoImage) && File.Exists(game.LogoImage);

            Size coverDim = hasCover ? GetImageSize(game.CoverImage) : Size.Empty;
            Size heroDim = hasHero ? GetImageSize(game.BackgroundImage) : Size.Empty;
            Size logoDim = hasLogo ? GetImageSize(game.LogoImage) : Size.Empty;

            bool needCoverUpgrade = forceRefresh || !hasCover || coverDim.Width < 550;
            bool needHeroUpgrade = forceRefresh || !hasHero || heroDim.Height < 1000;
            bool needLogoUpgrade = forceRefresh || !hasLogo || logoDim.Width < 400;

            if (!needCoverUpgrade && !needHeroUpgrade && !needLogoUpgrade && !string.IsNullOrEmpty(game.Description))
            {
                return;
            }

            try
            {
                var steamCovers = new List<string>();
                var steamLogos = new List<string>();
                var heroCandidates = new List<string>();
                var lbCovers = new List<string>();
                var lbLogos = new List<string>();
                var lbHeroes = new List<string>();

                // 1. Steam Official Store Assets (clean digital key art & official logos — NO retail DVD borders!)
                int? appId = game.SteamAppId;
                if (!appId.HasValue || forceRefresh)
                {
                    appId = SearchSteamAppId(game.Name);
                    if (appId.HasValue) game.SteamAppId = appId;
                }

                if (appId.HasValue)
                {
                    string idStr = appId.Value.ToString();
                    using (var wc = CreateWebClient())
                    {
                        string detailsJson = wc.DownloadString("https://store.steampowered.com/api/appdetails?appids=" + idStr + "&l=english");
                        var root = JsonHelper.Deserialize<Dictionary<string, object>>(detailsJson);
                        if (root != null && root.ContainsKey(idStr))
                        {
                            var appObj = root[idStr] as Dictionary<string, object>;
                            if (appObj != null && appObj.ContainsKey("success") && Convert.ToBoolean(appObj["success"]))
                            {
                                var data = appObj["data"] as Dictionary<string, object>;
                                if (data != null)
                                {
                                    if (data.ContainsKey("short_description"))
                                        game.Description = StripHtml(Convert.ToString(data["short_description"]));

                                    if (data.ContainsKey("developers") && data["developers"] is IEnumerable)
                                        game.Developers = ((IEnumerable)data["developers"]).Cast<object>().Select(x => Convert.ToString(x)).ToList();

                                    if (data.ContainsKey("publishers") && data["publishers"] is IEnumerable)
                                        game.Publishers = ((IEnumerable)data["publishers"]).Cast<object>().Select(x => Convert.ToString(x)).ToList();

                                    if (data.ContainsKey("genres") && data["genres"] is IEnumerable)
                                    {
                                        game.Genres = ((IEnumerable)data["genres"]).Cast<object>()
                                            .OfType<Dictionary<string, object>>()
                                            .Where(g => g.ContainsKey("description"))
                                            .Select(g => Convert.ToString(g["description"]))
                                            .ToList();
                                    }

                                    if (data.ContainsKey("release_date") && data["release_date"] is Dictionary<string, object>)
                                    {
                                        var rd = (Dictionary<string, object>)data["release_date"];
                                        if (rd.ContainsKey("date"))
                                        {
                                            var m = Regex.Match(Convert.ToString(rd["date"]), @"\b(19|20)\d{2}\b");
                                            int yr;
                                            if (m.Success && int.TryParse(m.Value, out yr)) game.ReleaseYear = yr;
                                        }
                                    }

                                    steamCovers.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + idStr + "/library_600x900_2x.jpg");
                                    steamCovers.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + idStr + "/library_600x900.jpg");

                                    steamLogos.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + idStr + "/logo_2x.png");
                                    steamLogos.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + idStr + "/logo.png");

                                    heroCandidates.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + idStr + "/library_hero_2x.jpg");
                                    if (data.ContainsKey("screenshots") && data["screenshots"] is IEnumerable)
                                    {
                                        foreach (var shot in ((IEnumerable)data["screenshots"]).Cast<object>().OfType<Dictionary<string, object>>().Take(2))
                                        {
                                            if (shot.ContainsKey("path_full"))
                                                heroCandidates.Add(Convert.ToString(shot["path_full"]));
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                // 2. LaunchBox GamesDB ONLY for 1080p/4K Fanart Heroes, or when Steam lacks a digital cover/logo
                try
                {
                    var lb = FetchLaunchBoxAssets(game.Name);
                    lbHeroes.AddRange(lb.FanartUrls);
                    lbCovers.AddRange(lb.CleanCovers);
                    lbLogos.AddRange(lb.ClearLogoUrls);
                }
                catch { }

                // Cover: prefer clean digital Steam 600x900_2x first; fallback to LaunchBox Fanart Box / Steam capsule
                if (needCoverUpgrade)
                {
                    string coverDest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_cover.jpg");
                    if (!DownloadFirstValid(steamCovers, coverDest))
                    {
                        var fallbackCovers = new List<string>(lbCovers);
                        if (appId.HasValue)
                            fallbackCovers.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + appId.Value + "/capsule_616x353.jpg");
                        if (DownloadHighestResolution(fallbackCovers, coverDest, true, 0))
                            game.CoverImage = coverDest;
                    }
                    else
                    {
                        game.CoverImage = coverDest;
                    }
                }

                // Logo: prefer official Steam logo_2x / logo FIRST (never weird fan logos); fallback to LaunchBox Clear Logo only if Steam has none
                if (needLogoUpgrade)
                {
                    string logoDest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_logo.png");
                    if (DownloadFirstValid(steamLogos, logoDest))
                    {
                        game.LogoImage = logoDest;
                    }
                    else if (DownloadFirstValid(lbLogos, logoDest))
                    {
                        game.LogoImage = logoDest;
                    }
                }

                // Hero: combine Steam 4K hero_2x + LaunchBox 1080p/4K Fanart + Steam 1080p screenshots and keep highest resolution!
                if (needHeroUpgrade)
                {
                    var allHeroes = new List<string>();
                    allHeroes.AddRange(heroCandidates.Take(1)); // library_hero_2x.jpg (4K)
                    allHeroes.AddRange(lbHeroes);                 // LaunchBox 1080p/4K Fanart Background
                    allHeroes.AddRange(heroCandidates.Skip(1)); // Steam 1920x1080 screenshots
                    if (appId.HasValue)
                        allHeroes.Add("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + appId.Value + "/library_hero.jpg");

                    string heroDest = Path.Combine(_paths.ArtworkCachePath, game.Id.ToString("N") + "_hero.jpg");
                    if (DownloadHighestResolution(allHeroes, heroDest, false, heroDim.Width * heroDim.Height))
                    {
                        game.BackgroundImage = heroDest;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Online metadata fetch failed for " + game.Name + ": " + ex.Message);
            }
        }

        private class LaunchBoxAssets
        {
            public List<string> CleanCovers = new List<string>();
            public List<string> FanartUrls = new List<string>();
            public List<string> ClearLogoUrls = new List<string>();
        }

        private LaunchBoxAssets FetchLaunchBoxAssets(string gameName)
        {
            var assets = new LaunchBoxAssets();
            string clean = Regex.Replace(gameName ?? "", @"[:'\-]+", " ");
            clean = Regex.Replace(clean, @"\s{2,}", " ").Trim();
            string searchUrl = "https://gamesdb.launchbox-app.com/games/results?id=" + Uri.EscapeDataString(clean);

            using (var wc = CreateWebClient())
            {
                string searchHtml = wc.DownloadString(searchUrl);
                var matches = Regex.Matches(searchHtml, @"/games/details/(\d+)-([a-z0-9\-]+)", RegexOptions.IgnoreCase);
                if (matches.Count == 0) return assets;

                string normTarget = NormalizeName(clean);
                string bestGameId = null;
                int bestScore = int.MinValue;

                foreach (Match m in matches)
                {
                    string gid = m.Groups[1].Value;
                    string slug = NormalizeName(m.Groups[2].Value);
                    int s = 0;
                    if (slug == normTarget) s += 1000;
                    else if (slug.Contains(normTarget)) s += 500 - Math.Abs(slug.Length - normTarget.Length);
                    else if (normTarget.Contains(slug)) s += 300;
                    if (s > bestScore)
                    {
                        bestScore = s;
                        bestGameId = gid;
                    }
                }

                if (string.IsNullOrEmpty(bestGameId)) bestGameId = matches[0].Groups[1].Value;

                string imgPageHtml = wc.DownloadString("https://gamesdb.launchbox-app.com/games/images/" + bestGameId);
                var imgMatches = Regex.Matches(
                    imgPageHtml,
                    @"href=""(https://images\.launchbox-app\.com/[^""]+)""[^>]*data-title=""([^""]+)""",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);

                foreach (Match im in imgMatches)
                {
                    string url = im.Groups[1].Value;
                    string title = im.Groups[2].Value;
                    if (title.IndexOf("Fanart - Background", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        title.EndsWith("- Background", StringComparison.OrdinalIgnoreCase))
                    {
                        if (assets.FanartUrls.Count < 3) assets.FanartUrls.Add(url);
                    }
                    else if (title.IndexOf("Clear Logo", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (assets.ClearLogoUrls.Count < 2) assets.ClearLogoUrls.Add(url);
                    }
                    else if (title.IndexOf("Box - Front - Reconstructed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             title.IndexOf("Box - Front Image (World)", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        assets.CleanCovers.Insert(0, url);
                    }
                    else if (title.IndexOf("Fanart - Box - Front", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (assets.CleanCovers.Count < 3) assets.CleanCovers.Add(url);
                    }
                }
            }

            return assets;
        }

        private static bool DownloadFirstValid(List<string> urls, string destPath)
        {
            foreach (string u in urls.Distinct())
            {
                if (string.IsNullOrEmpty(u)) continue;
                try
                {
                    using (var wc = CreateWebClient())
                    {
                        byte[] data = wc.DownloadData(u);
                        if (data != null && data.Length > 4096)
                        {
                            File.WriteAllBytes(destPath, data);
                            return true;
                        }
                    }
                }
                catch { }
            }
            return false;
        }

        private static bool DownloadHighestResolution(List<string> urls, string destPath, bool preferPortrait, int minCurrentPixels)
        {
            byte[] bestBytes = null;
            int bestPixels = minCurrentPixels;

            foreach (string u in urls.Distinct())
            {
                if (string.IsNullOrEmpty(u)) continue;
                try
                {
                    using (var wc = CreateWebClient())
                    {
                        byte[] data = wc.DownloadData(u);
                        if (data == null || data.Length < 4096) continue;

                        using (var ms = new MemoryStream(data))
                        using (var img = Image.FromStream(ms))
                        {
                            int pixels = img.Width * img.Height;
                            if (preferPortrait && img.Height > img.Width) pixels += 2000000;

                            if (pixels > bestPixels)
                            {
                                bestPixels = pixels;
                                bestBytes = data;
                                if (img.Width >= 1920 || img.Height >= 1800) break;
                            }
                        }
                    }
                }
                catch { }
            }

            if (bestBytes != null)
            {
                File.WriteAllBytes(destPath, bestBytes);
                return true;
            }
            return false;
        }

        private int? SearchSteamAppId(string gameName)
        {
            try
            {
                string query = Regex.Replace(gameName ?? "", @"[:\-]+", " ").Trim();
                string url = "https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(query) + "&l=english&cc=US";
                using (var wc = CreateWebClient())
                {
                    string json = wc.DownloadString(url);
                    var root = JsonHelper.Deserialize<Dictionary<string, object>>(json);
                    if (root != null && root.ContainsKey("items") && root["items"] is IEnumerable)
                    {
                        var items = ((IEnumerable)root["items"]).Cast<object>().OfType<Dictionary<string, object>>().ToList();
                        if (items.Count == 0) return null;

                        string normTarget = NormalizeName(query);
                        var best = items.OrderByDescending(item =>
                        {
                            string t = item.ContainsKey("name") ? Convert.ToString(item["name"]) : "";
                            string nt = NormalizeName(t);
                            if (nt == normTarget) return 1000;
                            if (nt.Contains(normTarget) || normTarget.Contains(nt)) return 500 - Math.Abs(nt.Length - normTarget.Length);
                            return 0;
                        }).FirstOrDefault();

                        if (best != null && best.ContainsKey("id"))
                        {
                            int id;
                            if (int.TryParse(Convert.ToString(best["id"]), out id)) return id;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static WebClient CreateWebClient()
        {
            var wc = new TimeoutWebClient(8000);
            wc.Encoding = System.Text.Encoding.UTF8;
            wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) GameOS/1.0";
            return wc;
        }

        private class TimeoutWebClient : WebClient
        {
            private readonly int _timeoutMs;
            public TimeoutWebClient(int timeoutMs) { _timeoutMs = timeoutMs; }
            protected override WebRequest GetWebRequest(Uri address)
            {
                var req = base.GetWebRequest(address);
                if (req != null) req.Timeout = _timeoutMs;
                return req;
            }
        }

        [DllImport("User32.dll", CharSet = CharSet.Auto)]
        private static extern uint PrivateExtractIcons(
            string szFileName, int nIconIndex, int cxIcon, int cyIcon,
            IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static bool ExtractBestExeIcon(string exePath, string destPng)
        {
            try
            {
                IntPtr[] hIcons = new IntPtr[1];
                uint[] iconIds = new uint[1];
                uint count = PrivateExtractIcons(exePath, 0, 256, 256, hIcons, iconIds, 1, 0);
                if (count > 0 && hIcons[0] != IntPtr.Zero)
                {
                    try
                    {
                        using (Icon ico = Icon.FromHandle(hIcons[0]))
                        using (Bitmap bmp = ico.ToBitmap())
                        {
                            bmp.Save(destPng, ImageFormat.Png);
                            return true;
                        }
                    }
                    finally
                    {
                        DestroyIcon(hIcons[0]);
                    }
                }

                using (Icon assoc = Icon.ExtractAssociatedIcon(exePath))
                {
                    if (assoc != null)
                    {
                        using (Bitmap bmp = assoc.ToBitmap())
                        {
                            bmp.Save(destPng, ImageFormat.Png);
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static string StripHtml(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            return Regex.Replace(WebUtility.HtmlDecode(input), "<.*?>", " ").Trim();
        }

        private static Size GetImageSize(string path)
        {
            try
            {
                using (var img = Image.FromFile(path))
                {
                    return new Size(img.Width, img.Height);
                }
            }
            catch { return Size.Empty; }
        }

        private static string NormalizeName(string s)
        {
            return Regex.Replace(s ?? "", @"[^a-zA-Z0-9]", "").ToLowerInvariant();
        }
    }
}
