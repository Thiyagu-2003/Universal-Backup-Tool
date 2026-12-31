/* ============================================================================
   UniBackup Pro — Interactive Site Script
   Smooth canvas particles, scroll reveals, spotlight cards, mode tabs,
   copy-to-clipboard, animated counters, FAQ accordion, and mobile drawer.
   ============================================================================ */

(() => {
  const prefersReducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  /* ------------------------------------------------------------------------
     1. Toast helper
     ------------------------------------------------------------------------ */
  const toastEl = document.getElementById("toast");
  const toastTextEl = document.getElementById("toastText");
  let toastTimer = null;

  function showToast(message) {
    if (!toastEl || !toastTextEl) return;
    toastTextEl.textContent = message;
    toastEl.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove("show"), 2600);
  }

  /* ------------------------------------------------------------------------
     2. Sticky Header & Scroll Progress Bar
     ------------------------------------------------------------------------ */
  const header = document.getElementById("siteHeader");
  const progressBar = document.getElementById("scrollProgress");

  function onScroll() {
    const scrollTop = window.scrollY;
    if (header) header.classList.toggle("scrolled", scrollTop > 20);
    if (progressBar) {
      const docHeight = document.documentElement.scrollHeight - window.innerHeight;
      const pct = docHeight > 0 ? Math.min(100, (scrollTop / docHeight) * 100) : 0;
      progressBar.style.width = `${pct}%`;
    }
  }
  window.addEventListener("scroll", onScroll, { passive: true });
  onScroll();

  /* ------------------------------------------------------------------------
     3. Mobile Navigation Drawer
     ------------------------------------------------------------------------ */
  const menuToggle = document.getElementById("menuToggle");
  const mobileDrawer = document.getElementById("mobileDrawer");

  if (menuToggle && mobileDrawer) {
    menuToggle.addEventListener("click", () => {
      const isOpen = mobileDrawer.classList.toggle("open");
      menuToggle.setAttribute("aria-expanded", String(isOpen));
    });
    mobileDrawer.querySelectorAll("a").forEach((link) => {
      link.addEventListener("click", () => {
        mobileDrawer.classList.remove("open");
        menuToggle.setAttribute("aria-expanded", "false");
      });
    });
  }

  /* ------------------------------------------------------------------------
     4. Scroll Reveal Animations (IntersectionObserver)
     ------------------------------------------------------------------------ */
  const revealEls = document.querySelectorAll(".reveal");
  if (!prefersReducedMotion && "IntersectionObserver" in window) {
    const observer = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            entry.target.classList.add("visible");
            observer.unobserve(entry.target);
          }
        });
      },
      { threshold: 0.14, rootMargin: "0px 0px -40px 0px" }
    );
    revealEls.forEach((el) => observer.observe(el));
  } else {
    revealEls.forEach((el) => el.classList.add("visible"));
  }

  /* ------------------------------------------------------------------------
     5. Animated Stat Counters
     ------------------------------------------------------------------------ */
  const counterEls = document.querySelectorAll("[data-count]");
  function animateCounter(el) {
    const target = Number(el.dataset.count || 0);
    if (prefersReducedMotion) {
      el.textContent = String(target);
      return;
    }
    const duration = 1100;
    const start = performance.now();
    function tick(now) {
      const t = Math.min(1, (now - start) / duration);
      const eased = 1 - Math.pow(1 - t, 3);
      el.textContent = String(Math.round(target * eased));
      if (t < 1) requestAnimationFrame(tick);
      else el.textContent = String(target);
    }
    requestAnimationFrame(tick);
  }

  if ("IntersectionObserver" in window && counterEls.length) {
    const countObserver = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            animateCounter(entry.target);
            countObserver.unobserve(entry.target);
          }
        });
      },
      { threshold: 0.4 }
    );
    counterEls.forEach((el) => countObserver.observe(el));
  }

  /* ------------------------------------------------------------------------
     6. Pointer-Tracked Spotlight Glow on Bento Cards
     ------------------------------------------------------------------------ */
  document.querySelectorAll(".spotlight-card").forEach((card) => {
    card.addEventListener("pointermove", (e) => {
      const rect = card.getBoundingClientRect();
      card.style.setProperty("--mx", `${e.clientX - rect.left}px`);
      card.style.setProperty("--my", `${e.clientY - rect.top}px`);
    });
  });

  /* ------------------------------------------------------------------------
     7. Execution Mode Tabs & Interactive Terminal
     ------------------------------------------------------------------------ */
  const modes = {
    cli: {
      title: "Headless CLI Automation",
      desc: "Passing any argument switches UniBackup.exe into console mode automatically — ideal for Windows Task Scheduler, CI/CD pipelines, and remote server administration.",
      bullets: [
        "Zero idle memory footprint on low-RAM virtual machines",
        "Explicit exit codes (0 success, 1 failure, configurable partial)",
        "Exclusive lock files prevent overlapping job executions"
      ],
      terminalTitle: "PowerShell · UniBackup CLI",
      raw: `# Run all enabled backup jobs sequentially
.\\UniBackup.exe --auto

# Execute a specific SQL job with a Transaction Log backup
.\\UniBackup.exe --auto --job sql-production --type Log

# Validate configuration, credentials & cloud connectivity
.\\UniBackup.exe --validate`,
      html: `<span class="c-comment"># Run all enabled backup jobs sequentially</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--auto</span>

<span class="c-comment"># Execute a specific SQL job with a Transaction Log backup</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--auto --job</span> sql-production <span class="c-flag">--type</span> Log

<span class="c-comment"># Validate configuration, credentials &amp; cloud connectivity</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--validate</span>
<span class="c-ok">✔ All providers &amp; SQL instances reachable</span>`
    },
    service: {
      title: "Windows Background Service",
      desc: "Run UniBackup Pro continuously in the background under NT AUTHORITY\\SYSTEM. Automatically restarts after reboots and polls schedules every 30 seconds.",
      bullets: [
        "Zero user session required — runs headless on Windows Server",
        "Self-healing service lifecycle managed directly by UniBackup.exe",
        "Safe coexistence alongside legacy CloudPacker installations"
      ],
      terminalTitle: "Administrator PowerShell · Service Manager",
      raw: `# Install the UniBackup Windows Service
.\\UniBackup.exe --service install

# Start and inspect service status
.\\UniBackup.exe --service start
.\\UniBackup.exe --service status

# Stop or uninstall cleanly
.\\UniBackup.exe --service stop`,
      html: `<span class="c-comment"># Install the UniBackup Windows Service</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--service install</span>

<span class="c-comment"># Start and inspect service status</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--service start</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--service status</span>
<span class="c-ok">● Service 'UniBackup' is Running (--service-worker)</span>

<span class="c-comment"># Stop cleanly when needed</span>
<span class="c-cmd">.\\UniBackup.exe</span> <span class="c-flag">--service stop</span>`
    },
    powershell: {
      title: "PowerShell Automation Module",
      desc: "Import UniBackup.psm1 for native object-pipeline cmdlets that integrate cleanly into existing Windows ops and monitoring scripts.",
      bullets: [
        "Structured JSON-to-object output for PowerShell filtering",
        "Trigger Full, Diff, or Log runs directly from ops runbooks",
        "Bundled alongside UniBackup.exe in the download section"
      ],
      terminalTitle: "PowerShell · UniBackup.psm1",
      raw: `# Import the automation module
Import-Module .\\UniBackup.psm1

# List all configured backup jobs
Get-UBJob | Format-Table id, name, kind

# Run a job and capture structured result
Start-UBJob -Id "sql-production" -Type Log`,
      html: `<span class="c-comment"># Import the automation module</span>
<span class="c-cmd">Import-Module</span> .\\UniBackup.psm1

<span class="c-comment"># List all configured backup jobs</span>
<span class="c-cmd">Get-UBJob</span> | Format-Table id, name, kind

<span class="c-comment"># Run a job and capture structured result</span>
<span class="c-cmd">Start-UBJob</span> <span class="c-flag">-Id</span> "sql-production" <span class="c-flag">-Type</span> Log
<span class="c-ok">✔ Status: SUCCESS · Uploaded to S3 + Google Drive</span>`
    },
    desktop: {
      title: "Fluent Desktop Operations Cockpit",
      desc: "Double-click UniBackup.exe with no arguments to launch the WPF Fluent UI with Dark & Light Obsidian Glass themes, guided job wizard, and Cloud Recovery hub.",
      bullets: [
        "4-step wizard for Folders, IIS, SQL Server & Multi-DB sources",
        "Multi-provider Cloud Recovery with local & offsite retrieve",
        "Color-coded live logs and interactive webhook test center"
      ],
      terminalTitle: "Desktop Launch · Zero Setup",
      raw: `# Launch the interactive WPF Fluent Desktop UI
.\\UniBackup.exe

# Verify SHA-256 integrity before first launch
Get-FileHash .\\UniBackup.exe -Algorithm SHA256`,
      html: `<span class="c-comment"># Launch the interactive WPF Fluent Desktop UI</span>
<span class="c-cmd">.\\UniBackup.exe</span>

<span class="c-comment"># Verify SHA-256 integrity before first launch</span>
<span class="c-cmd">Get-FileHash</span> .\\UniBackup.exe <span class="c-flag">-Algorithm</span> SHA256
<span class="c-ok">DDBB8F84F71935478E111C4CD58D224E3DD0DEDEF67B66C259FB028B729B415D</span>`
    }
  };

  let activeMode = "cli";
  const modeTabs = document.querySelectorAll(".mode-tab");
  const modeTitle = document.getElementById("modeTitle");
  const modeDesc = document.getElementById("modeDesc");
  const modeList = document.getElementById("modeList");
  const terminalTitle = document.getElementById("terminalTitle");
  const terminalCode = document.getElementById("terminalCode");

  function renderMode(key) {
    const data = modes[key];
    if (!data) return;
    activeMode = key;
    modeTabs.forEach((tab) => {
      const active = tab.dataset.mode === key;
      tab.classList.toggle("active", active);
      tab.setAttribute("aria-selected", String(active));
    });
    if (modeTitle) modeTitle.textContent = data.title;
    if (modeDesc) modeDesc.textContent = data.desc;
    if (terminalTitle) terminalTitle.textContent = data.terminalTitle;
    if (terminalCode) terminalCode.innerHTML = data.html;
    if (modeList) {
      modeList.innerHTML = data.bullets
        .map(
          (b) =>
            `<li><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><polyline points="20 6 9 17 4 12"/></svg>${b}</li>`
        )
        .join("");
    }
  }

  modeTabs.forEach((tab) => {
    tab.addEventListener("click", () => renderMode(tab.dataset.mode));
  });
  renderMode("cli");

  /* ------------------------------------------------------------------------
     8. Copy Buttons & Download Feedback
     ------------------------------------------------------------------------ */
  async function copyText(text, successMsg) {
    try {
      await navigator.clipboard.writeText(text);
      showToast(successMsg);
    } catch {
      const ta = document.createElement("textarea");
      ta.value = text;
      ta.style.position = "fixed";
      ta.style.opacity = "0";
      document.body.appendChild(ta);
      ta.select();
      document.execCommand("copy");
      ta.remove();
      showToast(successMsg);
    }
  }

  const copyCodeBtn = document.getElementById("copyCodeBtn");
  if (copyCodeBtn) {
    copyCodeBtn.addEventListener("click", () => {
      copyText(modes[activeMode].raw, "Commands copied to clipboard");
    });
  }

  const copyShaBtn = document.getElementById("copyShaBtn");
  const shaValue = document.getElementById("shaValue");
  if (copyShaBtn && shaValue) {
    copyShaBtn.addEventListener("click", () => {
      copyText(shaValue.textContent.trim(), "SHA-256 checksum copied");
    });
  }

  let latestReleaseSizeLabel = "90.9 MB";

  document.querySelectorAll(".js-download").forEach((link) => {
    link.addEventListener("click", () => {
      showToast(`Downloading UniBackup.exe (${latestReleaseSizeLabel})...`);
    });
  });

  async function syncLatestRelease() {
    try {
      const res = await fetch(
        "https://api.github.com/repos/Thiyagu-2003/Universal-Backup-Tool/releases/latest",
        { headers: { Accept: "application/vnd.github+json" } }
      );
      if (!res.ok) return;
      const release = await res.json();
      const assets = Array.isArray(release.assets) ? release.assets : [];
      const exeAsset = assets.find((a) => a.name === "UniBackup.exe");

      if (release.tag_name) {
        const relEl = document.getElementById("artifactRelease");
        if (relEl) relEl.textContent = `${release.tag_name} (Latest)`;
      }

      if (release.published_at) {
        const dateEl = document.getElementById("artifactDate");
        if (dateEl) dateEl.textContent = release.published_at.slice(0, 10);
      }

      if (exeAsset && typeof exeAsset.size === "number") {
        const mb = (exeAsset.size / (1024 * 1024)).toFixed(1);
        latestReleaseSizeLabel = `${mb} MB`;
        const sizeEl = document.getElementById("artifactSize");
        if (sizeEl) {
          sizeEl.textContent = `${mb} MB (${exeAsset.size.toLocaleString("en-US")} B)`;
        }
        document.querySelectorAll(".js-download").forEach((el) => {
          if (el.textContent && el.textContent.includes("MB)")) {
            el.innerHTML = el.innerHTML.replace(/\(\d+(?:\.\d+)?\s*MB\)/, `(${mb} MB)`);
          }
        });
      }

      let hash = null;
      if (exeAsset && typeof exeAsset.digest === "string" && exeAsset.digest.startsWith("sha256:")) {
        hash = exeAsset.digest.slice("sha256:".length).toUpperCase();
      } else {
        const sumAsset = assets.find((a) => a.name === "SHA256SUMS.txt");
        if (sumAsset?.browser_download_url) {
          const sumRes = await fetch(sumAsset.browser_download_url);
          if (sumRes.ok) {
            const text = (await sumRes.text()).trim();
            const firstToken = text.split(/\s+/)[0];
            if (/^[0-9a-fA-F]{64}$/.test(firstToken)) {
              hash = firstToken.toUpperCase();
            }
          }
        }
      }

      if (hash) {
        if (shaValue) shaValue.textContent = hash;
        modes.desktop.html = modes.desktop.html.replace(/[0-9A-Fa-f]{64}/, hash);
        if (activeMode === "desktop" && terminalCode) {
          terminalCode.innerHTML = modes.desktop.html;
        }
      }
    } catch {
      // Keep static fallback metadata when offline or rate-limited.
    }
  }
  syncLatestRelease();

  /* ------------------------------------------------------------------------
     9. FAQ Accordion
     ------------------------------------------------------------------------ */
  document.querySelectorAll(".faq-question").forEach((btn) => {
    btn.addEventListener("click", () => {
      const item = btn.closest(".faq-item");
      if (!item) return;
      const willOpen = !item.classList.contains("open");
      document.querySelectorAll(".faq-item.open").forEach((other) => {
        if (other !== item) {
          other.classList.remove("open");
          other.querySelector(".faq-question")?.setAttribute("aria-expanded", "false");
        }
      });
      item.classList.toggle("open", willOpen);
      btn.setAttribute("aria-expanded", String(willOpen));
    });
  });

  /* ------------------------------------------------------------------------
     10. Subtle Ambient Constellation Canvas
     ------------------------------------------------------------------------ */
  const canvas = document.getElementById("bg-canvas");
  if (canvas && !prefersReducedMotion) {
    const ctx = canvas.getContext("2d");
    let width = 0;
    let height = 0;
    let particles = [];
    const count = window.innerWidth < 768 ? 26 : 48;

    function resize() {
      width = canvas.width = window.innerWidth;
      height = canvas.height = window.innerHeight;
    }

    function initParticles() {
      particles = Array.from({ length: count }, () => ({
        x: Math.random() * width,
        y: Math.random() * height,
        vx: (Math.random() - 0.5) * 0.28,
        vy: (Math.random() - 0.5) * 0.28,
        r: Math.random() * 1.6 + 0.6
      }));
    }

    function draw() {
      ctx.clearRect(0, 0, width, height);
      for (let i = 0; i < particles.length; i++) {
        const p = particles[i];
        p.x += p.vx;
        p.y += p.vy;
        if (p.x < 0 || p.x > width) p.vx *= -1;
        if (p.y < 0 || p.y > height) p.vy *= -1;

        ctx.beginPath();
        ctx.arc(p.x, p.y, p.r, 0, Math.PI * 2);
        ctx.fillStyle = "rgba(103, 232, 249, 0.35)";
        ctx.fill();

        for (let j = i + 1; j < particles.length; j++) {
          const q = particles[j];
          const dx = p.x - q.x;
          const dy = p.y - q.y;
          const dist = Math.hypot(dx, dy);
          if (dist < 135) {
            ctx.beginPath();
            ctx.moveTo(p.x, p.y);
            ctx.lineTo(q.x, q.y);
            ctx.strokeStyle = `rgba(56, 189, 248, ${(1 - dist / 135) * 0.12})`;
            ctx.lineWidth = 1;
            ctx.stroke();
          }
        }
      }
      requestAnimationFrame(draw);
    }

    resize();
    initParticles();
    draw();
    window.addEventListener("resize", () => {
      resize();
      initParticles();
    });
  }
})();
