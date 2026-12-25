(() => {
  const MIRROR_MANIFEST_URL = "https://dl.binglan.win/latest.json";
  const MIRROR_RELEASES_BASE = "https://dl.binglan.win/releases/";
  const GITHUB_RELEASES_BASE = "https://github.com/keros68/binglan/releases/";
  const GITHUB_LATEST_URL = `${GITHUB_RELEASES_BASE}latest`;

  const RM = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const FINE = window.matchMedia("(hover: hover) and (pointer: fine)").matches;

  function formatBytes(bytes) {
    if (!Number.isFinite(bytes) || bytes <= 0) return "";
    const mb = bytes / (1024 * 1024);
    return mb >= 100 ? `${mb.toFixed(0)} MB` : `${mb.toFixed(1)} MB`;
  }

  function isTrustedUrl(raw, allowedHosts) {
    try {
      const parsed = new URL(raw);
      return parsed.protocol === "https:" && allowedHosts.includes(parsed.hostname.toLowerCase());
    } catch {
      return false;
    }
  }

  function applyReleaseData(data) {
    const tag = data.tag;
    const sizeLabel = formatBytes(data.installerSize);

    document.querySelectorAll("[data-release-version]").forEach((el) => {
      el.textContent = tag;
    });
    document.querySelectorAll("[data-installer-size]").forEach((el) => {
      el.textContent = sizeLabel ? `(${sizeLabel})` : "";
    });
    document.querySelectorAll("[data-download-installer]").forEach((el) => {
      el.setAttribute("href", data.installerUrl);
    });
    document.querySelectorAll("[data-download-portable]").forEach((el) => {
      el.setAttribute("href", data.portableUrl);
    });
    document.querySelectorAll("[data-download-online]").forEach((el) => {
      if (data.onlineUrl) el.setAttribute("href", data.onlineUrl);
      el.hidden = !data.onlineUrl;
    });
    document.querySelectorAll("[data-release-page]").forEach((el) => {
      el.setAttribute("href", data.pageUrl);
    });

    const notesBtn = document.getElementById("open-notes-btn");
    const notesBody = document.getElementById("release-notes-body");
    if (notesBtn && notesBody && data.notes) {
      notesBody.textContent = data.notes;
      notesBtn.hidden = false;
    }
  }

  function applyStaticFallback() {
    applyReleaseData({
      tag: "",
      installerUrl: GITHUB_LATEST_URL,
      portableUrl: GITHUB_LATEST_URL,
      pageUrl: GITHUB_LATEST_URL,
      installerSize: 0,
      notes: ""
    });
  }

  async function loadLatestRelease() {
    const controller = new AbortController();
    const timer = window.setTimeout(() => controller.abort(), 8000);
    try {
      const res = await fetch(MIRROR_MANIFEST_URL, {
        cache: "no-cache",
        signal: controller.signal
      });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const json = await res.json();
      if (!json || json.draft || json.prerelease) throw new Error("Invalid release");

      const tag = typeof json.tag_name === "string" ? json.tag_name.trim() : "";
      if (!/^v\d+\.\d+\.\d+$/.test(tag)) throw new Error("Invalid tag");
      const version = tag.slice(1);

      const assets = Array.isArray(json.assets) ? json.assets : [];
      const installer = assets.find((a) =>
        a && typeof a.name === "string" && /^BingLan-Setup-.*\.exe$/i.test(a.name)
      );
      if (!installer) throw new Error("Missing installer");

      const trustedHosts = [
        "dl.binglan.win",
        "github.com",
        "release-assets.githubusercontent.com",
        "objects.githubusercontent.com",
        "github-releases.githubusercontent.com"
      ];
      if (!isTrustedUrl(installer.browser_download_url, trustedHosts)) {
        throw new Error("Untrusted url");
      }

      const pageUrl = isTrustedUrl(json.html_url, ["github.com"])
        ? json.html_url
        : `${GITHUB_RELEASES_BASE}tag/${tag}`;
      const fromMirror = new URL(installer.browser_download_url).hostname.toLowerCase() === "dl.binglan.win";
      const portableUrl = fromMirror
        ? `${MIRROR_RELEASES_BASE}${tag}/BingLan-${version}-portable.zip`
        : `${GITHUB_RELEASES_BASE}download/${tag}/BingLan-${version}-portable.zip`;
      // The small online setup ships from 1.2.0 on.
      const [major, minor] = version.split(".").map(Number);
      const hasOnline = major > 1 || (major === 1 && minor >= 2);
      const onlineUrl = !hasOnline
        ? ""
        : fromMirror
          ? `${MIRROR_RELEASES_BASE}${tag}/BingLan-OnlineSetup-${version}.exe`
          : `${GITHUB_RELEASES_BASE}download/${tag}/BingLan-OnlineSetup-${version}.exe`;

      applyReleaseData({
        tag,
        installerUrl: installer.browser_download_url,
        portableUrl,
        onlineUrl,
        pageUrl,
        installerSize: Number(installer.size) || 0,
        notes: typeof json.body === "string" ? json.body.trim() : ""
      });
    } catch {
      applyStaticFallback();
    } finally {
      window.clearTimeout(timer);
    }
  }

  function setupNavScroll() {
    const nav = document.getElementById("nav-bar");
    if (!nav) return;
    const sentinel = document.createElement("div");
    sentinel.setAttribute("aria-hidden", "true");
    sentinel.style.cssText = "position:absolute;top:0;left:0;width:1px;height:24px;pointer-events:none;";
    document.body.prepend(sentinel);
    if ("IntersectionObserver" in window) {
      new IntersectionObserver((entries) => {
        nav.classList.toggle("is-scrolled", !entries[0].isIntersecting);
      }).observe(sentinel);
    }
  }

  function setupStudyTabs() {
    const studies = {
      desktop: {
        type: "video",
        src: "assets/desktop-demo.mp4",
        poster: "assets/desktop-poster.jpg",
        alt: "冰蓝桌面实时实拍演示：顶部信息条、半透明文件分组与待办、时钟天气监控、桌面实时音频频谱与冰蓝 Dock",
        contain: false
      },
      materials: {
        type: "image",
        src: "assets/materials.png",
        alt: "冰蓝桌面三种内置材质对比：浅色玻璃、深色玻璃和纯透明无底板推荐效果",
        contain: true
      },
      settings: {
        type: "image",
        src: "assets/settings.png",
        alt: "冰蓝桌面设置中心：桌面方案页、侧边导航和设置搜索",
        contain: true
      }
    };
    const compare = document.getElementById("study-compare");
    const compareNote = document.getElementById("compare-note");
    const zoomBtn = document.getElementById("showcase-zoom-btn");
    const video = document.getElementById("study-video");
    const img = document.getElementById("study-img");
    const trigger = document.getElementById("study-trigger");
    const tabs = document.querySelectorAll("[data-study]");
    if (!img || !trigger || tabs.length === 0) return;

    let activeKey = "compare";
    let videoFailed = false;

    function showStaticFallback(item) {
      if (video) {
        video.pause();
        video.hidden = true;
      }
      img.src = item.poster || item.src;
      img.alt = item.alt;
      img.hidden = false;
      trigger.setAttribute("data-lightbox-type", "image");
      trigger.setAttribute("data-lightbox-src", item.poster || item.src);
      trigger.setAttribute("data-lightbox-alt", item.alt);
    }

    function applyStudy(key) {
      const comparing = key === "compare";
      const item = studies[key];
      if (!item && !comparing) return;
      activeKey = key;
      if (compare) compare.hidden = !comparing;
      if (compareNote) compareNote.hidden = !comparing;
      if (zoomBtn) zoomBtn.hidden = comparing;
      trigger.hidden = comparing;
      if (comparing) {
        if (video) video.pause();
        return;
      }
      trigger.classList.toggle("is-contain", Boolean(item.contain));

      if (item.type === "video" && video && !RM && !videoFailed) {
        img.hidden = true;
        video.hidden = false;
        if (video.getAttribute("src") !== item.src) {
          video.setAttribute("src", item.src);
        }
        if (item.poster) {
          video.setAttribute("poster", item.poster);
        }
        video.play().catch(() => {});
        trigger.setAttribute("data-lightbox-type", "video");
        trigger.setAttribute("data-lightbox-src", item.src);
        trigger.setAttribute("data-lightbox-poster", item.poster || "");
        trigger.setAttribute("data-lightbox-alt", item.alt);
      } else {
        showStaticFallback(item);
      }
    }

    if (video) {
      video.addEventListener("error", () => {
        videoFailed = true;
        if (activeKey === "desktop") {
          showStaticFallback(studies.desktop);
        }
      });
      document.addEventListener("visibilitychange", () => {
        if (activeKey !== "desktop" || RM || videoFailed) return;
        if (document.hidden) {
          video.pause();
        } else {
          video.play().catch(() => {});
        }
      });
    }

    applyStudy("compare");

    tabs.forEach((btn) => {
      btn.addEventListener("click", () => {
        const key = btn.getAttribute("data-study");
        if (!studies[key] && key !== "compare") return;
        applyStudy(key);
        tabs.forEach((o) => {
          const on = o === btn;
          o.classList.toggle("is-active", on);
          o.setAttribute("aria-selected", on ? "true" : "false");
        });
      });
    });
  }

  // 整理前后对比：原生滑块负责拖动、触屏和键盘，这里只同步画面。
  function setupCompare() {
    const box = document.getElementById("study-compare");
    const range = document.getElementById("compare-range");
    if (!box || !range) return;
    const tagBefore = box.querySelector(".compare-tag-before");
    const tagAfter = box.querySelector(".compare-tag-after");

    function show(value) {
      box.style.setProperty("--cut", `${value}%`);
      box.style.setProperty("--cut-ratio", String(value / 100));
      range.setAttribute("aria-valuetext", `整理后占 ${Math.round(value)}%`);
      tagAfter.style.opacity = value > 18 ? "1" : "0";
      tagBefore.style.opacity = value < 82 ? "1" : "0";
    }

    let touched = false;
    range.addEventListener("input", () => {
      touched = true;
      show(Number(range.value));
    });
    range.addEventListener("pointerdown", () => {
      touched = true;
    });

    if (RM) {
      show(50);
      return;
    }
    // 打开时从“整理前”划到“整理后”一次，用户一动手就停。
    show(0);
    const after = box.querySelector("img");
    const start = () => {
      const from = performance.now() + 700;
      const step = (now) => {
        if (touched) return;
        const t = Math.min(1, Math.max(0, (now - from) / 1500));
        const eased = t * t * (3 - 2 * t);
        const value = 66 * eased;
        range.value = String(value);
        show(value);
        if (t < 1) requestAnimationFrame(step);
      };
      requestAnimationFrame(step);
    };
    if (after.complete) start();
    else after.addEventListener("load", start, { once: true });
  }

  function setupSpectrumCanvas() {
    const canvas = document.getElementById("spectrum-canvas");
    if (!canvas) return;
    const ctx = canvas.getContext("2d");
    if (!ctx) return;

    let W = 0, H = 0, DPR = 1;
    let focusX = 0.5, targetFocusX = 0.5;
    let energy = 0.72, targetEnergy = 0.72;
    let rafId = 0;

    const wrap = canvas.parentElement || canvas;

    function resize() {
      const rect = wrap.getBoundingClientRect();
      DPR = Math.min(2, window.devicePixelRatio || 1);
      W = canvas.width = Math.max(1, Math.round(rect.width * DPR));
      H = canvas.height = Math.max(1, Math.round(rect.height * DPR));
    }

    function draw(timeMs) {
      const t = timeMs * 0.0018;
      focusX += (targetFocusX - focusX) * 0.08;
      energy += (targetEnergy - energy) * 0.08;

      ctx.clearRect(0, 0, W, H);

      const baseY = H - 4 * DPR;
      const padX = 16 * DPR;

      // 极淡辅助刻度线，让较高频谱画布保持节奏而不空洞
      ctx.strokeStyle = "rgba(63, 127, 176, 0.07)";
      ctx.lineWidth = 1 * DPR;
      for (const ratio of [0.34, 0.67]) {
        const gy = Math.round(baseY - (baseY - 12 * DPR) * ratio) + 0.5;
        ctx.beginPath();
        ctx.moveTo(padX, gy);
        ctx.lineTo(W - padX, gy);
        ctx.stroke();
      }

      ctx.strokeStyle = "rgba(63, 127, 176, 0.22)";
      ctx.lineWidth = 1 * DPR;
      ctx.beginPath();
      ctx.moveTo(padX, baseY);
      ctx.lineTo(W - padX, baseY);
      ctx.stroke();

      const bars = 46;
      const span = W - padX * 2;
      const step = span / bars;
      const barW = Math.max(2 * DPR, step * 0.44);
      const maxH = Math.max(40 * DPR, (baseY - 12 * DPR) * 0.88);

      for (let i = 0; i < bars; i++) {
        const u = i / (bars - 1);
        const dist = (u - focusX) * 2.25;
        const env = Math.exp(-dist * dist * 1.75);
        const wave =
          0.54 +
          0.28 * Math.sin(i * 0.38 + t * 2.1) +
          0.18 * Math.sin(i * 0.91 - t * 2.95);
        const h = Math.max(3 * DPR, env * wave * energy * maxH);
        const x = padX + i * step + (step - barW) * 0.5;
        const y = baseY - h;

        const alphaTop = 0.32 + env * 0.66;
        const alphaBot = 0.14 + env * 0.34;
        const grad = ctx.createLinearGradient(0, y, 0, baseY);
        grad.addColorStop(0, `rgba(111, 168, 212, ${alphaTop.toFixed(3)})`);
        grad.addColorStop(1, `rgba(63, 127, 176, ${alphaBot.toFixed(3)})`);
        ctx.fillStyle = grad;
        ctx.beginPath();
        ctx.roundRect(x, y, barW, h, [barW * 0.5, barW * 0.5, 1 * DPR, 1 * DPR]);
        ctx.fill();
      }
    }

    function loop(now) {
      if (document.hidden) {
        rafId = 0;
        return;
      }
      draw(now);
      rafId = window.requestAnimationFrame(loop);
    }

    resize();
    if (RM) {
      draw(1200);
    } else {
      rafId = window.requestAnimationFrame(loop);
    }

    if ("ResizeObserver" in window) {
      new ResizeObserver(() => {
        resize();
        if (RM) draw(1200);
      }).observe(wrap);
    }

    window.addEventListener("resize", () => {
      resize();
      if (RM) draw(1200);
    }, { passive: true });

    if (FINE && !RM) {
      canvas.addEventListener("pointermove", (e) => {
        const r = canvas.getBoundingClientRect();
        targetFocusX = Math.max(0.12, Math.min(0.88, (e.clientX - r.left) / r.width));
        targetEnergy = 1.0;
      }, { passive: true });
      canvas.addEventListener("pointerleave", () => {
        targetFocusX = 0.5;
        targetEnergy = 0.72;
      }, { passive: true });
    }

    document.addEventListener("visibilitychange", () => {
      if (!RM && !document.hidden && !rafId) {
        rafId = window.requestAnimationFrame(loop);
      }
    });
  }

  function setupModals() {
    const lightbox = document.getElementById("lightbox");
    const lightboxImg = document.getElementById("lightbox-img");
    const lightboxVideo = document.getElementById("lightbox-video");
    const lightboxClose = document.getElementById("lightbox-close");
    const notesModal = document.getElementById("notes-modal");
    const notesOpen = document.getElementById("open-notes-btn");
    const notesClose = document.getElementById("notes-close");

    let lastFocus = null;

    function closeAll() {
      if (lightbox && !lightbox.hidden) {
        lightbox.hidden = true;
        if (lightboxImg) {
          lightboxImg.hidden = true;
          lightboxImg.src = "";
        }
        if (lightboxVideo) {
          lightboxVideo.pause();
          lightboxVideo.hidden = true;
          lightboxVideo.removeAttribute("src");
          lightboxVideo.load();
        }
      }
      if (notesModal && !notesModal.hidden) {
        notesModal.hidden = true;
      }
      if (lastFocus && typeof lastFocus.focus === "function") {
        lastFocus.focus();
      }
    }

    function openLightboxFromTrigger(trigger) {
      if (!lightbox || !lightboxImg || !lightboxClose || !trigger) return;
      const type = trigger.getAttribute("data-lightbox-type") || "image";
      const src = trigger.getAttribute("data-lightbox-src");
      const poster = trigger.getAttribute("data-lightbox-poster") || "";
      const alt = trigger.getAttribute("data-lightbox-alt") || "";
      if (!src) return;
      lastFocus = document.activeElement;
      if (type === "video" && lightboxVideo && !RM) {
        lightboxImg.hidden = true;
        lightboxImg.src = "";
        if (poster) lightboxVideo.setAttribute("poster", poster);
        lightboxVideo.setAttribute("src", src);
        lightboxVideo.hidden = false;
        lightboxVideo.play().catch(() => {});
      } else {
        if (lightboxVideo) {
          lightboxVideo.pause();
          lightboxVideo.hidden = true;
        }
        lightboxImg.src = type === "video" && poster ? poster : src;
        lightboxImg.alt = alt;
        lightboxImg.hidden = false;
      }
      lightbox.hidden = false;
      lightboxClose.focus();
    }

    document.querySelectorAll("[data-lightbox-src]").forEach((trigger) => {
      trigger.addEventListener("click", () => openLightboxFromTrigger(trigger));
    });

    const zoomBtn = document.getElementById("showcase-zoom-btn");
    const studyTrigger = document.getElementById("study-trigger");
    if (zoomBtn && studyTrigger) {
      zoomBtn.addEventListener("click", () => openLightboxFromTrigger(studyTrigger));
    }

    if (lightbox && lightboxClose) {
      lightboxClose.addEventListener("click", closeAll);
      lightbox.addEventListener("click", (e) => {
        if (e.target === lightbox) closeAll();
      });
    }

    if (notesOpen && notesModal && notesClose) {
      notesOpen.addEventListener("click", () => {
        lastFocus = document.activeElement;
        notesModal.hidden = false;
        notesClose.focus();
      });
      notesClose.addEventListener("click", closeAll);
      notesModal.addEventListener("click", (e) => {
        if (e.target === notesModal) closeAll();
      });
    }

    document.addEventListener("keydown", (e) => {
      if (e.key === "Escape") closeAll();
    });
  }

  setupNavScroll();
  setupStudyTabs();
  setupCompare();
  setupSpectrumCanvas();
  setupModals();
  applyStaticFallback();
  loadLatestRelease();
})();
