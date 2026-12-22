(function () {
  const pending = new Map();
  let reqCounter = 0;

  function callHost(action, payload) {
    return new Promise((resolve, reject) => {
      const reqId = "r_" + (++reqCounter);
      pending.set(reqId, { resolve, reject });
      window.chrome.webview.postMessage(JSON.stringify({ reqId, action, payload: payload || {} }));
    });
  }

  window.chrome.webview.addEventListener("message", (event) => {
    let msg;
    try {
      msg = typeof event.data === "string" ? JSON.parse(event.data) : event.data;
    } catch {
      return;
    }
    if (msg && msg.type === "event") {
      handleHostEvent(msg.name, msg.data);
      return;
    }
    if (msg && msg.reqId && pending.has(msg.reqId)) {
      const p = pending.get(msg.reqId);
      pending.delete(msg.reqId);
      if (msg.ok) p.resolve(msg.data);
      else p.reject(new Error(msg.error || "Unknown error"));
    }
  });

  let state = null;
  let activeTab = "all"; // "all" | "favorites" | "recent"
  let focusedIndex = 0;
  let activeBgSlot = "A";
  let audioCtx = null;

  let inputMode = "keyboard"; // "keyboard" | "controller"
  let nativePadConnected = false;
  let browserPadConnected = false;
  let lastMouseMoveTs = 0;
  let navFocusIdx = 0;
  let runningTimers = {};
  let lastPadActionTs = 0;
  let lastPadActionName = "";

  function isControllerConnected() {
    return nativePadConnected || browserPadConnected;
  }

  function syncControllerBadge(announceChange, wasConnected) {
    const nowConnected = isControllerConnected();
    const badge = document.getElementById("padStatusBadge");
    badge.style.display = nowConnected ? "inline-flex" : "none";

    if (announceChange && nowConnected && !wasConnected) {
      setInputMode("controller");
      playSound("connect");
      showToast("Controller Connected");
    } else if (announceChange && !nowConnected && wasConnected) {
      setInputMode("keyboard");
      showToast("Controller Disconnected");
    }
  }

  function handleHostEvent(name, data) {
    if (name === "gameStateChanged" && state && state.games) {
      const g = state.games.find((x) => x.id === data.gameId);
      if (g) {
        g.isRunning = data.isRunning;
        g.playtime = data.playtime;
        g.playCount = data.playCount;
        if (data.isRunning) {
          runningTimers[g.id] = Date.now();
        } else {
          delete runningTimers[g.id];
          g.lastActivity = new Date().toISOString();
          callHost("getState").then((fresh) => {
            if (fresh) {
              state = fresh;
              render(false);
            }
          }).catch(() => {});
          showToast(g.name + " session saved");
        }
        render(false);
      }
      if (data.error) showToast(data.error);
    } else if (name === "controllerStatus") {
      const was = isControllerConnected();
      nativePadConnected = !!data.connected;
      // When native XInput/WinMM disconnects, force-clear any stale Chromium Gamepad cache too
      if (!data.connected) browserPadConnected = false;
      syncControllerBadge(true, was);
    } else if (name === "controllerAction") {
      dispatchPadAction(data.action);
    }
  }

  function dispatchPadAction(action) {
    const now = performance.now();
    if (action === lastPadActionName && now - lastPadActionTs < 105) return;
    lastPadActionTs = now;
    lastPadActionName = action;
    setInputMode("controller");
    handleNavigationAction(action);
  }

  function setInputMode(mode) {
    if (inputMode === mode && document.getElementById("bottomHints").innerHTML !== "") return;
    inputMode = mode;
    renderBottomHints();
  }

  function svgCircleGlyph(letter) {
    return `<svg class="hint-svg" width="20" height="20" viewBox="0 0 20 20">
      <circle cx="10" cy="10" r="8.75" fill="rgba(255,255,255,0.12)" stroke="rgba(255,255,255,0.24)" stroke-width="1"/>
      <text x="10" y="10.6" fill="rgba(255,255,255,0.92)" font-size="10" font-weight="600" font-family="inherit" text-anchor="middle" dominant-baseline="central">${letter}</text>
    </svg>`;
  }

  function svgKeycapGlyph(label, width) {
    const w = width || 22;
    return `<svg class="hint-svg" width="${w}" height="20" viewBox="0 0 ${w} 20">
      <rect x="0.5" y="0.5" width="${w - 1}" height="19" rx="5.5" fill="rgba(255,255,255,0.10)" stroke="rgba(255,255,255,0.22)" stroke-width="1"/>
      <text x="${w / 2}" y="10.6" fill="rgba(255,255,255,0.92)" font-size="10" font-weight="500" font-family="inherit" text-anchor="middle" dominant-baseline="central">${label}</text>
    </svg>`;
  }

  function svgDpadGlyph() {
    return `<svg class="hint-svg" width="20" height="20" viewBox="0 0 20 20">
      <path d="M8 2.5h4v4.5h4.5v4H12v4.5H8V11H3.5V7H8V2.5z" fill="rgba(255,255,255,0.14)" stroke="rgba(255,255,255,0.28)" stroke-width="1" stroke-linejoin="round"/>
    </svg>`;
  }

  function renderBottomHints() {
    const el = document.getElementById("bottomHints");
    if (inputMode === "controller") {
      el.innerHTML = `
        <span class="hint-chip">${svgCircleGlyph("A")}<span class="hint-label">Play</span></span>
        <span class="hint-chip">${svgDpadGlyph()}<span class="hint-label">Browse</span></span>
        <span class="hint-chip">${svgCircleGlyph("X")}<span class="hint-label">Options</span></span>
        <span class="hint-chip">${svgCircleGlyph("Y")}<span class="hint-label">Search</span></span>
        <span class="hint-chip">${svgCircleGlyph("B")}<span class="hint-label">Back</span></span>
      `;
    } else {
      el.innerHTML = `
        <span class="hint-chip">${svgKeycapGlyph("Enter", 38)}<span class="hint-label">Play</span></span>
        <span class="hint-chip">${svgKeycapGlyph("&#x2190; &#x2192;", 36)}<span class="hint-label">Browse</span></span>
        <span class="hint-chip">${svgKeycapGlyph("M", 22)}<span class="hint-label">Options</span></span>
        <span class="hint-chip">${svgKeycapGlyph("/", 20)}<span class="hint-label">Search</span></span>
        <span class="hint-chip">${svgKeycapGlyph("F11", 28)}<span class="hint-label">Screen</span></span>
      `;
    }
  }

  function playSound(kind) {
    if (!state || !state.config || !state.config.PlayUiSounds) return;
    try {
      if (!audioCtx) audioCtx = new (window.AudioContext || window.webkitAudioContext)();
      if (audioCtx.state === "suspended") audioCtx.resume();
      const t = audioCtx.currentTime;

      const tone = (f1, f2, dur, vol, type, delay) => {
        const osc = audioCtx.createOscillator();
        const gain = audioCtx.createGain();
        osc.type = type || "sine";
        osc.connect(gain);
        gain.connect(audioCtx.destination);
        const start = t + (delay || 0);
        osc.frequency.setValueAtTime(f1, start);
        if (f2 !== f1) osc.frequency.exponentialRampToValueAtTime(f2, start + dur);
        gain.gain.setValueAtTime(0.001, start);
        gain.gain.linearRampToValueAtTime(vol, start + 0.008);
        gain.gain.exponentialRampToValueAtTime(0.0005, start + dur);
        osc.start(start);
        osc.stop(start + dur + 0.01);
      };

      if (kind === "move") tone(560, 680, 0.055, 0.025, "sine", 0);
      else if (kind === "open") tone(480, 640, 0.08, 0.026, "sine", 0);
      else if (kind === "back") tone(520, 380, 0.075, 0.022, "sine", 0);
      else if (kind === "connect") {
        tone(523.25, 523.25, 0.10, 0.028, "sine", 0);
        tone(659.25, 659.25, 0.14, 0.028, "sine", 0.07);
      } else if (kind === "launch") {
        tone(392.0, 392.0, 0.22, 0.032, "triangle", 0);
        tone(523.25, 523.25, 0.24, 0.028, "sine", 0.05);
        tone(783.99, 783.99, 0.30, 0.025, "sine", 0.11);
      }
    } catch { }
  }

  function showToast(text) {
    const el = document.createElement("div");
    el.className = "toast";
    el.textContent = text;
    document.getElementById("toastWrap").appendChild(el);
    setTimeout(() => el.remove(), 3000);
  }

  function formatPlaytime(sec) {
    if (!sec || sec <= 0) return "0m";
    const mins = Math.floor(sec / 60);
    const hrs = Math.floor(mins / 60);
    if (hrs > 0) return hrs + "h " + (mins % 60) + "m";
    if (mins > 0) return mins + "m";
    return sec + "s";
  }

  function formatTimerMmSs(ms) {
    const s = Math.max(0, Math.floor(ms / 1000));
    const m = Math.floor(s / 60);
    const r = s % 60;
    return String(m).padStart(2, "0") + ":" + String(r).padStart(2, "0");
  }

  function formatLastPlayed(iso) {
    if (!iso) return "Never";
    const d = new Date(iso);
    if (isNaN(d.getTime())) return "Never";
    if (d.toDateString() === new Date().toDateString()) return "Today";
    return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
  }

  function formatBytes(bytes) {
    if (!bytes || bytes <= 0) return "0 MB";
    const gb = bytes / (1024 * 1024 * 1024);
    if (gb >= 1) return gb.toFixed(1) + " GB";
    return (bytes / (1024 * 1024)).toFixed(0) + " MB";
  }

  function cleanSubtitle(desc) {
    if (!desc) return "";
    const trimmed = desc.replace(/\s+/g, " ").trim();
    const dot = trimmed.indexOf(". ");
    if (dot > 20 && dot < 110) return trimmed.slice(0, dot + 1);
    if (trimmed.length <= 105) return trimmed;
    return trimmed.slice(0, 100).trim() + "...";
  }

  function updateClockAndLiveTimer() {
    const now = new Date();
    document.getElementById("dateLabel").textContent = now.toLocaleDateString(undefined, {
      weekday: "short",
      month: "short",
      day: "numeric",
    });
    document.getElementById("clock").textContent = now.toLocaleTimeString([], {
      hour: "numeric",
      minute: "2-digit",
    });

    const g = getFocusedGame();
    if (g && g.isRunning && runningTimers[g.id]) {
      document.getElementById("btnPlayText").textContent =
        "Playing · " + formatTimerMmSs(Date.now() - runningTimers[g.id]);
    }
  }

  function getVisibleGames() {
    const all = (state && state.games ? state.games : []).slice();
    all.sort((a, b) => {
      if (!!a.favorite !== !!b.favorite) return a.favorite ? -1 : 1;
      return 0;
    });

    if (activeTab === "favorites") {
      return all.filter((g) => g.favorite);
    }
    if (activeTab === "recent") {
      return all
        .filter((g) => !!g.lastActivity)
        .sort((a, b) => new Date(b.lastActivity) - new Date(a.lastActivity));
    }
    return all;
  }

  function getFocusedGame() {
    const games = getVisibleGames();
    if (games.length === 0) return null;
    if (focusedIndex >= games.length) focusedIndex = 0;
    return games[focusedIndex];
  }

  function setBackdrop(url) {
    const a = document.getElementById("bgA");
    const b = document.getElementById("bgB");
    const inc = activeBgSlot === "A" ? b : a;
    const out = activeBgSlot === "A" ? a : b;

    if (url) {
      inc.style.backgroundImage = `url("${url}")`;
    } else {
      inc.style.backgroundImage =
        "radial-gradient(circle at 74% 30%, rgba(10, 132, 255, 0.34), rgba(5, 7, 12, 0.98) 72%)";
    }
    inc.classList.add("active");
    out.classList.remove("active");
    activeBgSlot = activeBgSlot === "A" ? "B" : "A";
  }

  function render(animateHero) {
    if (!state) return;

    const games = getVisibleGames();
    const ribbon = document.getElementById("ribbon");
    ribbon.innerHTML = "";

    if (games.length === 0) {
      document.getElementById("emptyState").style.display = "block";
      document.getElementById("heroStage").style.display = "none";
      document.getElementById("heroActionsRow").style.visibility = "hidden";
      document.getElementById("emptyTitle").textContent =
        activeTab === "favorites" ? "No favorites yet" : activeTab === "recent" ? "No recent sessions" : "No games found";
      document.getElementById("emptyDesc").textContent =
        activeTab === "favorites"
          ? "Add any game to Favorites from the ••• menu."
          : activeTab === "recent"
          ? "Launch a game from Games to see your recent history here."
          : "Connect your hard drive or add a folder in Settings.";
      document.getElementById("emptyActions").style.display = activeTab === "all" ? "flex" : "none";
      setBackdrop("");
      return;
    }

    document.getElementById("emptyState").style.display = "none";
    document.getElementById("heroStage").style.display = "block";
    document.getElementById("heroActionsRow").style.visibility = "visible";

    games.forEach((g, idx) => {
      const isFocused = idx === focusedIndex;
      const isLast = idx === games.length - 1;
      const wrap = document.createElement("div");
      wrap.className = "tile-wrap" + (isFocused ? " focused" : "") + (isLast ? " last-tile" : "");

      const tile = document.createElement("div");
      tile.className = "tile";
      const thumb = g.coverUrl || g.heroUrl;
      if (thumb) {
        tile.innerHTML = `<img src="${thumb}" alt="" /><div class="tile-sheen"></div>`;
      } else {
        tile.innerHTML = `<div class="tile-fallback">${g.iconUrl ? `<img src="${g.iconUrl}" alt="" />` : ""}<span>${escapeHtml(g.name)}</span></div><div class="tile-sheen"></div>`;
      }
      if (g.isRunning) tile.innerHTML += `<span class="tile-running-dot"></span>`;
      if (g.favorite) tile.innerHTML += `<span class="tile-fav-dot">&#x2605;</span>`;

      tile.addEventListener("mousemove", (ev) => {
        const rect = tile.getBoundingClientRect();
        const x = ((ev.clientX - rect.left) / rect.width) * 100;
        const y = ((ev.clientY - rect.top) / rect.height) * 100;
        tile.style.setProperty("--mx", x.toFixed(1) + "%");
        tile.style.setProperty("--my", y.toFixed(1) + "%");
      });

      wrap.appendChild(tile);

      if (isFocused) {
        const lbl = document.createElement("div");
        lbl.className = "tile-focused-label";
        lbl.textContent = g.name;
        wrap.appendChild(lbl);
      }

      wrap.addEventListener("click", () => {
        closeMoreMenu();
        if (focusedIndex === idx) {
          launchFocused();
        } else {
          focusedIndex = idx;
          playSound("move");
          render(true);
        }
      });

      ribbon.appendChild(wrap);
    });

    const focusedEl = ribbon.children[focusedIndex];
    if (focusedEl) {
      focusedEl.scrollIntoView({ behavior: "smooth", inline: "center", block: "nearest" });
    }

    const g = getFocusedGame();
    setBackdrop(g.heroUrl || g.coverUrl || "");

    if (animateHero) {
      const blk = document.getElementById("heroStage");
      blk.classList.remove("entering");
      void blk.offsetWidth;
      blk.classList.add("entering");
    }

    const logoImg = document.getElementById("heroLogoImg");
    const titleEl = document.getElementById("heroTitle");
    if (g.logoUrl) {
      logoImg.src = g.logoUrl;
      logoImg.style.display = "block";
      titleEl.style.display = "none";
    } else {
      logoImg.style.display = "none";
      titleEl.style.display = "block";
      titleEl.textContent = g.name;
    }

    const metaParts = [];
    if (g.genres && g.genres.length) metaParts.push(g.genres.slice(0, 2).join(" · "));
    if (g.releaseYear) metaParts.push(String(g.releaseYear));
    document.getElementById("heroMetaLine").textContent = metaParts.join("  ·  ");

    document.getElementById("heroSubtitle").textContent = cleanSubtitle(g.description);
    document.getElementById("statPlaytime").textContent = formatPlaytime(g.playtime);
    document.getElementById("statSessions").textContent = g.playCount || 0;
    document.getElementById("statAvgSession").textContent =
      g.playCount > 0 && g.playtime > 0 ? formatPlaytime(Math.round(g.playtime / g.playCount)) : "—";
    document.getElementById("statLastPlayed").textContent = formatLastPlayed(g.lastActivity);
    document.getElementById("statSize").textContent = formatBytes(g.installSize);

    const playBtn = document.getElementById("btnPlay");
    const playText = document.getElementById("btnPlayText");
    if (playBtn && playText) {
      playBtn.classList.toggle("running", !!g.isRunning);
      playBtn.disabled = !g.isInstalled || g.isRunning;
      if (g.isRunning) {
        const elapsed = runningTimers[g.id] ? formatTimerMmSs(Date.now() - runningTimers[g.id]) : "00:00";
        playText.textContent = "Playing · " + elapsed;
      } else {
        playText.textContent = g.isInstalled ? "Play Game" : "Unavailable";
      }
    }

    document.getElementById("menuExeSubtitle").textContent = g.selectedExeName || "No EXE selected";
    document.getElementById("menuSizeSubtitle").textContent = formatBytes(g.installSize);
    document.getElementById("menuFavLabel").textContent = g.favorite ? "Remove from Favorites" : "Add to Favorites";
  }

  async function launchFocused() {
    const g = getFocusedGame();
    if (!g || !g.isInstalled || g.isRunning) return;
    playSound("launch");
    try {
      await callHost("launchGame", { gameId: g.id });
    } catch (e) {
      showToast(e.message);
    }
  }

  async function scanNow() {
    const svg = document.getElementById("rescanSvg");
    svg.classList.add("spinning");
    try {
      const res = await callHost("scanLibrary");
      state = res.state;
      render(true);
      renderSettingsPaths();
      showToast("Detected " + state.games.length + " game(s)");
    } catch (e) {
      showToast("Scan failed: " + e.message);
    } finally {
      svg.classList.remove("spinning");
    }
  }

  function getActiveOverlayContainer() {
    const ids = ["searchOverlay", "exeOverlay", "sessionsOverlay", "propsOverlay", "uninstallOverlay", "settingsOverlay"];
    for (const id of ids) {
      const el = document.getElementById(id);
      if (el && el.style.display !== "none") return el;
    }
    const menu = document.getElementById("moreMenu");
    if (menu && menu.style.display !== "none") return menu;
    return null;
  }

  function updateModalFocusHighlight(container) {
    if (!container) return;
    const items = Array.from(container.querySelectorAll(".nav-focusable")).filter((el) => el.style.display !== "none");
    items.forEach((el) => el.classList.remove("kbd-focus"));
    if (items.length === 0) return;
    if (navFocusIdx >= items.length) navFocusIdx = 0;
    if (navFocusIdx < 0) navFocusIdx = items.length - 1;
    items[navFocusIdx].classList.add("kbd-focus");
    items[navFocusIdx].scrollIntoView({ block: "nearest", behavior: "smooth" });
  }

  function handleNavigationAction(action) {
    const activeContainer = getActiveOverlayContainer();

    if (action === "fullscreen") {
      callHost("toggleFullscreen");
      return;
    }
    if (action === "settings") {
      if (document.getElementById("settingsOverlay").style.display !== "none") closeOverlays();
      else openSettingsOverlay();
      return;
    }
    if (action === "search") {
      if (document.getElementById("searchOverlay").style.display !== "none") closeOverlays();
      else openSearchOverlay();
      return;
    }

    if (activeContainer) {
      const items = Array.from(activeContainer.querySelectorAll(".nav-focusable")).filter((el) => el.style.display !== "none");
      if (action === "back") {
        playSound("back");
        closeOverlays();
        closeMoreMenu();
        return;
      }
      if (action === "down" || action === "right") {
        if (items.length > 0) {
          navFocusIdx = (navFocusIdx + 1) % items.length;
          playSound("move");
          updateModalFocusHighlight(activeContainer);
        }
        return;
      }
      if (action === "up" || action === "left") {
        if (items.length > 0) {
          navFocusIdx = (navFocusIdx - 1 + items.length) % items.length;
          playSound("move");
          updateModalFocusHighlight(activeContainer);
        }
        return;
      }
      if (action === "confirm") {
        if (items[navFocusIdx]) {
          playSound("open");
          items[navFocusIdx].click();
        }
        return;
      }
      if (action === "options" && activeContainer.id === "moreMenu") {
        playSound("back");
        closeMoreMenu();
        return;
      }
      return;
    }

    // LB / RB cycles top-left tabs (Games / Pinned / Recent)
    if (action === "lb" || action === "rb") {
      const order = ["all", "favorites", "recent"];
      let idx = order.indexOf(activeTab);
      idx = action === "rb" ? (idx + 1) % order.length : (idx - 1 + order.length) % order.length;
      switchTab(order[idx]);
      return;
    }

    const games = getVisibleGames();
    if (action === "options") {
      toggleMoreMenu();
      return;
    }
    if (games.length === 0) return;

    if (action === "right") {
      focusedIndex = (focusedIndex + 1) % games.length;
      playSound("move");
      render(true);
    } else if (action === "left") {
      focusedIndex = (focusedIndex - 1 + games.length) % games.length;
      playSound("move");
      render(true);
    } else if (action === "confirm") {
      launchFocused();
    }
  }

  function switchTab(tab) {
    activeTab = tab;
    focusedIndex = 0;
    document.querySelectorAll(".top-tab").forEach((b) => {
      b.classList.toggle("active", b.dataset.tab === tab);
    });
    playSound("move");
    render(true);
  }

  function toggleMoreMenu() {
    const m = document.getElementById("moreMenu");
    const opening = m.style.display === "none";
    m.style.display = opening ? "block" : "none";
    if (opening) {
      playSound("open");
      navFocusIdx = 0;
      updateModalFocusHighlight(m);
    } else {
      playSound("back");
    }
  }

  function closeMoreMenu() {
    document.getElementById("moreMenu").style.display = "none";
  }

  function openExeOverlay() {
    closeMoreMenu();
    const g = getFocusedGame();
    if (!g) return;
    document.getElementById("exeSheetSub").textContent = g.name;
    const list = document.getElementById("exeList");
    list.innerHTML = "";

    (g.candidateExes || []).forEach((c) => {
      const isSelected = c.FullPath && g.selectedExePath && c.FullPath.toLowerCase() === g.selectedExePath.toLowerCase();
      const btn = document.createElement("button");
      btn.className = "sheet-option nav-focusable" + (isSelected ? " active" : "");
      btn.innerHTML = `
        <strong>${escapeHtml(c.FileName)} ${isSelected ? "· Active" : ""}</strong>
        <span>${escapeHtml(c.Category || "Executable")} · ${formatBytes(c.SizeBytes)} · ${escapeHtml(c.RelativePath)}</span>
      `;
      btn.addEventListener("click", async () => {
        const updated = await callHost("selectGameExe", { gameId: g.id, exePath: c.FullPath });
        const idx = state.games.findIndex((x) => x.id === updated.id);
        if (idx >= 0) state.games[idx] = updated;
        render(false);
        closeOverlays();
        showToast("Switched executable to " + c.FileName);
      });
      list.appendChild(btn);
    });

    const ov = document.getElementById("exeOverlay");
    ov.style.display = "flex";
    playSound("open");
    navFocusIdx = 0;
    updateModalFocusHighlight(ov);
  }

  function openSessionsOverlay() {
    closeMoreMenu();
    const g = getFocusedGame();
    if (!g) return;
    document.getElementById("sessionsSheetSub").textContent =
      g.name + " · Total " + formatPlaytime(g.playtime);
    const list = document.getElementById("sessionsList");
    list.innerHTML = "";

    const sessions = (g.sessions || []).slice().reverse();
    if (sessions.length === 0) {
      list.innerHTML = `<div class="path-row"><span style="color:var(--text-muted)">No completed play sessions recorded yet.</span></div>`;
    } else {
      sessions.slice(0, 15).forEach((s) => {
        const row = document.createElement("div");
        row.className = "path-row";
        row.innerHTML = `
          <span>${formatLastPlayed(s.StartedUtc)} · ${escapeHtml(s.ExeUsed || g.selectedExeName)}</span>
          <strong>${formatPlaytime(s.DurationSeconds)}</strong>
        `;
        list.appendChild(row);
      });
    }

    const ov = document.getElementById("sessionsOverlay");
    ov.style.display = "flex";
    playSound("open");
  }

  function openPropsOverlay() {
    closeMoreMenu();
    const g = getFocusedGame();
    if (!g) return;
    document.getElementById("propsSheetSub").textContent = g.name;
    document.getElementById("propNameInput").value = g.name || "";
    document.getElementById("propArgsInput").value = g.launchArguments || "";
    document.getElementById("propFolderInfo").textContent = g.installDirectory || "";
    const ov = document.getElementById("propsOverlay");
    ov.style.display = "flex";
    playSound("open");
  }

  function openUninstallOverlay() {
    closeMoreMenu();
    const g = getFocusedGame();
    if (!g) return;
    document.getElementById("uninstTitle").textContent = g.name;
    document.getElementById("uninstSub").textContent = formatBytes(g.installSize) + " on disk";
    document.getElementById("btnUninstOfficial").style.display = g.hasUninstaller ? "flex" : "none";
    const ov = document.getElementById("uninstallOverlay");
    ov.style.display = "flex";
    playSound("open");
    navFocusIdx = 0;
    updateModalFocusHighlight(ov);
  }

  async function runUninstall(mode) {
    const g = getFocusedGame();
    if (!g) return;
    try {
      showToast(mode === "uninstaller" ? "Launching uninstaller..." : "Removing game...");
      const res = await callHost("uninstallGame", { gameId: g.id, mode });
      if (res.state) state = res.state;
      closeOverlays();
      render(true);
      showToast(res.message);
    } catch (e) {
      showToast(e.message);
    }
  }

  function openSearchOverlay() {
    closeMoreMenu();
    const ov = document.getElementById("searchOverlay");
    ov.style.display = "flex";
    const inp = document.getElementById("searchInput");
    inp.value = "";
    renderSearchResults("");
    playSound("open");
    setTimeout(() => inp.focus(), 40);
  }

  function renderSearchResults(q) {
    const list = document.getElementById("searchResults");
    list.innerHTML = "";
    if (activeTab !== "all") switchTab("all");
    const games = getVisibleGames();
    const matches = games
      .map((g, idx) => ({ g, idx }))
      .filter((x) => !q || x.g.name.toLowerCase().includes(q.toLowerCase()));

    matches.forEach(({ g, idx }) => {
      const btn = document.createElement("button");
      btn.className = "sheet-option nav-focusable";
      btn.innerHTML = `
        <strong>${escapeHtml(g.name)}</strong>
        <span>Time played: ${formatPlaytime(g.playtime)} · ${formatBytes(g.installSize)}</span>
      `;
      btn.addEventListener("click", () => {
        focusedIndex = idx;
        closeOverlays();
        playSound("move");
        render(true);
      });
      list.appendChild(btn);
    });

    navFocusIdx = 0;
    updateModalFocusHighlight(document.getElementById("searchOverlay"));
  }

  function openSettingsOverlay() {
    closeMoreMenu();
    renderSettingsPaths();
    const ov = document.getElementById("settingsOverlay");
    ov.style.display = "flex";
    playSound("open");
    navFocusIdx = 0;
    updateModalFocusHighlight(ov);
  }

  function renderSettingsPaths() {
    if (!state || !state.config) return;
    const cfg = state.config;
    document.getElementById("cfgOfflineOnly").checked = !!cfg.OfflineOnlyMode;
    document.getElementById("cfgAutoDrives").checked = !!cfg.AutoDiscoverDrives;
    document.getElementById("cfgAutoMeta").checked = !!cfg.AutoFetchMetadata;
    document.getElementById("cfgFullscreen").checked = !!cfg.StartFullscreen;
    document.getElementById("cfgUiSounds").checked = !!cfg.PlayUiSounds;

    const list = document.getElementById("scanPathsList");
    list.innerHTML = "";
    if (!cfg.ScanPaths || cfg.ScanPaths.length === 0) {
      list.innerHTML = `<div class="path-row"><span style="color:var(--text-muted)">Auto-discovering game folders across drives</span></div>`;
      return;
    }
    cfg.ScanPaths.forEach((sp) => {
      const row = document.createElement("div");
      row.className = "path-row";
      row.innerHTML = `
        <span>${escapeHtml(sp.Path)}</span>
        <button class="sheet-btn nav-focusable">Remove</button>
      `;
      row.querySelector("button").addEventListener("click", async () => {
        state = await callHost("removeScanPath", { path: sp.Path });
        renderSettingsPaths();
      });
      list.appendChild(row);
    });
  }

  function closeOverlays() {
    document.getElementById("searchOverlay").style.display = "none";
    document.getElementById("exeOverlay").style.display = "none";
    document.getElementById("sessionsOverlay").style.display = "none";
    document.getElementById("propsOverlay").style.display = "none";
    document.getElementById("uninstallOverlay").style.display = "none";
    document.getElementById("settingsOverlay").style.display = "none";
  }

  function bindEvents() {
    document.querySelectorAll(".top-tab").forEach((btn) => {
      btn.addEventListener("click", () => switchTab(btn.dataset.tab));
    });

    document.getElementById("btnPlay").addEventListener("click", launchFocused);
    document.getElementById("btnMore").addEventListener("click", (e) => {
      e.stopPropagation();
      toggleMoreMenu();
    });

    document.addEventListener("click", (e) => {
      if (!e.target.closest(".more-wrap")) closeMoreMenu();
    });

    document.getElementById("menuItemExes").addEventListener("click", openExeOverlay);
    document.getElementById("menuItemSessions").addEventListener("click", openSessionsOverlay);
    document.getElementById("menuItemProps").addEventListener("click", openPropsOverlay);
    document.getElementById("menuItemFavorite").addEventListener("click", async () => {
      closeMoreMenu();
      const g = getFocusedGame();
      if (!g) return;
      const res = await callHost("toggleFavorite", { gameId: g.id });
      g.favorite = res.favorite;
      if (g.favorite) focusedIndex = 0;
      render(true);
      showToast(g.favorite ? g.name + " added to Favorites" : g.name + " removed from Favorites");
    });
    document.getElementById("menuItemUninstall").addEventListener("click", openUninstallOverlay);
    document.getElementById("menuItemFolder").addEventListener("click", async () => {
      closeMoreMenu();
      const g = getFocusedGame();
      if (g) await callHost("openGameFolder", { gameId: g.id });
    });
    document.getElementById("menuItemRefresh").addEventListener("click", async () => {
      closeMoreMenu();
      const g = getFocusedGame();
      if (!g) return;
      showToast("Downloading highest-resolution artwork...");
      const updated = await callHost("fetchMetadata", { gameId: g.id });
      const idx = state.games.findIndex((x) => x.id === updated.id);
      if (idx >= 0) state.games[idx] = updated;
      render(false);
      showToast("Artwork upgraded");
    });

    document.getElementById("btnSearch").addEventListener("click", openSearchOverlay);
    document.getElementById("btnRescan").addEventListener("click", scanNow);
    document.getElementById("btnFullscreen").addEventListener("click", () => handleNavigationAction("fullscreen"));
    document.getElementById("btnSettings").addEventListener("click", openSettingsOverlay);
    document.getElementById("btnEmptyScan").addEventListener("click", scanNow);
    document.getElementById("btnEmptyFolders").addEventListener("click", openSettingsOverlay);

    document.getElementById("exeClose").addEventListener("click", closeOverlays);
    document.getElementById("sessionsClose").addEventListener("click", closeOverlays);
    document.getElementById("propsClose").addEventListener("click", closeOverlays);
    document.getElementById("uninstClose").addEventListener("click", closeOverlays);
    document.getElementById("settingsClose").addEventListener("click", closeOverlays);

    document.getElementById("btnSaveProps").addEventListener("click", async () => {
      const g = getFocusedGame();
      if (!g) return;
      const updated = await callHost("updateGameProperties", {
        gameId: g.id,
        name: document.getElementById("propNameInput").value,
        launchArguments: document.getElementById("propArgsInput").value,
      });
      const idx = state.games.findIndex((x) => x.id === updated.id);
      if (idx >= 0) state.games[idx] = updated;
      closeOverlays();
      render(false);
      showToast("Properties saved");
    });

    document.querySelectorAll(".overlay-backdrop").forEach((ov) => {
      ov.addEventListener("click", (e) => {
        if (e.target === ov) closeOverlays();
      });
    });

    document.getElementById("searchInput").addEventListener("input", (e) => {
      renderSearchResults(e.target.value);
    });

    document.getElementById("btnBrowseExe").addEventListener("click", async () => {
      const g = getFocusedGame();
      if (!g) return;
      const res = await callHost("browseGameExe", { gameId: g.id });
      if (res && !res.cancelled && res.game) {
        const idx = state.games.findIndex((x) => x.id === res.game.id);
        if (idx >= 0) state.games[idx] = res.game;
        render(false);
        openExeOverlay();
        showToast("Executable updated");
      }
    });

    document.getElementById("btnUninstOfficial").addEventListener("click", () => runUninstall("uninstaller"));
    document.getElementById("btnUninstDelete").addEventListener("click", () => runUninstall("deleteFolder"));
    document.getElementById("btnUninstLibrary").addEventListener("click", () => runUninstall("libraryOnly"));

    document.getElementById("btnAddFolder").addEventListener("click", async () => {
      const res = await callHost("addScanPath");
      if (res && !res.cancelled && res.state) {
        state = res.state;
        renderSettingsPaths();
      }
    });
    document.getElementById("btnSettingsScan").addEventListener("click", async () => {
      closeOverlays();
      await scanNow();
    });

    const toggleMap = {
      cfgOfflineOnly: "offlineOnlyMode",
      cfgAutoDrives: "autoDiscoverDrives",
      cfgAutoMeta: "autoFetchMetadata",
      cfgFullscreen: "startFullscreen",
      cfgUiSounds: "playUiSounds",
    };
    Object.entries(toggleMap).forEach(([id, key]) => {
      document.getElementById(id).addEventListener("change", async (e) => {
        const p = {};
        p[key] = e.target.checked;
        state = await callHost("updateSettings", p);
      });
    });

    // Switch back to Mouse & Keyboard controls immediately upon mouse movement, clicks, or wheel
    window.addEventListener("mousemove", () => {
      const now = performance.now();
      if (now - lastMouseMoveTs > 220) {
        lastMouseMoveTs = now;
        setInputMode("keyboard");
      }
    });
    window.addEventListener("mousedown", () => setInputMode("keyboard"));
    window.addEventListener("wheel", () => setInputMode("keyboard"), { passive: true });

    window.addEventListener("keydown", (e) => {
      setInputMode("keyboard");

      if (e.key === "F11") {
        e.preventDefault();
        handleNavigationAction("fullscreen");
        return;
      }
      if (e.key === "Escape") {
        e.preventDefault();
        handleNavigationAction("back");
        return;
      }

      const inInput = document.activeElement && document.activeElement.tagName === "INPUT" && document.activeElement.type !== "checkbox";
      if (inInput) {
        if (e.key === "ArrowDown") { e.preventDefault(); handleNavigationAction("down"); }
        else if (e.key === "ArrowUp") { e.preventDefault(); handleNavigationAction("up"); }
        else if (e.key === "Enter") { e.preventDefault(); handleNavigationAction("confirm"); }
        return;
      }

      if (e.key === "/") {
        e.preventDefault();
        handleNavigationAction("search");
      } else if (e.key === "m" || e.key === "M") {
        e.preventDefault();
        handleNavigationAction("options");
      } else if (e.key === "ArrowRight") {
        e.preventDefault();
        handleNavigationAction("right");
      } else if (e.key === "ArrowLeft") {
        e.preventDefault();
        handleNavigationAction("left");
      } else if (e.key === "ArrowDown") {
        e.preventDefault();
        handleNavigationAction("down");
      } else if (e.key === "ArrowUp") {
        e.preventDefault();
        handleNavigationAction("up");
      } else if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        handleNavigationAction("confirm");
      }
    });
  }

  function startBrowserGamepadFallback() {
    const prevBtn = {};
    let heldDir = null;
    let dirStart = 0;
    let dirLast = 0;
    let lastBrowserTimestamp = 0;

    window.addEventListener("gamepaddisconnected", () => {
      const was = isControllerConnected();
      browserPadConnected = false;
      syncControllerBadge(true, was);
    });

    function poll() {
      const pads = navigator.getGamepads ? navigator.getGamepads() : [];
      const pad = pads && Array.from(pads).find((p) => p && p.connected);

      if (pad) {
        // Ignore stale cached browser gamepad objects when native XInput/WinMM already disconnected,
        // unless the browser gamepad reports fresh button/axis timestamp activity!
        const hasLiveUpdate = pad.timestamp && pad.timestamp !== lastBrowserTimestamp;
        const hasAnyInput =
          pad.buttons.some((b) => b && b.pressed) ||
          Math.abs(pad.axes[0] || 0) > 0.35 ||
          Math.abs(pad.axes[1] || 0) > 0.35;

        if (!nativePadConnected && hasLiveUpdate && hasAnyInput && !browserPadConnected) {
          const was = isControllerConnected();
          browserPadConnected = true;
          syncControllerBadge(true, was);
        }
        if (pad.timestamp) lastBrowserTimestamp = pad.timestamp;

        if (browserPadConnected || nativePadConnected) {
          const btnMap = [
            [0, "confirm"],
            [1, "back"],
            [2, "options"],
            [3, "search"],
            [4, "lb"],
            [5, "rb"],
            [8, "fullscreen"],
            [9, "settings"],
          ];

          for (const [idx, act] of btnMap) {
            const pressed = !!(pad.buttons[idx] && pad.buttons[idx].pressed);
            if (pressed && !prevBtn[idx]) {
              dispatchPadAction(act);
            }
            prevBtn[idx] = pressed;
          }

          const ax = pad.axes[0] || 0;
          const ay = pad.axes[1] || 0;
          let dir = null;
          if (ax < -0.55 || (pad.buttons[14] && pad.buttons[14].pressed)) dir = "left";
          else if (ax > 0.55 || (pad.buttons[15] && pad.buttons[15].pressed)) dir = "right";
          else if (ay < -0.55 || (pad.buttons[12] && pad.buttons[12].pressed)) dir = "up";
          else if (ay > 0.55 || (pad.buttons[13] && pad.buttons[13].pressed)) dir = "down";

          const now = performance.now();
          if (dir) {
            if (dir !== heldDir) {
              heldDir = dir;
              dirStart = now;
              dirLast = now;
              dispatchPadAction(dir);
            } else if (now - dirStart > 320 && now - dirLast > 130) {
              dirLast = now;
              dispatchPadAction(dir);
            }
          } else {
            heldDir = null;
          }
        }
      } else if (browserPadConnected) {
        const was = isControllerConnected();
        browserPadConnected = false;
        heldDir = null;
        syncControllerBadge(true, was);
      }

      requestAnimationFrame(poll);
    }
    requestAnimationFrame(poll);
  }

  async function init() {
    updateClockAndLiveTimer();
    setInterval(updateClockAndLiveTimer, 1000);
    bindEvents();
    startBrowserGamepadFallback();
    state = await callHost("getState");
    nativePadConnected = !!(state.appInfo && state.appInfo.controllerConnected);
    syncControllerBadge(false, false);
    setInputMode(isControllerConnected() ? "controller" : "keyboard");
    render(true);
    if (!state.games || state.games.length === 0) {
      await scanNow();
    }
  }

  function escapeHtml(str) {
    return String(str || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  window.addEventListener("DOMContentLoaded", init);
})();
