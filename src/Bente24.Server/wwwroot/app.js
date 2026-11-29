/* Bente24 Self-Service-Portal – Vanilla JS, kein Build-Schritt. */
(function () {
  "use strict";

  // ------------------------------------------------------------------
  // Zustand
  // ------------------------------------------------------------------
  var state = {
    token: null,
    user: null,
    info: { title: "Bente24 Self-Service", tempAdminMaxMinutes: 240, tempAdminDefaultMinutes: 60 },
    tab: "catalog",
    catalog: [],
    category: "",
    devices: [],
    jobs: [],
    grants: [],
    refreshTimer: null,
    tickTimer: null
  };

  var JOB_STATUS = {
    WaitingForApproval: ["Wartet auf Genehmigung", "warning"],
    Pending: ["Geplant", "info"],
    Delivered: ["Übertragen", "info"],
    Running: ["Läuft", "primary", true],
    Succeeded: ["Erfolgreich", "success"],
    Failed: ["Fehlgeschlagen", "danger"],
    Cancelled: ["Abgebrochen", ""],
    Rejected: ["Abgelehnt", "danger"]
  };
  var GRANT_STATUS = {
    Requested: ["Angefragt", "warning"],
    Active: ["Aktiv", "success"],
    Rejected: ["Abgelehnt", "danger"],
    Expired: ["Abgelaufen", ""],
    Revoked: ["Beendet", ""]
  };
  var JOB_TYPE = {
    InstallPackage: "Installation",
    UninstallPackage: "Deinstallation",
    RunScript: "Skript",
    Reboot: "Neustart",
    RefreshInventory: "Inventarisierung"
  };

  // ------------------------------------------------------------------
  // Hilfsfunktionen
  // ------------------------------------------------------------------
  function $(id) { return document.getElementById(id); }

  function esc(v) {
    return String(v == null ? "" : v)
      .replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;").replace(/'/g, "&#39;");
  }

  function fmtDate(iso) {
    if (!iso) return "–";
    var d = new Date(iso);
    if (isNaN(d)) return "–";
    return d.toLocaleString("de-DE", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });
  }

  function relTime(iso) {
    if (!iso) return "nie";
    var diff = (Date.now() - new Date(iso).getTime()) / 1000;
    if (diff < 60) return "gerade eben";
    if (diff < 3600) return "vor " + Math.floor(diff / 60) + " Min.";
    if (diff < 86400) return "vor " + Math.floor(diff / 3600) + " Std.";
    return "vor " + Math.floor(diff / 86400) + " Tagen";
  }

  function fmtBytes(b) {
    if (!b) return "–";
    var u = ["B", "KB", "MB", "GB", "TB"], i = 0;
    while (b >= 1024 && i < u.length - 1) { b /= 1024; i++; }
    return b.toFixed(i === 0 ? 0 : 1).replace(".", ",") + " " + u[i];
  }

  function fmtDuration(min) {
    if (min < 60) return min + " Minuten";
    var h = Math.floor(min / 60), m = min % 60;
    return h + (h === 1 ? " Stunde" : " Stunden") + (m ? " " + m + " Min." : "");
  }

  function hashColor(text) {
    var h = 0;
    for (var i = 0; i < text.length; i++) h = (h * 31 + text.charCodeAt(i)) >>> 0;
    var palette = ["#2563eb", "#7c3aed", "#db2777", "#ea580c", "#059669", "#0891b2", "#4f46e5", "#ca8a04", "#dc2626", "#0d9488"];
    return palette[h % palette.length];
  }

  function initials(name) {
    var parts = String(name || "?").replace(/[^\p{L}\p{N} ]/gu, " ").trim().split(/\s+/);
    var s = parts.length > 1 ? parts[0][0] + parts[1][0] : (parts[0] || "?").substring(0, 2);
    return s.toUpperCase();
  }

  function avatarHtml(name, iconUrl, cls) {
    var style = "background:" + hashColor(name || "?");
    if (iconUrl && /^(https?:|data:image\/|\/)/i.test(iconUrl)) {
      return '<span class="avatar ' + (cls || "") + '" style="' + style + '"><img alt="" loading="lazy" src="' + esc(iconUrl) +
        '" onerror="this.remove()"><span>' + esc(initials(name)) + "</span></span>";
    }
    return '<span class="avatar ' + (cls || "") + '" style="' + style + '">' + esc(initials(name)) + "</span>";
  }

  function badge(map, status) {
    var e = map[status] || [status, ""];
    return '<span class="badge' + (e[1] ? " badge-" + e[1] : "") + '">' + (e[2] ? '<span class="spin"></span>' : "") + esc(e[0]) + "</span>";
  }

  function empty(icon, text) {
    return '<div class="empty"><div class="empty-icon">' + icon + "</div>" + esc(text) + "</div>";
  }

  function toast(msg, kind) {
    var el = document.createElement("div");
    el.className = "toast" + (kind ? " toast-" + kind : "");
    el.textContent = msg;
    $("toasts").appendChild(el);
    setTimeout(function () { el.style.opacity = "0"; el.style.transition = "opacity .3s"; }, 3800);
    setTimeout(function () { el.remove(); }, 4200);
  }

  // ------------------------------------------------------------------
  // API
  // ------------------------------------------------------------------
  function api(method, path, body) {
    var headers = { "Accept": "application/json" };
    if (body !== undefined) headers["Content-Type"] = "application/json";
    if (state.token) headers["Authorization"] = "Bearer " + state.token;
    return fetch(path, {
      method: method,
      headers: headers,
      body: body !== undefined ? JSON.stringify(body) : undefined,
      cache: "no-store"
    }).then(function (resp) {
      return resp.text().then(function (text) {
        var data = null;
        try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
        if (resp.status === 401 && state.token && path !== "/api/auth/login") {
          logout(true);
          throw new Error("Ihre Sitzung ist abgelaufen. Bitte erneut anmelden.");
        }
        if (!resp.ok) throw new Error((data && data.error) || ("Fehler " + resp.status));
        return data;
      });
    });
  }

  function storageGet(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }
  function storageSet(key, value) { try { if (value == null) localStorage.removeItem(key); else localStorage.setItem(key, value); } catch (e) { } }

  // ------------------------------------------------------------------
  // Anmeldung
  // ------------------------------------------------------------------
  function showLogin() {
    stopTimers();
    $("app-view").hidden = true;
    $("login-view").hidden = false;
    $("login-pass").value = "";
    setTimeout(function () { ($("login-user").value ? $("login-pass") : $("login-user")).focus(); }, 0);
  }

  function logout(expired) {
    if (state.token && !expired) api("POST", "/api/auth/logout", {}).catch(function () { });
    state.token = null;
    state.user = null;
    storageSet("b24.token", null);
    showLogin();
    if (expired) {
      $("login-error").textContent = "Ihre Sitzung ist abgelaufen. Bitte erneut anmelden.";
      $("login-error").hidden = false;
    }
  }

  $("login-form").addEventListener("submit", function (e) {
    e.preventDefault();
    var btn = $("login-btn");
    btn.disabled = true;
    $("login-error").hidden = true;
    api("POST", "/api/auth/login", { userName: $("login-user").value.trim(), password: $("login-pass").value })
      .then(function (r) {
        state.token = r.token;
        storageSet("b24.token", r.token);
        storageSet("b24.lastUser", r.userName);
        return startApp();
      })
      .catch(function (err) {
        $("login-error").textContent = err.message;
        $("login-error").hidden = false;
      })
      .then(function () { btn.disabled = false; });
  });

  function startApp() {
    return api("GET", "/api/auth/me").then(function (me) {
      state.user = me;
      $("login-view").hidden = true;
      $("app-view").hidden = false;
      var name = me.displayName || me.userName;
      $("user-name").textContent = name;
      $("dropdown-name").textContent = name;
      $("dropdown-role").textContent = (me.role === "Admin" ? "Administrator" : "Benutzer") + " · " + me.userName;
      $("user-avatar").textContent = initials(name);
      $("user-avatar").style.background = hashColor(name);
      document.querySelectorAll("[data-admin-only]").forEach(function (el) { el.hidden = me.role !== "Admin"; });
      var wanted = (location.hash || "").replace("#", "");
      switchTab(document.querySelector('[data-tab="' + wanted + '"]:not([hidden])') ? wanted : "catalog");
      startTimers();
    });
  }

  // ------------------------------------------------------------------
  // Navigation
  // ------------------------------------------------------------------
  $("tabs").addEventListener("click", function (e) {
    var btn = e.target.closest("[data-tab]");
    if (btn) switchTab(btn.getAttribute("data-tab"));
  });

  function switchTab(tab) {
    state.tab = tab;
    document.querySelectorAll(".tab").forEach(function (t) { t.classList.toggle("active", t.getAttribute("data-tab") === tab); });
    document.querySelectorAll(".view").forEach(function (v) { v.hidden = v.id !== "view-" + tab; });
    if (location.hash !== "#" + tab) history.replaceState(null, "", "#" + tab);
    refresh(true);
  }

  function refresh(initial) {
    var p;
    switch (state.tab) {
      case "catalog": p = loadCatalog(initial); break;
      case "devices": p = loadDevices(); break;
      case "jobs": p = loadJobs(); break;
      case "admin": p = loadAdmin(); break;
      case "approvals": p = loadApprovals(); break;
    }
    if (state.user && state.user.role === "Admin") updateApprovalCount();
    return Promise.resolve(p).catch(function (err) { if (initial) toast(err.message, "error"); });
  }

  function startTimers() {
    stopTimers();
    state.refreshTimer = setInterval(function () {
      if (document.hidden || !$("modal").hidden) return;
      if (state.tab !== "catalog") refresh(false);
    }, 10000);
    state.tickTimer = setInterval(tickCountdowns, 1000);
  }

  function stopTimers() {
    clearInterval(state.refreshTimer);
    clearInterval(state.tickTimer);
  }

  // Benutzer-Menü
  $("user-button").addEventListener("click", function (e) {
    e.stopPropagation();
    var dd = $("user-dropdown");
    dd.hidden = !dd.hidden;
    $("user-button").setAttribute("aria-expanded", String(!dd.hidden));
  });
  document.addEventListener("click", function (e) {
    if (!e.target.closest(".user-menu")) $("user-dropdown").hidden = true;
  });
  $("btn-logout").addEventListener("click", function () { logout(false); });
  $("btn-password").addEventListener("click", function () {
    $("user-dropdown").hidden = true;
    openPasswordDialog();
  });

  // ------------------------------------------------------------------
  // Modal
  // ------------------------------------------------------------------
  function openModal(title, bodyHtml, buttons) {
    $("modal-title").textContent = title;
    $("modal-body").innerHTML = bodyHtml;
    var foot = $("modal-foot");
    foot.innerHTML = "";
    (buttons || []).forEach(function (b) {
      var el = document.createElement("button");
      el.className = "btn " + (b.cls || "");
      el.textContent = b.label;
      el.addEventListener("click", function () {
        if (!b.action) { closeModal(); return; }
        el.disabled = true;
        Promise.resolve(b.action()).then(function (close) {
          if (close !== false) closeModal();
        }).catch(function (err) {
          showModalError(err.message);
        }).then(function () { el.disabled = false; });
      });
      foot.appendChild(el);
    });
    $("modal").hidden = false;
    var first = $("modal-body").querySelector("input, select, textarea");
    if (first) setTimeout(function () { first.focus(); }, 30);
  }

  function showModalError(msg) {
    var el = $("modal-body").querySelector(".form-error");
    if (!el) {
      el = document.createElement("div");
      el.className = "form-error";
      $("modal-body").appendChild(el);
    }
    el.textContent = msg;
    el.hidden = false;
  }

  function closeModal() { $("modal").hidden = true; }
  $("modal-close").addEventListener("click", closeModal);
  $("modal").addEventListener("click", function (e) { if (e.target === $("modal")) closeModal(); });
  document.addEventListener("keydown", function (e) { if (e.key === "Escape" && !$("modal").hidden) closeModal(); });

  function openPasswordDialog() {
    openModal("Passwort ändern",
      '<label>Bisheriges Passwort<input type="password" id="pw-old" autocomplete="current-password"></label>' +
      '<label>Neues Passwort<input type="password" id="pw-new" autocomplete="new-password" minlength="8"></label>' +
      '<label>Neues Passwort wiederholen<input type="password" id="pw-new2" autocomplete="new-password"></label>' +
      '<p class="tiny muted">Mindestens 8 Zeichen.</p>',
      [
        { label: "Abbrechen" },
        {
          label: "Speichern", cls: "btn-primary", action: function () {
            var n = $("pw-new").value;
            if (n !== $("pw-new2").value) throw new Error("Die neuen Passwörter stimmen nicht überein.");
            return api("POST", "/api/auth/password", { oldPassword: $("pw-old").value, newPassword: n })
              .then(function () { toast("Passwort geändert.", "success"); });
          }
        }
      ]);
  }

  // ------------------------------------------------------------------
  // Katalog
  // ------------------------------------------------------------------
  function loadCatalog(initial) {
    if (initial && state.catalog.length === 0) {
      $("catalog-grid").innerHTML = '<div class="skeleton"></div><div class="skeleton"></div><div class="skeleton"></div>';
    }
    return Promise.all([
      api("GET", "/api/portal/catalog"),
      api("GET", "/api/portal/devices"),
      api("GET", "/api/portal/jobs?take=200")
    ]).then(function (r) {
      state.catalog = r[0] || [];
      state.devices = r[1] || [];
      state.jobs = r[2] || [];
      renderCategories();
      renderCatalog();
    });
  }

  function renderCategories() {
    var cats = [];
    state.catalog.forEach(function (p) {
      var c = p.category || "Allgemein";
      if (cats.indexOf(c) < 0) cats.push(c);
    });
    cats.sort(function (a, b) { return a.localeCompare(b, "de"); });
    if (state.category && cats.indexOf(state.category) < 0) state.category = "";
    var html = '<button class="chip' + (state.category ? "" : " active") + '" data-cat="">Alle</button>';
    cats.forEach(function (c) {
      html += '<button class="chip' + (state.category === c ? " active" : "") + '" data-cat="' + esc(c) + '">' + esc(c) + "</button>";
    });
    $("catalog-categories").innerHTML = cats.length > 1 ? html : "";
  }

  $("catalog-categories").addEventListener("click", function (e) {
    var chip = e.target.closest("[data-cat]");
    if (!chip) return;
    state.category = chip.getAttribute("data-cat");
    renderCategories();
    renderCatalog();
  });
  $("catalog-search").addEventListener("input", function () { renderCatalog(); });

  function openJobFor(pkgId) {
    return state.jobs.filter(function (j) {
      return j.packageId === pkgId && ["WaitingForApproval", "Pending", "Delivered", "Running"].indexOf(j.status) >= 0;
    })[0];
  }

  function renderCatalog() {
    var q = $("catalog-search").value.trim().toLowerCase();
    var items = state.catalog.filter(function (p) {
      if (state.category && (p.category || "Allgemein") !== state.category) return false;
      if (!q) return true;
      return [p.name, p.publisher, p.description, p.category].join(" ").toLowerCase().indexOf(q) >= 0;
    });
    if (items.length === 0) {
      $("catalog-grid").innerHTML = empty("📦", state.catalog.length ? "Keine passende Software gefunden." : "Der Katalog ist noch leer.");
      return;
    }
    $("catalog-grid").innerHTML = items.map(function (p) {
      var open = openJobFor(p.id);
      var meta = [p.version ? "Version " + p.version : null, p.publisher].filter(Boolean).join(" · ");
      var status = open ? badge(JOB_STATUS, open.status)
        : (p.requiresApproval ? '<span class="badge badge-warning">Genehmigung erforderlich</span>' : '<span class="badge">' + esc(p.category || "Allgemein") + "</span>");
      return '<article class="card app-card">' +
        '<div class="app-head">' + avatarHtml(p.name, p.iconUrl) +
        '<div><h3>' + esc(p.name) + '</h3><div class="app-meta">' + esc(meta) + "</div></div></div>" +
        '<p class="app-desc">' + esc(p.description || "Keine Beschreibung vorhanden.") + "</p>" +
        '<div class="app-foot">' + status + '<div class="app-actions">' +
        (p.canUninstall ? '<button class="btn btn-sm btn-danger-ghost" data-uninstall="' + esc(p.id) + '" title="Deinstallieren">Entfernen</button>' : "") +
        '<button class="btn btn-sm btn-primary" data-install="' + esc(p.id) + '"' + (open ? " disabled" : "") + ">" +
        (open ? "Angefordert" : "Installieren") + "</button></div></div></article>";
    }).join("");
  }

  $("catalog-grid").addEventListener("click", function (e) {
    var inst = e.target.closest("[data-install]");
    var uninst = e.target.closest("[data-uninstall]");
    if (inst) requestPackage(inst.getAttribute("data-install"), false);
    if (uninst) requestPackage(uninst.getAttribute("data-uninstall"), true);
  });

  function requestPackage(pkgId, uninstall) {
    var pkg = state.catalog.filter(function (p) { return p.id === pkgId; })[0];
    if (!pkg) return;
    var verb = uninstall ? "deinstallieren" : "installieren";
    if (state.devices.length === 0) {
      openModal("Kein Gerät zugeordnet",
        "<p>Ihrem Konto ist noch kein Gerät zugeordnet. Bitte wenden Sie sich an den Administrator, damit Ihr Laptop mit Ihrem Konto verknüpft wird.</p>",
        [{ label: "OK", cls: "btn-primary" }]);
      return;
    }
    var devList = state.devices.map(function (d, i) {
      return '<label class="pick"><input type="radio" name="dev" value="' + esc(d.id) + '"' + (i === 0 ? " checked" : "") + ">" +
        '<span><span class="status-dot' + (d.isOnline ? " online" : "") + '"></span>' + esc(d.hostname) +
        '<br><span class="tiny muted">' + esc([d.manufacturer, d.model].filter(Boolean).join(" ") || d.osName || "") + "</span></span></label>";
    }).join("");
    var note = uninstall
      ? "<p class=\"muted\">Die Anwendung wird vom gewählten Gerät entfernt.</p>"
      : (pkg.requiresApproval
        ? '<p class="muted">Diese Software benötigt eine Genehmigung. Nach der Freigabe wird sie automatisch installiert.</p>'
        : '<p class="muted">Die Installation startet automatisch, sobald das Gerät online ist.</p>');
    openModal(pkg.name + " " + verb,
      note + '<div class="pick-list">' + devList + "</div>",
      [
        { label: "Abbrechen" },
        {
          label: uninstall ? "Deinstallieren" : "Installieren", cls: "btn-primary", action: function () {
            var sel = document.querySelector('input[name="dev"]:checked');
            if (!sel) throw new Error("Bitte ein Gerät auswählen.");
            return api("POST", "/api/portal/install", { deviceId: sel.value, packageId: pkgId, uninstall: uninstall })
              .then(function (job) {
                toast(job.status === "WaitingForApproval"
                  ? "Anfrage gesendet – wartet auf Genehmigung."
                  : (uninstall ? "Deinstallation angefordert." : "Installation angefordert."), "success");
                return loadCatalog(false);
              });
          }
        }
      ]);
  }

  // ------------------------------------------------------------------
  // Geräte
  // ------------------------------------------------------------------
  var LAPTOP_SVG = '<svg viewBox="0 0 24 24"><rect x="4" y="5" width="16" height="11" rx="1.5"/><path d="M2 19h20"/></svg>';

  function loadDevices() {
    return Promise.all([api("GET", "/api/portal/devices"), api("GET", "/api/portal/jobs?take=300")]).then(function (r) {
      state.devices = r[0] || [];
      state.jobs = r[1] || [];
      renderDevices();
    });
  }

  function renderDevices() {
    if (state.devices.length === 0) {
      $("devices-grid").innerHTML = empty("💻", "Ihrem Konto ist noch kein Gerät zugeordnet.");
      return;
    }
    $("devices-grid").innerHTML = state.devices.map(function (d) {
      var inv = d.inventory || {};
      var sysDisk = (inv.disks || []).filter(function (x) { return /^c/i.test(x.drive || ""); })[0] || (inv.disks || [])[0];
      var diskHtml = "–";
      if (sysDisk && sysDisk.sizeBytes) {
        var used = Math.round(100 * (sysDisk.sizeBytes - sysDisk.freeBytes) / sysDisk.sizeBytes);
        diskHtml = esc(fmtBytes(sysDisk.freeBytes)) + " frei von " + esc(fmtBytes(sysDisk.sizeBytes)) +
          '<div class="bar' + (used > 90 ? " crit" : used > 75 ? " warn" : "") + '"><span style="width:' + used + '%"></span></div>';
      }
      var jobs = state.jobs.filter(function (j) { return j.deviceId === d.id; }).slice(0, 4);
      return '<article class="card device-card">' +
        '<div class="device-head"><div class="device-icon">' + LAPTOP_SVG + "</div><div><h3>" + esc(d.hostname) + "</h3>" +
        '<div class="tiny muted"><span class="status-dot' + (d.isOnline ? " online" : "") + '"></span>' +
        (d.isOnline ? "Online" : "Offline · zuletzt " + esc(relTime(d.lastSeenUtc))) + "</div></div></div>" +
        '<dl class="kv">' +
        "<dt>Modell</dt><dd>" + esc([d.manufacturer, d.model].filter(Boolean).join(" ") || "–") + "</dd>" +
        "<dt>System</dt><dd>" + esc(d.osName || "–") + (d.osBuild ? ' <span class="muted">(' + esc(d.osBuild) + ")</span>" : "") + "</dd>" +
        "<dt>Angemeldet</dt><dd>" + esc(d.loggedOnUser || "–") + "</dd>" +
        "<dt>IP-Adresse</dt><dd>" + esc(d.ipAddress || "–") + "</dd>" +
        "<dt>Arbeitsspeicher</dt><dd>" + esc(fmtBytes(inv.totalMemoryBytes)) + "</dd>" +
        "<dt>Laufwerk</dt><dd>" + diskHtml + "</dd>" +
        "</dl>" +
        (jobs.length ? '<div class="mini-list">' + jobs.map(function (j) {
          return '<div class="mini-row"><span>' + esc(j.packageName || JOB_TYPE[j.type] || j.type) + "</span>" + badge(JOB_STATUS, j.status) + "</div>";
        }).join("") + "</div>" : "") +
        "</article>";
    }).join("");
  }

  // ------------------------------------------------------------------
  // Anfragen
  // ------------------------------------------------------------------
  function loadJobs() {
    return api("GET", "/api/portal/jobs?take=200").then(function (jobs) {
      state.jobs = jobs || [];
      renderJobs();
    });
  }

  function jobRow(j, actionsHtml) {
    var detail = "";
    if (j.resultMessage || j.log) {
      detail = "<details><summary>Details" + (j.exitCode != null ? " (Exit-Code " + esc(j.exitCode) + ")" : "") + "</summary>" +
        (j.resultMessage ? "<p>" + esc(j.resultMessage) + "</p>" : "") + (j.log ? "<pre>" + esc(j.log) + "</pre>" : "") + "</details>";
    }
    return '<div class="row">' +
      '<div><div class="row-title">' + esc(j.packageName || JOB_TYPE[j.type] || j.type) + '</div><div class="row-sub">' +
      esc(JOB_TYPE[j.type] || j.type) + " · " + esc(j.deviceName || "") + (j.createdBy && actionsHtml ? " · von " + esc(j.createdBy) : "") + "</div></div>" +
      '<div class="hide-sm"><div class="row-sub">Angefordert</div>' + esc(fmtDate(j.createdUtc)) + "</div>" +
      '<div class="hide-sm"><div class="row-sub">Abgeschlossen</div>' + esc(fmtDate(j.completedUtc)) + "</div>" +
      '<div class="row-actions">' + (actionsHtml || badge(JOB_STATUS, j.status)) + "</div>" +
      detail + "</div>";
  }

  function renderJobs() {
    $("jobs-list").innerHTML = state.jobs.length
      ? state.jobs.map(function (j) { return jobRow(j); }).join("")
      : empty("🗂️", "Sie haben noch keine Software angefordert.");
  }

  // ------------------------------------------------------------------
  // Admin auf Zeit
  // ------------------------------------------------------------------
  function loadAdmin() {
    return Promise.all([api("GET", "/api/portal/devices"), api("GET", "/api/portal/admingrants")]).then(function (r) {
      state.devices = r[0] || [];
      state.grants = r[1] || [];
      renderAdminForm();
      renderGrants();
    });
  }

  function renderAdminForm() {
    var sel = $("admin-device");
    var current = sel.value;
    sel.innerHTML = state.devices.length
      ? state.devices.map(function (d) {
        return '<option value="' + esc(d.id) + '">' + esc(d.hostname) + (d.isOnline ? "" : " (offline)") + "</option>";
      }).join("")
      : '<option value="">Kein Gerät zugeordnet</option>';
    if (current && state.devices.some(function (d) { return d.id === current; })) sel.value = current;

    var user = state.user || {};
    var max = Math.min(user.maxTempAdminMinutes || state.info.tempAdminMaxMinutes, state.info.tempAdminMaxMinutes);
    if (user.role === "Admin") max = Math.max(max, state.info.tempAdminMaxMinutes);
    var range = $("admin-duration");
    range.max = Math.max(5, max);
    if (!range.dataset.touched) range.value = Math.min(state.info.tempAdminDefaultMinutes, max);
    $("admin-duration-max").textContent = fmtDuration(Number(range.max)).replace(" Minuten", " min");
    $("admin-duration-label").textContent = fmtDuration(Number(range.value));

    var blocked = null;
    if (!user.canRequestTempAdmin && user.role !== "Admin") blocked = "Ihr Konto darf keine Administratorrechte auf Zeit anfordern.";
    else if (!user.windowsAccount && user.role !== "Admin") blocked = "Für Ihr Konto ist kein Windows-Konto hinterlegt. Bitte wenden Sie sich an den Administrator.";
    else if (!state.devices.length) blocked = "Ihrem Konto ist noch kein Gerät zugeordnet.";
    $("admin-submit").disabled = !!blocked;
    if (blocked) { $("admin-error").textContent = blocked; $("admin-error").hidden = false; }
    else if ($("admin-error").dataset.sticky !== "1") $("admin-error").hidden = true;
  }

  $("admin-duration").addEventListener("input", function () {
    this.dataset.touched = "1";
    $("admin-duration-label").textContent = fmtDuration(Number(this.value));
  });

  $("admin-form").addEventListener("submit", function (e) {
    e.preventDefault();
    var btn = $("admin-submit");
    btn.disabled = true;
    $("admin-error").hidden = true;
    $("admin-error").dataset.sticky = "";
    api("POST", "/api/portal/admingrants", {
      deviceId: $("admin-device").value,
      durationMinutes: Number($("admin-duration").value),
      reason: $("admin-reason").value.trim()
    }).then(function (g) {
      $("admin-reason").value = "";
      toast(g.status === "Active" ? "Administratorrechte erteilt." : "Anfrage gesendet – wartet auf Genehmigung.", "success");
      return loadAdmin();
    }).catch(function (err) {
      $("admin-error").textContent = err.message;
      $("admin-error").hidden = false;
      $("admin-error").dataset.sticky = "1";
    }).then(function () { btn.disabled = false; renderAdminForm(); });
  });

  function renderGrants() {
    if (!state.grants.length) {
      $("admin-grants").innerHTML = '<div class="card">' + empty("🛡️", "Noch keine Freigaben angefordert.") + "</div>";
      return;
    }
    $("admin-grants").innerHTML = state.grants.map(function (g) {
      var active = g.status === "Active" && g.expiresUtc && new Date(g.expiresUtc) > new Date();
      var agent = "";
      if (active) {
        if (g.agentState === "Applied") agent = '<span class="badge badge-success">Auf dem Gerät angewendet</span>';
        else if (g.agentState === "Failed") agent = '<span class="badge badge-danger" title="' + esc(g.agentMessage || "") + '">Fehler auf dem Gerät</span>';
        else agent = '<span class="badge badge-info">Wird beim nächsten Kontakt angewendet</span>';
      }
      return '<div class="card grant-card' + (active ? " grant-active" : "") + '">' +
        '<div class="grant-top"><div><strong>' + esc(g.deviceName) + '</strong><div class="tiny muted">' + esc(g.account) + "</div></div>" +
        badge(GRANT_STATUS, g.status) + "</div>" +
        (active
          ? '<div class="grant-top"><div><div class="tiny muted">Verbleibende Zeit</div><div class="countdown" data-expires="' + esc(g.expiresUtc) + '">–</div></div>' +
          '<button class="btn btn-sm btn-danger-ghost" data-end="' + esc(g.id) + '">Vorzeitig beenden</button></div>' +
          '<div class="progress"><span data-progress-start="' + esc(g.startUtc) + '" data-progress-end="' + esc(g.expiresUtc) + '"></span></div>' + agent
          : '<div class="tiny muted">' + esc(fmtDuration(g.durationMinutes)) + " · angefordert " + esc(fmtDate(g.requestedUtc)) +
          (g.endedUtc ? " · beendet " + esc(fmtDate(g.endedUtc)) : "") + "</div>" +
          (g.status === "Requested" ? '<div><button class="btn btn-sm btn-danger-ghost" data-end="' + esc(g.id) + '">Anfrage zurückziehen</button></div>' : "")) +
        (g.reason ? '<div class="tiny">Grund: ' + esc(g.reason) + "</div>" : "") +
        "</div>";
    }).join("");
    tickCountdowns();
  }

  $("admin-grants").addEventListener("click", function (e) {
    var btn = e.target.closest("[data-end]");
    if (!btn) return;
    btn.disabled = true;
    api("POST", "/api/portal/admingrants/" + encodeURIComponent(btn.getAttribute("data-end")) + "/end", {})
      .then(function () { toast("Freigabe beendet.", "success"); return loadAdmin(); })
      .catch(function (err) { toast(err.message, "error"); btn.disabled = false; });
  });

  function tickCountdowns() {
    var now = Date.now();
    var reload = false;
    document.querySelectorAll("[data-expires]").forEach(function (el) {
      var left = Math.max(0, Math.floor((new Date(el.getAttribute("data-expires")).getTime() - now) / 1000));
      if (left === 0) reload = true;
      var h = Math.floor(left / 3600), m = Math.floor((left % 3600) / 60), s = left % 60;
      el.textContent = (h ? h + ":" + String(m).padStart(2, "0") : m) + ":" + String(s).padStart(2, "0");
    });
    document.querySelectorAll("[data-progress-end]").forEach(function (el) {
      var start = new Date(el.getAttribute("data-progress-start")).getTime();
      var end = new Date(el.getAttribute("data-progress-end")).getTime();
      var pct = end > start ? Math.max(0, Math.min(100, 100 * (end - now) / (end - start))) : 0;
      el.style.width = pct + "%";
    });
    if (reload && state.tab === "admin" && !tickCountdowns.pending) {
      tickCountdowns.pending = true;
      setTimeout(function () { tickCountdowns.pending = false; loadAdmin().catch(function () { }); }, 1500);
    }
  }

  // ------------------------------------------------------------------
  // Genehmigungen (nur Admins)
  // ------------------------------------------------------------------
  function loadApprovals() {
    return Promise.all([
      api("GET", "/api/jobs?status=WaitingForApproval&take=500"),
      api("GET", "/api/admingrants?take=500")
    ]).then(function (r) {
      var jobs = r[0] || [];
      var grants = (r[1] || []).filter(function (g) { return g.status === "Requested"; });
      $("approvals-jobs").innerHTML = jobs.length
        ? jobs.map(function (j) {
          return jobRow(j,
            '<button class="btn btn-sm btn-danger-ghost" data-job-reject="' + esc(j.id) + '">Ablehnen</button>' +
            '<button class="btn btn-sm btn-success" data-job-approve="' + esc(j.id) + '">Genehmigen</button>');
        }).join("")
        : empty("✅", "Keine offenen Software-Anfragen.");
      $("approvals-grants").innerHTML = grants.length
        ? grants.map(function (g) {
          return '<div class="row">' +
            '<div><div class="row-title">' + esc(g.account) + '</div><div class="row-sub">' + esc(g.deviceName) + " · von " + esc(g.requestedBy) + "</div></div>" +
            '<div class="hide-sm"><div class="row-sub">Dauer</div>' + esc(fmtDuration(g.durationMinutes)) + "</div>" +
            '<div class="hide-sm"><div class="row-sub">Grund</div>' + esc(g.reason || "–") + "</div>" +
            '<div class="row-actions"><button class="btn btn-sm btn-danger-ghost" data-grant-reject="' + esc(g.id) + '">Ablehnen</button>' +
            '<button class="btn btn-sm btn-success" data-grant-approve="' + esc(g.id) + '">Genehmigen</button></div></div>';
        }).join("")
        : empty("✅", "Keine offenen Anfragen für Administratorrechte.");
      setApprovalCount(jobs.length + grants.length);
    });
  }

  function updateApprovalCount() {
    if (state.tab === "approvals") return;
    Promise.all([api("GET", "/api/jobs?status=WaitingForApproval&take=500"), api("GET", "/api/admingrants?take=500")])
      .then(function (r) {
        setApprovalCount((r[0] || []).length + (r[1] || []).filter(function (g) { return g.status === "Requested"; }).length);
      }).catch(function () { });
  }

  function setApprovalCount(n) {
    var el = $("approval-count");
    el.textContent = n;
    el.hidden = !n;
  }

  $("view-approvals").addEventListener("click", function (e) {
    var map = [
      ["data-job-approve", "/api/jobs/", "/approve", "Anfrage genehmigt."],
      ["data-job-reject", "/api/jobs/", "/reject", "Anfrage abgelehnt."],
      ["data-grant-approve", "/api/admingrants/", "/approve", "Administratorrechte genehmigt."],
      ["data-grant-reject", "/api/admingrants/", "/reject", "Anfrage abgelehnt."]
    ];
    for (var i = 0; i < map.length; i++) {
      var btn = e.target.closest("[" + map[i][0] + "]");
      if (!btn) continue;
      var m = map[i];
      btn.disabled = true;
      api("POST", m[1] + encodeURIComponent(btn.getAttribute(m[0])) + m[2], {})
        .then(function () { toast(m[3], "success"); return loadApprovals(); })
        .catch(function (err) { toast(err.message, "error"); btn.disabled = false; });
      return;
    }
  });

  // ------------------------------------------------------------------
  // Start
  // ------------------------------------------------------------------
  function applyInfo(info) {
    if (!info) return;
    state.info = info;
    document.title = info.title || "Bente24 Self-Service";
    document.querySelectorAll("[data-portal-title]").forEach(function (el) { el.textContent = info.title || "Bente24 Self-Service"; });
    $("login-version").textContent = "Bente24 Endpoint Manager " + (info.serverVersion || "");
  }

  api("GET", "/api/portal/info").then(applyInfo).catch(function () { });
  $("login-user").value = storageGet("b24.lastUser") || "";
  state.token = storageGet("b24.token");
  if (state.token) {
    startApp().catch(function () { state.token = null; storageSet("b24.token", null); showLogin(); });
  } else {
    showLogin();
  }
})();
