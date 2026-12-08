/*
 * CloudMediaVortex — схематичный демонстрационный фронтенд.
 * Vanilla JS, без сборки. Взаимодействует с IdentityService (JWT) и
 * MediaManagerService (REST + SignalR).
 *
 * Адреса сервисов можно переопределить через query-параметры:
 *   index.html?identity=http://localhost:5001&manager=http://localhost:5000
 * или через localStorage (ключ cmv.config = {"identity":"...","manager":"..."}).
 */
(function () {
    "use strict";

    // ------------------------------------------------------------------ config
    const DEFAULTS = {
        identity: "http://localhost:5001",
        manager: "http://localhost:5000"
    };

    function resolveConfig() {
        const params = new URLSearchParams(location.search);
        let stored = {};
        try { stored = JSON.parse(localStorage.getItem("cmv.config") || "{}"); } catch { /* ignore */ }
        // window.CMV_CONFIG задаётся необязательным config.js. При деплое за
        // reverse-proxy (Caddy) оба сервиса доступны по одному origin.
        const env = window.CMV_CONFIG || {};
        return {
            identity: params.get("identity") || stored.identity || env.identity || DEFAULTS.identity,
            manager: params.get("manager") || stored.manager || env.manager || DEFAULTS.manager
        };
    }

    const CONFIG = resolveConfig();
    const STORAGE_KEY = "cmv.auth";

    // ------------------------------------------------------------------ state
    const state = {
        token: null,
        user: null,
        jobs: [],
        subscribed: new Set(),
        connection: null,
        pollTimer: null
    };

    // ------------------------------------------------------------------ helpers
    const $ = (id) => document.getElementById(id);

    function nowStamp() {
        return new Date().toLocaleTimeString("ru-RU", { hour12: false });
    }

    function log(message, kind = "i") {
        const el = $("log");
        const line = document.createElement("div");
        line.innerHTML =
            `<span class="t">[${nowStamp()}]</span> <span class="${kind}">${escapeHtml(message)}</span>`;
        el.appendChild(line);
        el.scrollTop = el.scrollHeight;
    }

    const AMP = String.fromCharCode(38);
    const ENTITIES = {
        "&": AMP + "amp;",
        "<": AMP + "lt;",
        ">": AMP + "gt;",
        '"': AMP + "quot;",
        "'": AMP + "#39;"
    };

    function escapeHtml(value) {
        return String(value ?? "").replace(/[&<>"']/g, (c) => ENTITIES[c]);
    }

    function fmtDate(value) {
        if (!value) return "—";
        const d = new Date(value);
        if (isNaN(d.getTime())) return "—";
        return d.toLocaleString("ru-RU", { hour12: false });
    }

    function setStatus(elId, text, kind) {
        const el = $(elId);
        el.textContent = text || "";
        el.classList.remove("error", "ok");
        if (kind) el.classList.add(kind);
    }

    // ------------------------------------------------------------------ HTTP
    async function api(base, path, { method = "GET", body = null, auth = false } = {}) {
        const headers = { "Accept": "application/json" };
        if (body !== null) headers["Content-Type"] = "application/json";
        if (auth && state.token) headers["Authorization"] = "Bearer " + state.token;

        const res = await fetch(base + path, {
            method,
            headers,
            body: body !== null ? JSON.stringify(body) : undefined
        });

        let payload = null;
        const text = await res.text();
        if (text) {
            try { payload = JSON.parse(text); } catch { payload = text; }
        }

        if (!res.ok) {
            const detail = describeProblem(payload) || res.statusText;
            const err = new Error(`${res.status} ${detail}`);
            err.status = res.status;
            err.payload = payload;
            throw err;
        }
        return payload;
    }

    function describeProblem(payload) {
        if (!payload || typeof payload !== "object") return payload ? String(payload) : "";
        if (payload.detail) return payload.detail;
        if (payload.title) return payload.title;
        if (payload.errors) {
            return Object.entries(payload.errors)
                .map(([k, v]) => `${k}: ${Array.isArray(v) ? v.join("; ") : v}`)
                .join(" | ");
        }
        return "";
    }

    // ------------------------------------------------------------------ auth
    async function register() {
        const email = $("auth-email").value.trim();
        const password = $("auth-password").value;
        setStatus("auth-status", "Регистрация…");
        try {
            const resp = await api(CONFIG.identity, "/api/auth/register", {
                method: "POST", body: { email, password }
            });
            onAuthenticated(resp);
            setStatus("auth-status", `Регистрация успешна: ${resp.email}`, "ok");
            log(`register OK → ${resp.email} (${resp.userId})`, "o");
        } catch (e) {
            setStatus("auth-status", "Ошибка регистрации: " + e.message, "error");
            log("register FAILED → " + e.message, "e");
        }
    }

    async function login() {
        const email = $("auth-email").value.trim();
        const password = $("auth-password").value;
        setStatus("auth-status", "Вход…");
        try {
            const resp = await api(CONFIG.identity, "/api/auth/login", {
                method: "POST", body: { email, password }
            });
            onAuthenticated(resp);
            setStatus("auth-status", `Вход выполнен: ${resp.email}`, "ok");
            log(`login OK → ${resp.email}`, "o");
        } catch (e) {
            setStatus("auth-status", "Ошибка входа: " + e.message, "error");
            log("login FAILED → " + e.message, "e");
        }
    }

    function onAuthenticated(resp) {
        state.token = resp.accessToken;
        state.user = { userId: resp.userId, email: resp.email, role: resp.role };
        localStorage.setItem(STORAGE_KEY, JSON.stringify(state.user));
        // Токен держим в памяти; для перезагрузки страницы сохраняем отдельно.
        sessionStorage.setItem("cmv.token", state.token);
        renderAuthState();
        connectSignalR();
        refreshAll();
    }

    function logout() {
        state.token = null;
        state.user = null;
        state.jobs = [];
        state.subscribed.clear();
        localStorage.removeItem(STORAGE_KEY);
        sessionStorage.removeItem("cmv.token");
        disconnectSignalR();
        stopPolling();
        renderAuthState();
        renderJobs();
        renderStats(null);
        setStatus("auth-status", "Вы вышли из системы");
        log("logout", "i");
    }

    function renderAuthState() {
        const authed = !!state.token;
        $("btn-logout").disabled = !authed;
        $("btn-create").disabled = !authed;
        $("btn-upload").disabled = !authed;
        $("btn-refresh").disabled = !authed;

        const badge = $("user-badge");
        if (authed && state.user) {
            badge.textContent = `${state.user.email} (${state.user.role})`;
            badge.className = "badge badge-online";
        } else {
            badge.textContent = "Не авторизован";
            badge.className = "badge badge-muted";
        }
    }

    // ------------------------------------------------------------------ jobs
    async function createJob() {
        if (!state.token) return;
        const sourceUrl = $("job-url").value.trim();
        const targetFormat = $("job-format").value;
        setStatus("job-status", "Создание задачи…");
        try {
            const job = await api(CONFIG.manager, "/api/jobs", {
                method: "POST", auth: true, body: { sourceUrl, targetFormat }
            });
            setStatus("job-status", `Задача создана: ${job.id} (${job.status})`, "ok");
            log(`POST /api/jobs → ${job.id} status=${job.status}`, "o");
            await refreshJobs();
            subscribeToJob(job.id);
            await refreshStats();
        } catch (e) {
            setStatus("job-status", "Ошибка создания: " + e.message, "error");
            log("POST /api/jobs FAILED → " + e.message, "e");
        }
    }

    // Загрузка своего файла: multipart/form-data (file + targetFormat).
    async function uploadAndConvert() {
        if (!state.token) return;
        const input = $("job-file");
        if (!input.files || input.files.length === 0) {
            setStatus("job-status", "Выберите файл для загрузки", "error");
            return;
        }
        const file = input.files[0];
        const targetFormat = $("job-format").value;

        const form = new FormData();
        form.append("file", file);
        form.append("targetFormat", targetFormat);

        setStatus("job-status", `Загрузка ${file.name} (${(file.size / 1048576).toFixed(1)} МБ)…`);
        try {
            const res = await fetch(`${CONFIG.manager}/api/jobs/upload`, {
                method: "POST",
                headers: { Authorization: "Bearer " + state.token },
                body: form
            });
            if (!res.ok) {
                let detail = res.statusText;
                try { detail = describeProblem(await res.json()) || detail; } catch { /* ignore */ }
                throw new Error(`${res.status} ${detail}`);
            }
            const job = await res.json();
            setStatus("job-status", `Задача создана: ${job.id} (${job.status})`, "ok");
            log(`POST /api/jobs/upload (${file.name}) → ${job.id}`, "o");
            input.value = "";
            await refreshJobs();
            subscribeToJob(job.id);
            await refreshStats();
        } catch (e) {
            setStatus("job-status", "Ошибка загрузки: " + e.message, "error");
            log("POST /api/jobs/upload FAILED → " + e.message, "e");
        }
    }

    async function refreshJobs() {
        if (!state.token) return;
        try {
            const jobs = await api(CONFIG.manager, "/api/jobs?skip=0&take=50", { auth: true });
            state.jobs = jobs;
            renderJobs();
            log(`GET /api/jobs → ${jobs.length} шт.`, "i");
            // Подписываемся на задачи, которые ещё не завершены.
            jobs.filter(isActive).forEach((j) => subscribeToJob(j.id, true));
        } catch (e) {
            log("GET /api/jobs FAILED → " + e.message, "e");
            if (e.status === 401) logout();
        }
    }

    async function refreshStats() {
        if (!state.token) return;
        try {
            const stats = await api(CONFIG.manager, "/api/jobs/stats?groupBy=all", { auth: true });
            renderStats(stats);
        } catch (e) {
            log("GET /api/jobs/stats FAILED → " + e.message, "e");
        }
    }

    // Скачивание результата: обычная ссылка не отправит заголовок Authorization,
    // поэтому забираем файл через fetch и сохраняем как blob.
    async function downloadResult(jobId) {
        if (!state.token) return;
        try {
            const res = await fetch(`${CONFIG.manager}/api/jobs/${jobId}/result`, {
                headers: { Authorization: "Bearer " + state.token }
            });
            if (!res.ok) {
                let detail = res.statusText;
                try { detail = describeProblem(await res.json()) || detail; } catch { /* ignore */ }
                throw new Error(`${res.status} ${detail}`);
            }
            const blob = await res.blob();
            const disposition = res.headers.get("Content-Disposition") || "";
            const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
            const fileName = match ? decodeURIComponent(match[1]) : `${jobId}.bin`;
            const url = URL.createObjectURL(blob);
            const a = document.createElement("a");
            a.href = url;
            a.download = fileName;
            document.body.appendChild(a);
            a.click();
            a.remove();
            URL.revokeObjectURL(url);
            log(`download ${jobId.slice(0, 8)}… → ${fileName}`, "o");
        } catch (e) {
            log("download FAILED → " + e.message, "e");
        }
    }

    function refreshAll() {
        refreshJobs();
        refreshStats();
        startPolling();
    }

    function isActive(job) {
        return job.status === "Pending" || job.status === "Processing";
    }

    // ------------------------------------------------------------------ render
    function renderJobs() {
        const body = $("jobs-body");
        if (!state.token) {
            body.innerHTML = '<tr><td colspan="8" class="muted center">Войдите, чтобы увидеть задачи</td></tr>';
            return;
        }
        if (state.jobs.length === 0) {
            body.innerHTML = '<tr><td colspan="8" class="muted center">Задач пока нет — создайте первую</td></tr>';
            return;
        }

        body.innerHTML = state.jobs.map((j) => `
            <tr data-id="${escapeHtml(j.id)}">
                <td class="mono truncate" title="${escapeHtml(j.id)}">${escapeHtml(j.id.slice(0, 8))}…</td>
                <td><span class="status-badge s-${escapeHtml(j.status)}">${escapeHtml(j.status)}</span></td>
                <td>${escapeHtml(j.targetFormat)}</td>
                <td class="truncate" title="${escapeHtml(j.sourceUrl)}">${escapeHtml(j.sourceUrl)}</td>
                <td>${escapeHtml(j.attempts)}</td>
                <td>${escapeHtml(fmtDate(j.createdAt))}</td>
                <td>${escapeHtml(fmtDate(j.lastUpdated))}</td>
                <td>
                    ${j.status === "Completed" ? `<a class="link" data-action="download" data-id="${escapeHtml(j.id)}">скачать</a> ` : ""}<a class="link" data-action="subscribe" data-id="${escapeHtml(j.id)}">подписаться</a>
                </td>
            </tr>
        `).join("");
    }

    function updateJobRow(jobId, status, message) {
        const job = state.jobs.find((j) => j.id === jobId);
        if (job) {
            job.status = status;
            job.lastUpdated = new Date().toISOString();
        }
        const row = document.querySelector(`tr[data-id="${jobId}"]`);
        if (row) {
            const badge = row.querySelector(".status-badge");
            if (badge) {
                badge.textContent = status;
                badge.className = `status-badge s-${status}`;
            }
            row.children[6].textContent = fmtDate(new Date().toISOString());
        }
        log(`job ${jobId.slice(0, 8)}… → ${status}${message ? " (" + message + ")" : ""}`, "o");
    }

    function renderStats(stats) {
        if (!stats) {
            ["stat-total", "stat-pending", "stat-processing", "stat-completed", "stat-failed", "stat-success", "stat-avg"]
                .forEach((id) => ($(id).textContent = "—"));
            $("stats-formats").innerHTML = "";
            return;
        }
        $("stat-total").textContent = stats.totals.total;
        $("stat-pending").textContent = stats.totals.pending;
        $("stat-processing").textContent = stats.totals.processing;
        $("stat-completed").textContent = stats.totals.completed;
        $("stat-failed").textContent = stats.totals.failed;
        $("stat-success").textContent = (stats.successRate * 100).toFixed(1) + "%";
        $("stat-avg").textContent = stats.avgProcessingSeconds == null
            ? "—" : Number(stats.avgProcessingSeconds).toFixed(2);

        $("stats-formats").innerHTML = (stats.byFormat || []).map((f) =>
            `<span class="chip">${escapeHtml(f.targetFormat)}: ${f.completed}/${f.total} ok, ${f.failed} fail</span>`
        ).join("") || '<span class="muted">Нет данных по форматам</span>';
    }

    // ------------------------------------------------------------------ SignalR
    function connectSignalR() {
        if (!state.token || state.connection) return;

        const conn = new signalR.HubConnectionBuilder()
            .withUrl(CONFIG.manager + "/hubs/jobs", { accessTokenFactory: () => state.token })
            .withAutomaticReconnect([0, 2000, 5000, 10000])
            .configureLogging(signalR.LogLevel.Warning)
            .build();

        conn.on("JobStatusChanged", (e) => {
            updateJobRow(e.jobId, e.status, e.message);
            refreshStats();
        });

        conn.onreconnecting(() => setConnBadge("reconnecting", "warn"));
        conn.onreconnected(() => {
            setConnBadge("online", "on");
            resubscribeAll();
        });
        conn.onclose(() => setConnBadge("offline", "off"));

        state.connection = conn;

        conn.start()
            .then(() => {
                setConnBadge("online", "on");
                log("SignalR подключён: " + CONFIG.manager + "/hubs/jobs", "o");
                resubscribeAll();
            })
            .catch((err) => {
                setConnBadge("error", "off");
                log("SignalR ошибка: " + err, "e");
                state.connection = null;
            });
    }

    function disconnectSignalR() {
        if (state.connection) {
            state.connection.stop().catch(() => {});
            state.connection = null;
        }
        setConnBadge("offline", "off");
    }

    function resubscribeAll() {
        state.subscribed.clear();
        state.jobs.filter(isActive).forEach((j) => subscribeToJob(j.id, true));
    }

    function subscribeToJob(jobId, silent = false) {
        if (!state.connection || state.subscribed.has(jobId)) return;
        if (state.connection.state !== signalR.HubConnectionState.Connected) return;

        state.connection.invoke("SubscribeToJob", jobId)
            .then(() => {
                state.subscribed.add(jobId);
                if (!silent) log(`SubscribeToJob(${jobId.slice(0, 8)}…) OK`, "i");
            })
            .catch((err) => log(`SubscribeToJob(${jobId.slice(0, 8)}…) FAILED → ${err}`, "e"));
    }

    function setConnBadge(text, kind) {
        const el = $("conn-badge");
        el.textContent = "SignalR: " + text;
        el.className = "badge " + (kind === "on" ? "badge-online" : "badge-offline");
    }

    // ------------------------------------------------------------------ polling
    function startPolling() {
        stopPolling();
        state.pollTimer = setInterval(() => {
            if (!state.token) return;
            refreshJobs();
            refreshStats();
        }, 5000);
    }

    function stopPolling() {
        if (state.pollTimer) {
            clearInterval(state.pollTimer);
            state.pollTimer = null;
        }
    }

    // ------------------------------------------------------------------ init
    function bind() {
        $("btn-register").addEventListener("click", register);
        $("btn-login").addEventListener("click", login);
        $("btn-logout").addEventListener("click", logout);
        $("btn-create").addEventListener("click", createJob);
        $("btn-upload").addEventListener("click", uploadAndConvert);
        $("btn-refresh").addEventListener("click", () => { refreshJobs(); refreshStats(); });
        $("btn-clear-log").addEventListener("click", () => ($("log").innerHTML = ""));

        $("jobs-body").addEventListener("click", (ev) => {
            const subscribe = ev.target.closest('[data-action="subscribe"]');
            if (subscribe) { subscribeToJob(subscribe.getAttribute("data-id")); return; }

            const download = ev.target.closest('[data-action="download"]');
            if (download) { downloadResult(download.getAttribute("data-id")); return; }
        });
    }

    function restoreSession() {
        const token = sessionStorage.getItem("cmv.token");
        const rawUser = localStorage.getItem(STORAGE_KEY);
        if (token && rawUser) {
            state.token = token;
            try { state.user = JSON.parse(rawUser); } catch { state.user = null; }
        }
    }

    function init() {
        $("identity-url").textContent = CONFIG.identity;
        $("manager-url").textContent = CONFIG.manager;
        bind();
        restoreSession();
        renderAuthState();
        renderJobs();

        log("CloudMediaVortex demo frontend загружен.", "i");
        log(`IdentityService: ${CONFIG.identity}`, "i");
        log(`MediaManagerService: ${CONFIG.manager}`, "i");

        if (state.token) {
            connectSignalR();
            refreshAll();
        }
    }

    document.addEventListener("DOMContentLoaded", init);
})();
