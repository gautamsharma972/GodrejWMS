const outsideClickHandlers = new Map();
let outsideClickSequence = 0;

function isInsideSelector(event, selector) {
    const path = event.composedPath?.() ?? [];
    return path.some((node) => node instanceof Element && node.closest?.(selector));
}

document.addEventListener('click', (event) => {
    outsideClickHandlers.forEach((handler) => {
        if (isInsideSelector(event, handler.selector)) {
            return;
        }

        handler.dotNetObject.invokeMethodAsync(handler.methodName);
    });
}, true);

const VISITS_STORAGE_KEY = 'godrejWms.visits';
const SIDEBAR_STORAGE_KEY = 'godrejWms.sidebarCollapsed';
const ACTIVE_WAREHOUSE_STORAGE_KEY = 'godrejWms.activeWarehouseId';

const idleTimerEvents = ['mousedown', 'mousemove', 'keydown', 'wheel', 'touchstart', 'scroll'];
let idleTimerHandle = null;
let idleTimerReset = null;

function readVisits() {
    try {
        return JSON.parse(window.localStorage.getItem(VISITS_STORAGE_KEY) || '{}');
    } catch {
        return {};
    }
}

window.godrejWms = {
    getSidebarCollapsed: function () {
        try {
            const value = window.localStorage.getItem(SIDEBAR_STORAGE_KEY);
            return value === null ? null : value === 'true';
        } catch {
            return null;
        }
    },

    setSidebarCollapsed: function (collapsed) {
        try {
            window.localStorage.setItem(SIDEBAR_STORAGE_KEY, collapsed ? 'true' : 'false');
        } catch {
            // The sidebar still works for this session when browser storage is unavailable.
        }
    },

    getActiveWarehouseId: function () {
        try {
            const value = window.localStorage.getItem(ACTIVE_WAREHOUSE_STORAGE_KEY);
            const parsed = value === null ? NaN : parseInt(value, 10);
            return Number.isNaN(parsed) ? null : parsed;
        } catch {
            return null;
        }
    },

    setActiveWarehouseId: function (warehouseId) {
        try {
            window.localStorage.setItem(ACTIVE_WAREHOUSE_STORAGE_KEY, String(warehouseId));
        } catch {
            // Just a convenience re-pick on next visit; the picker still works for this session.
        }
    },

    getCollapsedNavFlyoutTop: function (element) {
        if (!element) {
            return 88;
        }

        const rect = element.getBoundingClientRect();
        return Math.max(12, Math.min(rect.top, window.innerHeight - 240));
    },

    // Narrow screens: the menu is a drop-down held open by a checkbox; close it once a screen has been chosen.
    closeMobileNav: function () {
        const toggler = document.querySelector('.sidebar .navbar-toggler');
        if (toggler && toggler.checked) {
            toggler.checked = false;
        }
    },

    revealActiveSidebarItem: function () {
        window.requestAnimationFrame(() => {
            const scroller = document.querySelector('.sidebar .nav-scrollable');
            if (!scroller || scroller.offsetParent === null) {
                return;
            }

            const activeItem = scroller.querySelector('.nav-link.active');
            if (!activeItem) {
                return;
            }

            const scrollerRect = scroller.getBoundingClientRect();
            const activeRect = activeItem.getBoundingClientRect();
            const safeInset = 24;
            const isVisible = activeRect.top >= scrollerRect.top + safeInset &&
                activeRect.bottom <= scrollerRect.bottom - safeInset;

            if (isVisible) {
                return;
            }

            const targetTop = scroller.scrollTop + activeRect.top - scrollerRect.top -
                ((scroller.clientHeight - activeRect.height) / 2);

            scroller.scrollTo({
                top: Math.max(0, targetTop),
                behavior: 'smooth'
            });
        });
    },

    // Loads the bundled jsQR decoder once (same origin, so the content-security policy allows it).
    loadJsQr: function () {
        if (window.jsQR) return Promise.resolve();
        if (!godrejWms._jsQrLoading) {
            godrejWms._jsQrLoading = new Promise((resolve, reject) => {
                const script = document.createElement("script");
                script.src = "/lib/jsqr/jsQR.js";
                script.onload = () => resolve();
                script.onerror = () => { godrejWms._jsQrLoading = null; reject(new Error("jsQR failed to load")); };
                document.head.appendChild(script);
            });
        }
        return godrejWms._jsQrLoading;
    },

    // Opens the camera and resolves with the text of the first QR code read (null when cancelled). Uses the browser's BarcodeDetector where it
    // exists (Chrome / Edge / Android) and the bundled jsQR decoder everywhere else (iPhone / iPad Safari and the installed PWA, Firefox).
    // Needs https or localhost for the camera.
    scanCode: function (title) {
        return new Promise(async (resolve, reject) => {
            let stream = null;
            let overlay = null;
            const cleanup = () => {
                if (stream) stream.getTracks().forEach((t) => t.stop());
                if (overlay) overlay.remove();
            };
            try {
                if (!window.isSecureContext) {
                    reject(new Error("The camera needs a secure (https) connection."));
                    return;
                }
                if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
                    reject(new Error("This browser cannot open the camera. Update the browser, or open the app in Safari / Chrome."));
                    return;
                }

                // Asked first, straight after the tap: iPhone and Android only show the permission prompt while the tap is fresh, and
                // anything slow before it (loading the decoder) can make the browser refuse silently.
                const attempts = [
                    { video: { facingMode: { ideal: "environment" } }, audio: false },
                    { video: true, audio: false }
                ];
                let lastError = null;
                for (const constraints of attempts) {
                    try {
                        stream = await navigator.mediaDevices.getUserMedia(constraints);
                        break;
                    } catch (e) {
                        lastError = e;
                        if (e && (e.name === "NotAllowedError" || e.name === "SecurityError")) break; // asking again will not help
                    }
                }
                if (!stream) {
                    const name = lastError && lastError.name;
                    if (name === "NotAllowedError" || name === "SecurityError")
                        reject(new Error("Camera permission is blocked. Allow the camera for this site in the browser / phone settings, then try again."));
                    else if (name === "NotFoundError" || name === "OverconstrainedError")
                        reject(new Error("No camera was found on this device."));
                    else if (name === "NotReadableError" || name === "AbortError")
                        reject(new Error("The camera is being used by another app. Close it and try again."));
                    else
                        reject(new Error("The camera could not be opened" + (name ? " (" + name + ")." : ".")));
                    return;
                }

                // The browser's own detector where it works; the bundled jsQR decoder otherwise (iPhone / iPad, Firefox, and any
                // browser whose detector is missing, limited or fails).
                let detector = null;
                if ("BarcodeDetector" in window) {
                    try {
                        detector = new BarcodeDetector({ formats: ["qr_code"] });
                    } catch (e) { detector = null; }
                }
                let jsQrReady = !!window.jsQR;
                if (!detector || !jsQrReady) {
                    try { await godrejWms.loadJsQr(); jsQrReady = true; } catch (e) { jsQrReady = false; }
                }
                if (!detector && !jsQrReady) {
                    cleanup();
                    reject(new Error("The QR scanner could not be loaded. Check the connection or type the location."));
                    return;
                }

                overlay = document.createElement("div");
                overlay.style.cssText = "position:fixed;inset:0;z-index:3000;background:rgba(15,23,42,.85);display:flex;align-items:center;justify-content:center;padding:16px";
                overlay.innerHTML = '<div style="background:#fff;border-radius:14px;padding:16px;max-width:520px;width:100%">' +
                    '<div data-scan-title style="font-weight:700;margin-bottom:8px"></div>' +
                    '<video playsinline webkit-playsinline autoplay muted style="width:100%;border-radius:10px;background:#000"></video>' +
                    '<div style="text-align:right;margin-top:10px"><button type="button" class="btn btn-outline-secondary">Cancel</button></div></div>';
                overlay.querySelector("[data-scan-title]").textContent = title || "Scan QR code";
                document.body.appendChild(overlay);
                const video = overlay.querySelector("video");
                video.muted = true;
                video.setAttribute("playsinline", "");
                video.srcObject = stream;
                await video.play().catch(() => { });

                const canvas = document.createElement("canvas");
                const context = canvas.getContext("2d", { willReadFrequently: true });
                let done = false;
                let detectorFailures = 0;
                const finish = (value) => {
                    if (done) return;
                    done = true;
                    cleanup();
                    resolve(value);
                };
                overlay.querySelector("button").addEventListener("click", () => finish(null));
                const tick = async () => {
                    if (done) return;
                    try {
                        if (detector && detectorFailures < 3) {
                            try {
                                const codes = await detector.detect(video);
                                if (codes.length > 0 && codes[0].rawValue) { finish(codes[0].rawValue); return; }
                            } catch (e) {
                                if (jsQrReady) detectorFailures++; // fall back to jsQR when the detector keeps failing
                            }
                        }
                        if ((!detector || detectorFailures >= 3) && jsQrReady && video.videoWidth > 0) {
                            // Scaled down so decoding stays quick on a phone.
                            const scale = Math.min(1, 640 / video.videoWidth);
                            canvas.width = Math.round(video.videoWidth * scale);
                            canvas.height = Math.round(video.videoHeight * scale);
                            context.drawImage(video, 0, 0, canvas.width, canvas.height);
                            const image = context.getImageData(0, 0, canvas.width, canvas.height);
                            const result = window.jsQR(image.data, image.width, image.height, { inversionAttempts: "dontInvert" });
                            if (result && result.data) { finish(result.data); return; }
                        }
                    } catch (e) { /* keep trying */ }
                    setTimeout(tick, 250);
                };
                tick();
            } catch (e) {
                cleanup();
                reject(new Error("The camera scanner failed: " + (e && e.message ? e.message : e)));
            }
        });
    },

    // Prints only the framed print view (the GRN / pullout sheets), not the page around it.
    printFrame: function (frameId) {
        const frame = document.getElementById(frameId);
        if (frame && frame.contentWindow) {
            frame.contentWindow.focus();
            frame.contentWindow.print();
        }
    },

    downloadFile: function (fileName, base64Content, contentType) {
        const link = document.createElement('a');
        link.href = `data:${contentType};base64,${base64Content}`;
        link.download = fileName;
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
    },

    trackVisit: function (route) {
        try {
            const visits = readVisits();
            visits[route] = (visits[route] || 0) + 1;
            window.localStorage.setItem(VISITS_STORAGE_KEY, JSON.stringify(visits));
        } catch {
            // Private browsing / quota exceeded / storage disabled - frequent visits is a
            // convenience feature, never worth breaking navigation over.
        }
    },

    getFrequentVisits: function (limit) {
        try {
            return Object.entries(readVisits())
                .sort((a, b) => b[1] - a[1])
                .slice(0, limit)
                .map(([route]) => route);
        } catch {
            return [];
        }
    },

    // Grows a textarea with its text, up to a maximum height, then scrolls inside it.
    autosize: function (el, maxPx) {
        if (!el) return;
        const max = maxPx || parseInt(getComputedStyle(el).maxHeight, 10) || 160;
        el.style.height = "auto";
        el.style.height = Math.min(el.scrollHeight, max) + "px";
        el.style.overflowY = el.scrollHeight > max ? "auto" : "hidden";
    },

    // The chat is kept in this browser tab only (sessionStorage): a refresh keeps it, closing the tab or signing in as someone else does not.
    chatLoad: function (key) {
        try { return window.sessionStorage.getItem(key); } catch (e) { return null; }
    },
    chatSave: function (key, json) {
        try { window.sessionStorage.setItem(key, json); } catch (e) { /* storage full or blocked: the chat just isn't kept */ }
    },
    chatForget: function (key) {
        try { window.sessionStorage.removeItem(key); } catch (e) { }
    },

    // Cells copied out of Excel (tab-separated rows) pasted into the chat box become an attachment instead of a wall of text.
    attachPaste: function (el, ref) {
        if (!el || el.__paste) return;
        el.__paste = true;
        el.addEventListener("paste", (e) => {
            const t = (e.clipboardData && e.clipboardData.getData("text/plain")) || "";
            if (t.indexOf("\t") >= 0 && /\r?\n/.test(t.trim())) {
                e.preventDefault();
                ref.invokeMethodAsync("OnGridPasted", t);
            }
        });
    },

    // A screenshot pasted into the chat box is handed to the photo picker, so it is resized and sent like a chosen file.
    attachImagePaste: function (el, inputId) {
        if (!el || el.__imagePaste) return;
        el.__imagePaste = true;
        el.addEventListener("paste", (e) => {
            const data = e.clipboardData;
            if (!data || data.getData("text/plain")) return;
            const files = Array.from(data.files || []).filter((f) => f.type.startsWith("image/"));
            const input = document.getElementById(inputId);
            if (!files.length || !input) return;
            e.preventDefault();
            const transfer = new DataTransfer();
            files.forEach((f) => transfer.items.add(f));
            input.files = transfer.files;
            input.dispatchEvent(new Event("change", { bubbles: true }));
        });
    },

    // Voice input for the chat box using the browser's built-in speech recognition (Chrome, Edge, Safari), in a tab and in the installed PWA.
    // Nothing is installed or stored here; the browser sends the audio to its own speech service. The mic button is hidden where the API is
    // missing. Why voice could not start is written into the note element (the button's tooltip alone was never seen on a phone).
    attachVoice: function (input, button, langSelect, note) {
        if (!input || !button || button.__voice) return;
        button.__voice = true;
        const Rec = window.SpeechRecognition || window.webkitSpeechRecognition;
        if (!Rec) { button.style.display = "none"; if (langSelect) langSelect.style.display = "none"; return; }
        const standalone = window.matchMedia && window.matchMedia("(display-mode: standalone)").matches;
        const blockedText = standalone
            ? "The microphone is blocked for this app. Open the app's site settings (Android: long-press the app icon → App info → Permissions; or Chrome → Settings → Site settings → Microphone), allow it, then tap the mic again."
            : "The microphone is blocked for this site. Click the icon left of the address bar, set Microphone to Allow, then click the mic again.";
        const messages = {
            "not-allowed": blockedText,
            "service-not-allowed": "Voice input is not available here. Open the site in Chrome, Edge or Safari, or use your keyboard's dictation.",
            "audio-capture": "No microphone was found, or another app is using it. Check the microphone and try again.",
            "network": "Voice input needs an internet connection. Check the connection and try again.",
            "no-speech": "Didn't catch anything. Click the mic and speak right away.",
            "language-not-supported": "This language is not available for voice in this browser. Switch to English and try again."
        };
        const say = (text) => { if (note) { note.textContent = text || ""; note.classList.toggle("is-shown", !!text); } if (text) button.title = text; };
        let rec = null;
        let base = "";
        let heard = false;      // any words arrived in this attempt
        let failed = false;     // the browser reported an error (its message is already shown)
        let retried = false;
        // Set the value the way a keystroke would, so the browser and Blazor both see it (Safari ignores a plain .value for frameworks that track it).
        const nativeSet = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value").set;
        const setText = (t) => { nativeSet.call(input, t); input.dispatchEvent(new Event("input", { bubbles: true })); };
        const stop = () => { if (rec) { try { rec.stop(); } catch (e) { } } };
        const reset = () => { rec = null; button.classList.remove("is-listening"); button.setAttribute("aria-pressed", "false"); if (button.title.startsWith("Listening")) button.title = "Speak your question"; };
        const start = (lang) => {
            const r = new Rec();
            rec = r;
            r.lang = lang;
            r.interimResults = true;
            r.continuous = false;
            r.maxAlternatives = 1;
            heard = false; failed = false;
            base = input.value ? input.value.trimEnd() + " " : "";
            r.onstart = () => { say(""); button.classList.add("is-listening"); button.setAttribute("aria-pressed", "true"); button.title = "Listening - click to stop"; };
            r.onaudiostart = () => { if (!heard) say("Listening… speak now."); };
            r.onresult = (e) => {
                let t = "";
                for (let i = 0; i < e.results.length; i++) t += e.results[i][0].transcript;
                t = t.trim();
                if (!t) return;
                heard = true;
                say("");
                setText((base + t).slice(0, 2000));
            };
            r.onerror = (e) => { if (e.error !== "aborted") { failed = true; say(messages[e.error] || "Voice input could not start. Try again."); } };
            r.onend = () => {
                if (rec !== r) return;
                reset();
                // Safari can end without any result or error. Try once more in a language it is sure to have, then say what happened.
                if (!heard && !failed && !retried && !/^en-US/i.test(r.lang)) { retried = true; start("en-US"); return; }
                if (!heard && !failed) say("Didn't catch anything. Tap the mic, wait for \"Listening\", then speak. On iPhone, Settings → General → Keyboard → Enable Dictation must be on.");
                if (heard) input.focus();
            };
            try { r.start(); } catch (e) { reset(); say("Voice input could not start. Try again."); }
        };
        button.addEventListener("click", async () => {
            if (rec) { stop(); return; }
            say("");
            retried = false;
            // On iPhone the open keyboard holds the microphone (its own dictation), so close it before listening.
            if (document.activeElement === input) input.blur();
            // Browsers only give the microphone to secure pages (https, or localhost).
            if (!window.isSecureContext) { say("Voice input needs the secure (https) address of this site."); return; }
            // A microphone already refused does not ask again: say so instead of failing silently.
            try {
                if (navigator.permissions && navigator.permissions.query) {
                    const state = await navigator.permissions.query({ name: "microphone" });
                    if (state.state === "denied") { say(blockedText); return; }
                }
            } catch (e) { /* this browser cannot query the microphone permission: just try */ }
            start((langSelect && langSelect.value) || "en-IN");
        });
    },

    attachAutosize: function (el) {
        if (!el || el.__autosize) return;
        el.__autosize = true;
        const grow = () => window.godrejWms.autosize(el);
        el.addEventListener("input", grow);
        grow();
    },

    // After a new message: a long reply is shown from its first line, anything else scrolls to the bottom.
    scrollThread: function (el) {
        if (!el) return;
        const rows = el.querySelectorAll(".chat-row");
        const last = rows[rows.length - 1];
        if (!last) {
            el.scrollTop = 0;
        } else if (last.classList.contains("chat-row-bot") && !last.querySelector(".chat-typing") && last.offsetHeight > el.clientHeight * 0.8) {
            el.scrollTop = last.getBoundingClientRect().top - el.getBoundingClientRect().top + el.scrollTop - 8;
        } else {
            el.scrollTop = el.scrollHeight;
        }
    },

    scrollToBottom: function (el) {
        if (el) el.scrollTop = el.scrollHeight;
    },

    registerOutsideClick: function (selector, dotNetObject, methodName) {
        const id = `outside-click-${++outsideClickSequence}`;
        outsideClickHandlers.set(id, { selector, dotNetObject, methodName });
        return id;
    },

    unregisterOutsideClick: function (id) {
        outsideClickHandlers.delete(id);
    },

    // Idle-session timeout. Blazor Server keeps the SignalR circuit (and so the UI) alive for as
    // long as the browser tab is open, independent of real user activity - the server-side auth
    // cookie's sliding expiration only renews on an actual HTTP request, which a live circuit
    // never makes again after its first page load. So genuine "N minutes of inactivity" has to be
    // tracked client-side from real input events, with the server cookie timeout only acting as a
    // backstop (e.g. if JS is blocked, or the tab is closed and reopened later).
    startIdleTimer: function (timeoutMs, dotNetObject) {
        this.stopIdleTimer();

        const fire = () => dotNetObject.invokeMethodAsync('OnIdleTimeoutAsync');
        const reset = () => {
            window.clearTimeout(idleTimerHandle);
            idleTimerHandle = window.setTimeout(fire, timeoutMs);
        };

        idleTimerEvents.forEach((evt) => document.addEventListener(evt, reset, { passive: true }));
        idleTimerReset = reset;
        reset();
    },

    stopIdleTimer: function () {
        if (idleTimerHandle) {
            window.clearTimeout(idleTimerHandle);
            idleTimerHandle = null;
        }
        if (idleTimerReset) {
            idleTimerEvents.forEach((evt) => document.removeEventListener(evt, idleTimerReset));
            idleTimerReset = null;
        }
    },

    submitForm: function (formId) {
        document.getElementById(formId)?.submit();
    },

    showToast: function (message, type = 'success') {
        let host = document.querySelector('.wms-toast-host');
        if (!host) {
            host = document.createElement('div');
            host.className = 'wms-toast-host';
            host.setAttribute('aria-live', 'polite');
            host.setAttribute('aria-atomic', 'true');
            document.body.appendChild(host);
        }

        const toast = document.createElement('div');
        toast.className = `wms-toast ${type}`;
        toast.innerHTML = `<i class="bi ${type === 'danger' ? 'bi-exclamation-triangle' : 'bi-check2-circle'}" aria-hidden="true"></i><span></span>`;
        toast.querySelector('span').textContent = message;
        host.appendChild(toast);

        window.setTimeout(() => {
            toast.classList.add('leaving');
            window.setTimeout(() => toast.remove(), 180);
        }, 3200);
    }
};

function initializeBootstrapTooltips() {
    if (!window.bootstrap?.Tooltip) {
        return;
    }

    document.querySelectorAll('[data-bs-toggle="tooltip"]').forEach((element) => {
        bootstrap.Tooltip.getOrCreateInstance(element, {
            container: 'body',
            trigger: 'hover focus'
        });
    });
}

document.addEventListener('DOMContentLoaded', initializeBootstrapTooltips);
document.addEventListener('enhancedload', initializeBootstrapTooltips);
window.addEventListener('load', initializeBootstrapTooltips);

let tooltipRescanScheduled = false;
function scheduleTooltipRescan() {
    if (tooltipRescanScheduled) {
        return;
    }

    tooltipRescanScheduled = true;
    setTimeout(() => {
        tooltipRescanScheduled = false;
        initializeBootstrapTooltips();
    }, 50);
}

new MutationObserver(scheduleTooltipRescan)
    .observe(document.body, { childList: true, subtree: true });


// Keyboard flow for the line-entry screens (Inward, Inward No PKM, Pullout): Up/Down + Enter pick a material from
// the suggestion menu, Enter moves on to the next field of the row, and Add Line focuses the new row's material box.
(function () {
    const rowControls = (row) => [...row.querySelectorAll('input:not([type=hidden]), select, textarea')]
        .filter((el) => !el.disabled && el.offsetParent !== null);

    const focusControl = (el) => {
        el.focus();
        if (el.tagName === 'INPUT') {
            try { el.select(); } catch { /* not selectable */ }
        }
    };

    // Blazor re-renders asynchronously after an event, so poll briefly for the DOM change we are waiting on.
    const waitFor = (test, done, timeoutMs = 2000) => {
        const start = performance.now();
        const tick = () => {
            const result = test();
            if (result) { done(result); return; }
            if (performance.now() - start < timeoutMs) requestAnimationFrame(tick);
        };
        tick();
    };

    document.addEventListener('keydown', (e) => {
        const target = e.target;
        if (!(target instanceof HTMLElement) || !target.closest('.line-table')) return;

        const combo = target.closest('.material-combobox');
        if (combo && target.tagName === 'INPUT') {
            const options = [...combo.querySelectorAll('.material-menu .material-option')];
            if (options.length === 0) return;

            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                const current = options.findIndex((o) => o.classList.contains('is-active'));
                const next = e.key === 'ArrowDown'
                    ? (current + 1) % options.length
                    : (current <= 0 ? options.length - 1 : current - 1);
                options.forEach((o) => o.classList.remove('is-active'));
                options[next].classList.add('is-active');
                options[next].scrollIntoView({ block: 'nearest' });
            } else if (e.key === 'Enter') {
                const typed = target.value.trim();
                const pick = options.find((o) => o.classList.contains('is-active'))
                    ?? options.find((o) => o.querySelector('.record-code')?.textContent.trim() === typed)
                    ?? (options.length === 1 ? options[0] : null);
                if (pick) {
                    e.preventDefault();
                    pick.click();
                }
            }
            return;
        }

        // Enter in any other field of the row moves to the next field in that row.
        if (e.key === 'Enter' && (target.tagName === 'INPUT' || target.tagName === 'SELECT')) {
            const row = target.closest('tr');
            const controls = row ? rowControls(row) : [];
            const index = controls.indexOf(target);
            if (index >= 0 && index < controls.length - 1) {
                e.preventDefault();
                focusControl(controls[index + 1]);
            }
        }
    });

    document.addEventListener('input', (e) => {
        // A new search text gives a new list: drop any stale highlight.
        if (e.target instanceof HTMLElement && e.target.closest('.material-combobox')) {
            e.target.closest('.material-combobox').querySelectorAll('.material-option.is-active')
                .forEach((o) => o.classList.remove('is-active'));
        }
    });

    document.addEventListener('click', (e) => {
        if (!(e.target instanceof HTMLElement)) return;

        // Material chosen (mouse click or the keyboard path above): continue to the Qty field of the same row.
        const option = e.target.closest('.material-option');
        const combo = option?.closest('.material-combobox');
        const row = option?.closest('tr');
        if (option && combo && row) {
            const input = combo.querySelector('input');
            waitFor(() => !row.querySelector('.material-menu .material-option'), () => {
                const controls = rowControls(row);
                const index = controls.indexOf(input);
                if (index >= 0 && index < controls.length - 1) focusControl(controls[index + 1]);
            });
            return;
        }

        const addLine = e.target.closest('[data-add-line]');
        const table = document.querySelector('.line-table');
        if (addLine && table) {
            const before = table.querySelectorAll('tbody tr').length;
            waitFor(() => {
                const rows = table.querySelectorAll('tbody tr');
                return rows.length > before ? rows[rows.length - 1] : null;
            }, (newRow) => {
                const input = newRow.querySelector('.material-combobox input');
                if (input) focusControl(input);
            });
        }
    });
})();

// A form that posts to the server (login, change password, ...) must only be submitted once: a double click or
// Enter + click sends a second POST whose antiforgery token no longer matches the (now signed-in) user and is
// rejected. Swallow repeat submits, and re-arm the form when the page is restored or enhanced navigation re-renders it.
(function () {
    const armed = new WeakSet();
    document.addEventListener('submit', (e) => {
        const form = e.target;
        if (!(form instanceof HTMLFormElement) || (form.method || '').toLowerCase() !== 'post') return;
        if (armed.has(form)) {
            e.preventDefault();
            return;
        }
        armed.add(form);
        setTimeout(() => armed.delete(form), 4000);
    }, true);
    window.addEventListener('pageshow', (e) => { if (e.persisted) location.reload(); });
})();

// The Ask Nexa chat window can be dragged by its title bar (mouse or touch). The spot is remembered; double-click the bar to put it back.
(function () {
    const KEY = 'nexa.panel.pos';
    const read = () => { try { return JSON.parse(localStorage.getItem(KEY) || 'null'); } catch { return null; } };
    const write = (v) => { try { v ? localStorage.setItem(KEY, JSON.stringify(v)) : localStorage.removeItem(KEY); } catch { /* storage blocked: the spot just isn't remembered */ } };

    const clamp = (panel, left, top) => {
        const maxL = Math.max(0, window.innerWidth - panel.offsetWidth);
        const maxT = Math.max(0, window.innerHeight - 48);
        return { left: Math.min(Math.max(0, left), maxL), top: Math.min(Math.max(0, top), maxT) };
    };

    const place = (panel, pos) => {
        const p = clamp(panel, pos.left, pos.top);
        panel.style.left = p.left + 'px';
        panel.style.top = p.top + 'px';
        panel.style.right = 'auto';
        panel.style.bottom = 'auto';
        return p;
    };

    const reset = (panel) => { panel.style.left = panel.style.top = panel.style.right = panel.style.bottom = ''; write(null); };

    // The panel is created each time the chat opens: put it back where the user left it.
    new MutationObserver(() => {
        const panel = document.querySelector('.ai-fab-panel');
        if (panel && !panel.dataset.dragReady) {
            panel.dataset.dragReady = '1';
            const saved = read();
            if (saved) place(panel, saved);
        }
    }).observe(document.body, { childList: true, subtree: true });

    let drag = null;
    document.addEventListener('pointerdown', (e) => {
        const head = e.target.closest && e.target.closest('.ai-fab-head');
        if (!head || e.target.closest('a, button') || (e.pointerType === 'mouse' && e.button !== 0)) return;
        const panel = head.closest('.ai-fab-panel');
        if (!panel) return;
        const r = panel.getBoundingClientRect();
        drag = { panel, head, dx: e.clientX - r.left, dy: e.clientY - r.top, id: e.pointerId };
        head.setPointerCapture(e.pointerId);
        e.preventDefault();
    });
    document.addEventListener('pointermove', (e) => {
        if (!drag || e.pointerId !== drag.id) return;
        drag.last = place(drag.panel, { left: e.clientX - drag.dx, top: e.clientY - drag.dy });
    });
    const end = (e) => {
        if (!drag || e.pointerId !== drag.id) return;
        if (drag.last) write(drag.last);
        drag = null;
    };
    document.addEventListener('pointerup', end);
    document.addEventListener('pointercancel', end);
    document.addEventListener('dblclick', (e) => {
        const head = e.target.closest && e.target.closest('.ai-fab-head');
        if (head && !e.target.closest('a, button')) reset(head.closest('.ai-fab-panel'));
    });
    window.addEventListener('resize', () => {
        const panel = document.querySelector('.ai-fab-panel');
        if (panel && panel.style.left) place(panel, { left: parseFloat(panel.style.left), top: parseFloat(panel.style.top) });
    });
})();

// Login page: the eye button in the password field shows or hides the typed password.
document.addEventListener('click', (e) => {
    const btn = e.target.closest && e.target.closest('[data-toggle-password]');
    if (!btn) return;
    const input = document.getElementById(btn.getAttribute('data-toggle-password'));
    if (!input) return;
    const show = input.type === 'password';
    input.type = show ? 'text' : 'password';
    btn.setAttribute('aria-pressed', show ? 'true' : 'false');
    btn.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
    const icon = btn.querySelector('i');
    if (icon) icon.className = show ? 'bi bi-eye' : 'bi bi-eye-slash';
});

// Choosing a menu link closes the mobile menu straight away (group buttons that only expand a section stay open).
document.addEventListener('click', (e) => {
    const link = e.target.closest && e.target.closest('.sidebar .nav-scrollable a[href]');
    if (link && window.godrejWms && window.godrejWms.closeMobileNav) {
        window.godrejWms.closeMobileNav();
    }
});
