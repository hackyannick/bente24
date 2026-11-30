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
    encryption: [],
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
      // AD-Benutzer ändern ihr Passwort in Windows, nicht im Portal
      $("btn-password").hidden = !!me.isDirectoryUser;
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
      case "encryption": p = loadEncryption(); break;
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
  // Verschlüsselung (Bibi Endpoint Protection)
  // ------------------------------------------------------------------
  var COMPLIANCE = {
    Unknown: ["Unbekannt", ""],
    NotApplicable: ["Nicht erforderlich", ""],
    Compliant: ["Geschützt", "success"],
    InProgress: ["Wird verschlüsselt", "primary", true],
    PinMissing: ["PIN fehlt", "warning"],
    NotEncrypted: ["Nicht verschlüsselt", "danger"],
    ProtectionSuspended: ["Angehalten", "warning"],
    RecoveryKeyNotEscrowed: ["Schlüssel nicht gesichert", "warning"],
    TpmNotReady: ["TPM nicht bereit", "danger"],
    NotSupported: ["Nicht unterstützt", ""],
    Error: ["Fehler", "danger"],
    PbaNotActive: ["PBA nicht aktiv", "warning"]
  };
  var CONVERSION = {
    FullyEncrypted: "Verschlüsselt",
    FullyDecrypted: "Nicht verschlüsselt",
    EncryptionInProgress: "Wird verschlüsselt",
    DecryptionInProgress: "Wird entschlüsselt",
    EncryptionPaused: "Verschlüsselung pausiert",
    DecryptionPaused: "Entschlüsselung pausiert",
    Unknown: "Unbekannt"
  };
  var PROTECTOR = {
    Tpm: "TPM",
    TpmPin: "TPM + PIN",
    TpmStartupKey: "TPM + Startschlüssel",
    TpmPinStartupKey: "TPM + PIN + Startschlüssel",
    RecoveryPassword: "Wiederherstellungskennwort",
    ExternalKey: "Externer Schlüssel",
    Password: "Kennwort"
  };
  var VOLUME_KIND = { OperatingSystem: "System", FixedData: "Daten", Removable: "Wechseldatenträger" };
  var LOCK_SVG = '<svg viewBox="0 0 24 24"><rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/></svg>';
  var UNLOCK_SVG = '<svg viewBox="0 0 24 24"><rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V8a4 4 0 0 1 7.5-2"/></svg>';

  function fmtMethod(m) {
    if (!m) return "";
    var x = /^XtsAes(\d+)$/.exec(m) || /^Aes(\d+)$/.exec(m);
    return x ? (m.indexOf("Xts") === 0 ? "XTS-AES " : "AES ") + x[1] : m;
  }

  function loadEncryption() {
    return api("GET", "/api/portal/encryption").then(function (list) {
      state.encryption = list || [];
      renderEncryption();
    });
  }

  function encIconClass(c) {
    if (c === "Compliant") return "ok";
    if (c === "InProgress") return "busy";
    if (c === "NotEncrypted" || c === "TpmNotReady" || c === "Error") return "bad";
    if (c === "PinMissing" || c === "ProtectionSuspended" || c === "RecoveryKeyNotEscrowed" || c === "PbaNotActive") return "warn";
    return "";
  }

  function volumeHtml(v) {
    var busy = v.conversionStatus === "EncryptionInProgress" || v.conversionStatus === "DecryptionInProgress" ||
      v.conversionStatus === "EncryptionPaused" || v.conversionStatus === "DecryptionPaused";
    var top = esc(v.mountPoint || "?") + ' <span class="muted">(' + esc(VOLUME_KIND[v.kind] || v.kind) + ")</span>";
    var right = esc(CONVERSION[v.conversionStatus] || v.conversionStatus) +
      (v.conversionStatus === "FullyEncrypted" ? "" : " · " + esc(v.encryptionPercentage || 0) + " %");
    var sub = [];
    if (v.encryptionMethod && v.conversionStatus !== "FullyDecrypted") sub.push(fmtMethod(v.encryptionMethod));
    if (v.conversionStatus !== "FullyDecrypted") sub.push(v.protectionOn ? "Schutz an" : "Schutz aus");
    var prot = (v.keyProtectors || []).map(function (k) { return PROTECTOR[k] || k; });
    if (prot.length) sub.push("Schlüsselschutz: " + prot.join(", "));
    if (v.autoUnlock) sub.push("automatisch entsperrt");
    return '<div class="enc-volume"><div class="enc-volume-top"><span>' + top + "</span><span>" + right + "</span></div>" +
      (busy ? '<div class="bar"><span style="width:' + Math.max(2, Math.min(100, v.encryptionPercentage || 0)) + '%"></span></div>' : "") +
      (sub.length ? '<div class="enc-volume-sub">' + esc(sub.join(" · ")) + "</div>" : "") + "</div>";
  }

  function renderEncryption() {
    var list = state.encryption;
    if (!list.length) {
      $("encryption-grid").innerHTML = empty("🔒", "Ihrem Konto ist noch kein Gerät zugeordnet.");
      return;
    }
    $("encryption-grid").innerHTML = list.map(function (d) {
      var st = d.status;
      var c = st ? st.compliance : "Unknown";
      var vols = st && st.volumes ? st.volumes.slice().sort(function (a, b) {
        return (a.kind === "OperatingSystem" ? 0 : 1) - (b.kind === "OperatingSystem" ? 0 : 1) || String(a.mountPoint).localeCompare(String(b.mountPoint));
      }) : [];
      var msg = st ? (st.complianceMessage || "") : "Der Agent hat noch keinen Verschlüsselungsstatus gemeldet.";
      var tpm = !st ? "–" : !st.tpmPresent ? "nicht vorhanden" : (st.tpmReady ? "bereit" : "nicht bereit") + (st.tpmVersion ? " (TPM " + st.tpmVersion + ")" : "");

      var pinState;
      if (d.pinChangePending) pinState = '<span class="badge badge-info"><span class="spin"></span>Neue PIN wird übernommen</span>';
      else if (d.pinSet) pinState = '<span class="badge badge-success">PIN aktiv</span>';
      else if (d.pinRequired) pinState = '<span class="badge badge-warning">PIN fehlt</span>';
      else pinState = '<span class="badge">Keine PIN</span>';

      var canPin = !d.pbaEnabled && st && st.bitLockerAvailable && st.tpmReady && (d.policyEnabled || vols.some(function (v) {
        return v.kind === "OperatingSystem" && v.conversionStatus !== "FullyDecrypted" && v.conversionStatus !== "Unknown" &&
          (v.keyProtectors || []).some(function (k) { return /^Tpm/i.test(k); });
      }));
      var hasKey = st && vols.some(function (v) { return (v.recoveryProtectorIds || []).length > 0; });

      return '<article class="card enc-card">' +
        '<div class="enc-head"><div class="enc-icon ' + encIconClass(c) + '">' + (c === "Compliant" || c === "PinMissing" ? LOCK_SVG : UNLOCK_SVG) + "</div>" +
        "<div><h3>" + esc(d.deviceName) + "</h3>" +
        '<div class="tiny muted"><span class="status-dot' + (d.isOnline ? " online" : "") + '"></span>' + (d.isOnline ? "Online" : "Offline") +
        (st && st.reportedUtc ? " · Stand " + esc(relTime(st.reportedUtc)) : "") + "</div></div>" + badge(COMPLIANCE, c) + "</div>" +
        (msg ? '<p class="enc-msg">' + esc(msg) + "</p>" : "") +
        (vols.length ? '<div class="enc-volumes">' + vols.map(volumeHtml).join("") + "</div>" : "") +
        '<dl class="kv"><dt>TPM</dt><dd>' + esc(tpm) + "</dd>" +
        (d.exempt ? "<dt>Richtlinie</dt><dd>Gerät ist ausgenommen</dd>" : "") + "</dl>" +
        (d.pbaEnabled ? pbaHtml(d, st) :
        '<div class="enc-pin"><div><strong>Pre-Boot-PIN</strong> ' + pinState + "</div>" +
        '<div class="enc-actions">' +
        (canPin ? '<button class="btn btn-sm btn-primary" data-enc-pin="' + esc(d.deviceId) + '">' + (d.pinSet ? "PIN ändern" : "PIN festlegen") + "</button>" : "") +
        (hasKey ? '<button class="btn btn-sm" data-enc-key="' + esc(d.deviceId) + '">Wiederherstellungsschlüssel</button>' : "") +
        "</div></div>") + "</article>";
    }).join("");
  }

  // Bibi PBA: eigene Anmeldung vor dem Windows-Start (ersetzt die PIN)
  function pbaHtml(d, st) {
    var pba = st && st.pba;
    var state;
    if (d.pbaActive) state = '<span class="badge badge-success">Aktiv</span>';
    else if (pba && pba.awaitingReboot) state = '<span class="badge badge-info">Aktiv nach dem nächsten Neustart</span>';
    else state = '<span class="badge badge-warning">Nicht aktiv</span>';
    var hasKey = st && (st.volumes || []).some(function (v) { return (v.recoveryProtectorIds || []).length > 0; });
    var reason = "";
    if (!d.pbaActive && !(pba && pba.awaitingReboot)) {
      reason = (pba && (pba.lastError || pba.unsupportedReason)) || (st && st.compliance === "PbaNotActive" ? "" : "Wird vom Agent eingerichtet.");
    }
    return '<div class="enc-pba">' +
      '<div class="enc-pba-head"><strong>Anmeldung vor dem Start: Bibi PBA</strong> ' + state + "</div>" +
      (reason ? '<p class="enc-msg muted">' + esc(reason) + "</p>" : "") +
      '<dl class="kv"><dt>Ihr PBA-Anmeldename</dt><dd><code>' + esc(d.pbaUserName || "") + "</code></dd>" +
      "<dt>Passwortstand</dt><dd>" + (d.pbaCredentialUtc ? esc(fmtDate(d.pbaCredentialUtc)) : "noch keiner – bitte einmal neu anmelden") + "</dd></dl>" +
      '<p class="hint">Vor dem Windows-Start melden Sie sich mit Ihrem Windows-Benutzernamen und Passwort an (deutsches Tastaturlayout). ' +
      "Nach einer Passwortänderung im AD melden Sie sich bitte einmal hier im Portal an, damit die Anmeldung vor dem Start Ihr neues Passwort kennt.</p>" +
      (hasKey ? '<div class="enc-actions"><button class="btn btn-sm" data-enc-key="' + esc(d.deviceId) + '">Wiederherstellungsschlüssel</button></div>' : "") +
      "</div>";
  }

  function encDevice(id) {
    return state.encryption.filter(function (d) { return d.deviceId === id; })[0];
  }

  $("encryption-grid").addEventListener("click", function (e) {
    var pinBtn = e.target.closest("[data-enc-pin]");
    if (pinBtn) { openPinDialog(encDevice(pinBtn.getAttribute("data-enc-pin"))); return; }
    var keyBtn = e.target.closest("[data-enc-key]");
    if (keyBtn) openRecoveryDialog(encDevice(keyBtn.getAttribute("data-enc-key")));
  });

  function openPinDialog(d) {
    if (!d) return;
    var digitsOnly = !d.allowEnhancedPin;
    var insecure = location.protocol === "http:";
    var body = '<div class="stack-sm">' +
      '<p class="muted" style="margin:0">Gerät <strong>' + esc(d.deviceName) + "</strong>. Die PIN wird bei jedem Start vor Windows abgefragt.</p>" +
      "<label>Neue PIN<input id=\"pin1\" type=\"password\" autocomplete=\"new-password\" maxlength=\"20\"" +
      (digitsOnly ? ' inputmode="numeric" pattern="[0-9]*"' : "") + "></label>" +
      "<label>PIN wiederholen<input id=\"pin2\" type=\"password\" autocomplete=\"new-password\" maxlength=\"20\"" +
      (digitsOnly ? ' inputmode="numeric" pattern="[0-9]*"' : "") + "></label>" +
      '<p class="hint" style="margin:0">Mindestens ' + esc(d.minPinLength) + " und höchstens 20 " +
      (digitsOnly ? "Ziffern." : "Zeichen (Buchstaben, Ziffern, einfache Sonderzeichen; keine Umlaute).") +
      " Keine einfachen Folgen wie 123456 oder 111111.</p>" +
      '<div class="notice"><strong>Achtung:</strong> Vor dem Windows-Start gilt das US-Tastaturlayout (Y/Z und Sonderzeichen vertauscht). ' +
        "Am sichersten nur Ziffern und Buchstaben ohne Y/Z verwenden.</div>" +
      '<div class="notice" id="pin-layout-warning" hidden></div>' +
      (insecure ? '<div class="notice">Verbindung unverschlüsselt (HTTP) – für PIN-Übertragung HTTPS empfohlen.</div>' : "") +
      '<div class="notice notice-info">Die PIN wird beim nächsten Abgleich des Agents (≈1 Min.) aktiv und beim nächsten Neustart abgefragt.</div>' +
      "</div>";
    openModal(d.pinSet ? "Pre-Boot-PIN ändern" : "Pre-Boot-PIN festlegen", body, [
      { label: "Abbrechen" },
      {
        label: "PIN speichern", cls: "btn-primary", action: function () {
          var p1 = $("pin1").value, p2 = $("pin2").value;
          if (!p1) throw new Error("Bitte eine PIN eingeben.");
          if (p1 !== p2) throw new Error("Die PINs stimmen nicht überein.");
          // Warnen (nicht ablehnen), wenn die PIN Zeichen enthält, die auf dem US-Layout woanders liegen
          var risky = !digitsOnly && /[^0-9A-Xa-x]/.test(p1);
          var warn = $("pin-layout-warning");
          if (risky && warn.dataset.pin !== p1) {
            warn.dataset.pin = p1;
            warn.innerHTML = "Ihre PIN enthält Y, Z oder Sonderzeichen. Diese liegen beim Start auf einer anderen Taste " +
              "(US-Layout) – z.B. tippen Sie für „z“ die Taste „Y“. <strong>Zum Speichern erneut auf „PIN speichern“ klicken.</strong>";
            warn.hidden = false;
            return false;
          }
          return api("POST", "/api/portal/encryption/pin", { deviceId: d.deviceId, pin: p1 }).then(function (r) {
            toast((r && r.message) || "PIN gespeichert.", "success");
            return loadEncryption();
          });
        }
      }
    ]);
  }

  function openRecoveryDialog(d) {
    if (!d) return;
    var body = '<div class="stack-sm">' +
      '<p class="muted" style="margin:0">Gerät <strong>' + esc(d.deviceName) + "</strong>. Der Abruf wird protokolliert.</p>" +
      '<label>Schlüssel-ID (optional)<input id="rk-id" maxlength="40" placeholder="z.B. 1A2B3C4D" autocomplete="off" spellcheck="false"></label>' +
      '<p class="hint" style="margin:-.4rem 0 0">Die ersten 8 Zeichen der Schlüssel-ID vom blauen BitLocker-Bildschirm. Leer lassen für den aktuellen Schlüssel des Systemlaufwerks.</p>' +
      '<label>Grund<input id="rk-reason" maxlength="200" placeholder="z.B. BitLocker-Wiederherstellung nach BIOS-Update" required></label>' +
      "</div>";
    openModal("Wiederherstellungsschlüssel anzeigen", body, [
      { label: "Abbrechen" },
      {
        label: "Schlüssel anzeigen", cls: "btn-primary", action: function () {
          var reason = $("rk-reason").value.trim();
          if (!reason) throw new Error("Bitte einen Grund angeben.");
          return api("POST", "/api/portal/encryption/recoverykey", {
            deviceId: d.deviceId, keyId: $("rk-id").value.trim(), reason: reason
          }).then(function (k) { showRecoveryKey(k); return false; });
        }
      }
    ]);
  }

  function showRecoveryKey(k) {
    var groups = String(k.recoveryPassword || "").split("-");
    var body = '<div class="stack-sm">' +
      '<div class="key-meta">Gerät <strong>' + esc(k.deviceName || "") + "</strong> · Laufwerk " + esc(k.mountPoint || "?") +
      '<br>Schlüssel-ID <code>' + esc(k.keyId || "") + "</code></div>" +
      '<div class="recovery-key" aria-label="Wiederherstellungsschlüssel">' + groups.map(function (g) { return "<span>" + esc(g) + "</span>"; }).join("") + "</div>" +
      '<div class="notice">Geben Sie den Schlüssel auf dem BitLocker-Wiederherstellungsbildschirm ein. Aus Sicherheitsgründen wird er ' +
      "nach dem Abruf in der Regel automatisch durch einen neuen ersetzt – notieren Sie ihn nicht dauerhaft.</div>" +
      "</div>";
    openModal("Wiederherstellungsschlüssel", body, [
      {
        label: "Kopieren", action: function () {
          var text = k.recoveryPassword || "";
          var done = function () { toast("Schlüssel kopiert.", "success"); return false; };
          if (navigator.clipboard && window.isSecureContext) return navigator.clipboard.writeText(text).then(done);
          var ta = document.createElement("textarea");
          ta.value = text; document.body.appendChild(ta); ta.select();
          try { document.execCommand("copy"); } finally { ta.remove(); }
          return done();
        }
      },
      { label: "Schließen", cls: "btn-primary" }
    ]);
  }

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
  api("GET", "/api/portal/loginhint").then(function (h) {
    if (!h || !h.directoryEnabled) return;
    var hint = $("login-hint");
    hint.textContent = "Anmeldung mit Ihrem Windows-/AD-Konto" + (h.domain ? " (Domäne " + h.domain + ")" : "") + ".";
    hint.hidden = false;
    $("login-user").placeholder = h.domain ? "benutzername oder " + h.domain + "\\benutzername" : "benutzername";
  }).catch(function () { });
  $("login-user").value = storageGet("b24.lastUser") || "";
  state.token = storageGet("b24.token");
  if (state.token) {
    startApp().catch(function () { state.token = null; storageSet("b24.token", null); showLogin(); });
  } else {
    showLogin();
  }
})();
