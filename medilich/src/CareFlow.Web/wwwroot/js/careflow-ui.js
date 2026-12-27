(() => {
    "use strict";

    // 1. Theme Toggle (Instant zero-flicker switch)
    const themeBtn = document.getElementById("theme-toggle");
    if (themeBtn) {
        themeBtn.addEventListener("click", () => {
            const root = document.documentElement;
            const next = root.getAttribute("data-theme") === "dark" ? "light" : "dark";
            root.classList.add("theme-switching");
            root.setAttribute("data-theme", next);
            try { localStorage.setItem("careflow-theme", next); } catch (_) {}
            window.dispatchEvent(new CustomEvent("careflow-theme-changed", { detail: { theme: next } }));
            requestAnimationFrame(() => requestAnimationFrame(() => root.classList.remove("theme-switching")));
        });
    }

    // 1b. Subtle Pointer Spotlight & Top Progress Bar + Laser Scan Feedback
    document.querySelectorAll(".kpi-card, .slot-card, .doctor-dir-card, .lookup-trust-card, .queue-room-card").forEach(card => {
        card.addEventListener("mousemove", e => {
            const r = card.getBoundingClientRect();
            card.style.setProperty("--mx", `${(e.clientX - r.left).toFixed(1)}px`);
            card.style.setProperty("--my", `${(e.clientY - r.top).toFixed(1)}px`);
        }, { passive: true });
    });

    function triggerScanPulse(targetSelector) {
        const bar = document.getElementById("page-progress-bar");
        if (bar) bar.classList.add("is-active");
        const target = targetSelector ? document.querySelector(targetSelector) : null;
        if (target) target.classList.add("is-scanning");
    }

    // 2. Mobile Navigation Drawer
    const mobileToggle = document.getElementById("mobile-menu-toggle");
    const mobileNav = document.getElementById("mobile-nav");
    if (mobileToggle && mobileNav) {
        mobileToggle.addEventListener("click", () => {
            const open = mobileNav.hasAttribute("hidden");
            if (open) mobileNav.removeAttribute("hidden");
            else mobileNav.setAttribute("hidden", "");
            mobileToggle.setAttribute("aria-expanded", String(open));
        });
    }

    // 3. Toast System
    function wireToast(toast) {
        const dismiss = () => {
            toast.classList.add("is-hiding");
            setTimeout(() => toast.remove(), 260);
        };
        const closeBtn = toast.querySelector(".toast-close");
        if (closeBtn) closeBtn.addEventListener("click", dismiss);
        setTimeout(dismiss, 5200);
    }
    document.querySelectorAll(".toast").forEach(wireToast);

    function safeRelativeUrl(url) {
        if (typeof url !== "string") return "#";
        const trimmed = url.trim();
        return trimmed.startsWith("/") && !trimmed.startsWith("//") && !/[\r\n\0]/.test(trimmed) ? trimmed : "#";
    }

    function showToast(type, message) {
        const stack = document.getElementById("toast-stack");
        if (!stack) return;
        const safeType = type === "success" || type === "danger" || type === "info" || type === "warning" ? type : "info";
        const t = document.createElement("div");
        t.className = `toast toast-${safeType}`;
        t.setAttribute("role", safeType === "danger" ? "alert" : "status");
        const iconEl = document.createElement("span");
        iconEl.className = "toast-icon";
        iconEl.textContent = safeType === "success" ? "✓" : safeType === "danger" ? "!" : "⚡";
        const bodyEl = document.createElement("div");
        bodyEl.className = "toast-body";
        bodyEl.textContent = message == null ? "" : String(message);
        const closeEl = document.createElement("button");
        closeEl.type = "button";
        closeEl.className = "toast-close";
        closeEl.setAttribute("aria-label", "Đóng");
        closeEl.textContent = "×";
        const barEl = document.createElement("span");
        barEl.className = "toast-bar";
        t.append(iconEl, bodyEl, closeEl, barEl);
        stack.appendChild(t);
        wireToast(t);
    }

    // 4. Server-Synced Live Vietnam Clock (UTC+7)
    const serverUtcAttr = document.body.getAttribute("data-server-utc-ms");
    const initialServerUtc = serverUtcAttr ? Number(serverUtcAttr) : Date.now();
    const clockSkewMs = Number.isFinite(initialServerUtc) ? initialServerUtc - Date.now() : 0;
    const DOW_VI = ["Chủ Nhật", "Thứ Hai", "Thứ Ba", "Thứ Tư", "Thứ Năm", "Thứ Sáu", "Thứ Bảy"];
    const pad2 = n => String(n).padStart(2, "0");

    function getVietnamNowDate() {
        return new Date(Date.now() + clockSkewMs + 7 * 3600 * 1000);
    }

    function updateLiveClocks() {
        const vn = getVietnamNowDate();
        const hms = `${pad2(vn.getUTCHours())}:${pad2(vn.getUTCMinutes())}:${pad2(vn.getUTCSeconds())}`;
        const dateStr = `${DOW_VI[vn.getUTCDay()]}, ${pad2(vn.getUTCDate())}/${pad2(vn.getUTCMonth() + 1)}/${vn.getUTCFullYear()}`;
        const shortDate = `${pad2(vn.getUTCDate())}/${pad2(vn.getUTCMonth() + 1)}/${vn.getUTCFullYear()}`;

        document.querySelectorAll("[data-live-clock-hms]").forEach(el => { el.textContent = hms; });
        document.querySelectorAll("[data-live-clock-date]").forEach(el => { el.textContent = dateStr; });
        document.querySelectorAll("[data-live-clock-short]").forEach(el => { el.textContent = `${hms} · ${shortDate}`; });
    }
    updateLiveClocks();
    setInterval(updateLiveClocks, 1000);

    // 5. Live Real-Time Appointment Countdowns
    function updateCountdowns() {
        const vn = getVietnamNowDate();
        const nowVnMs = vn.getTime();
        document.querySelectorAll("[data-countdown-start]").forEach(el => {
            const startStr = el.getAttribute("data-countdown-start");
            const endStr = el.getAttribute("data-countdown-end");
            if (!startStr || !endStr) return;
            const startMs = Date.parse(startStr + "Z");
            const endMs = Date.parse(endStr + "Z");
            if (!Number.isFinite(startMs) || !Number.isFinite(endMs)) return;

            if (nowVnMs >= startMs && nowVnMs < endMs) {
                el.textContent = "Đang trong giờ khám";
            } else if (nowVnMs >= endMs) {
                const diffMin = Math.floor((nowVnMs - endMs) / 60000);
                if (diffMin < 60) el.textContent = `Đã kết thúc ${diffMin} phút trước`;
                else if (diffMin < 1440) el.textContent = `Đã kết thúc ${Math.floor(diffMin / 60)} giờ trước`;
                else el.textContent = `Đã kết thúc ${Math.floor(diffMin / 1440)} ngày trước`;
            } else {
                const diffMin = Math.ceil((startMs - nowVnMs) / 60000);
                if (diffMin < 60) el.textContent = `Còn ${diffMin} phút nữa`;
                else if (diffMin < 1440) el.textContent = `Còn ${Math.floor(diffMin / 60)} giờ ${diffMin % 60} phút nữa`;
                else el.textContent = `Còn ${Math.floor(diffMin / 1440)} ngày ${Math.floor((diffMin % 1440) / 60)} giờ nữa`;
            }
        });
    }
    updateCountdowns();
    setInterval(updateCountdowns, 30000);

    // 6. Password Reveal Toggle, CapsLock Hint, Password Strength Meter & Confirm Match
    document.querySelectorAll("[data-toggle-password]").forEach(btn => {
        btn.addEventListener("click", () => {
            const input = btn.parentElement?.querySelector("input");
            if (!input) return;
            const reveal = input.type === "password";
            input.type = reveal ? "text" : "password";
            btn.setAttribute("aria-pressed", String(reveal));
            btn.classList.toggle("is-revealed", reveal);
        });
    });

    document.querySelectorAll("[data-capslock-target]").forEach(input => {
        const targetId = input.getAttribute("data-capslock-target");
        const hintEl = targetId ? document.getElementById(targetId) : null;
        if (!hintEl) return;

        const updateCapsLock = e => {
            const active = typeof e.getModifierState === "function" && e.getModifierState("CapsLock");
            if (active) {
                hintEl.textContent = "Đang bật phím Caps Lock";
                hintEl.hidden = false;
            } else {
                hintEl.hidden = true;
                hintEl.textContent = "";
            }
        };

        input.addEventListener("keydown", updateCapsLock);
        input.addEventListener("keyup", updateCapsLock);
        input.addEventListener("blur", () => {
            hintEl.hidden = true;
            hintEl.textContent = "";
        });
    });

    function evaluatePasswordStrength(val) {
        if (!val) return { level: 0, text: "" };
        if (val.length < 6) return { level: 1, text: "Yếu · Cần tối thiểu 6 ký tự" };

        const classes =
            (/[a-z]/.test(val) ? 1 : 0) +
            (/[A-Z]/.test(val) ? 1 : 0) +
            (/\d/.test(val) ? 1 : 0) +
            (/[^A-Za-z0-9]/.test(val) ? 1 : 0);

        if ((val.length >= 10 && classes >= 3) || (val.length >= 8 && classes === 4)) {
            return { level: 4, text: "Rất mạnh" };
        }
        if ((val.length >= 8 && classes >= 2) || (val.length >= 6 && classes >= 3)) {
            return { level: 3, text: "Khá mạnh" };
        }
        if (classes >= 2 || val.length >= 8) {
            return { level: 2, text: "Trung bình" };
        }
        return { level: 1, text: "Yếu · Nên thêm chữ hoa, số hoặc ký tự đặc biệt" };
    }

    document.querySelectorAll("[data-pw-strength-input]").forEach(input => {
        const meterId = input.getAttribute("data-pw-strength-input");
        const labelId = input.getAttribute("data-pw-strength-label");
        const meterEl = meterId ? document.getElementById(meterId) : null;
        const labelEl = labelId ? document.getElementById(labelId) : null;
        if (!meterEl || !labelEl) return;

        const syncStrength = () => {
            const { level, text } = evaluatePasswordStrength(input.value || "");
            meterEl.dataset.level = String(level);
            labelEl.textContent = text;
            meterEl.hidden = level === 0;
        };

        input.addEventListener("input", syncStrength);
        if (input.value) syncStrength();
    });

    document.querySelectorAll("[data-pw-confirm-for]").forEach(confirmInput => {
        const sourceId = confirmInput.getAttribute("data-pw-confirm-for");
        const targetId = confirmInput.getAttribute("data-pw-match-target");
        const sourceInput = sourceId
            ? (document.getElementById(sourceId) || confirmInput.form?.querySelector(`[name="${sourceId}"]`))
            : null;
        const matchEl = targetId ? document.getElementById(targetId) : null;
        if (!sourceInput || !matchEl) return;

        const syncMatch = () => {
            const cf = confirmInput.value || "";
            if (!cf) {
                matchEl.dataset.state = "idle";
                matchEl.textContent = "";
                matchEl.hidden = true;
                return;
            }
            if ((sourceInput.value || "") === cf) {
                matchEl.dataset.state = "match";
                matchEl.textContent = "Mật khẩu xác nhận khớp";
            } else {
                matchEl.dataset.state = "mismatch";
                matchEl.textContent = "Mật khẩu xác nhận chưa khớp";
            }
            matchEl.hidden = false;
        };

        confirmInput.addEventListener("input", syncMatch);
        sourceInput.addEventListener("input", syncMatch);
        if (confirmInput.value) syncMatch();
    });

    // 7. Dynamic Specialty -> Doctor Dropdown Filtering
    const specialtySelect = document.getElementById("specialtyId");
    const doctorSelect = document.getElementById("doctorId");
    let syncDoctorOptions = null;
    if (specialtySelect && doctorSelect) {
        const groups = Array.from(doctorSelect.querySelectorAll("optgroup"));
        if (groups.length > 0) {
            syncDoctorOptions = () => {
                const previous = doctorSelect.value;
                groups.forEach(g => g.remove());
                const selected = groups.find(g => g.dataset.specialty === specialtySelect.value);
                if (selected) doctorSelect.append(selected);
                doctorSelect.value = Array.from(doctorSelect.options).some(o => o.value === previous) ? previous : "";
            };
            specialtySelect.addEventListener("change", syncDoctorOptions);
            syncDoctorOptions();
        }
    }

    // 8. Specialty Chips, Date Strip, Session Switcher & Quick Time Chips (US-01)
    const searchForm = document.getElementById("schedule-search-form");
    const dayInput = document.getElementById("day");
    const timeInput = document.getElementById("preferredTime");
    const sessionInput = document.getElementById("session-input");
    const modeInput = document.getElementById("mode-input");

    document.querySelectorAll("[data-pick-specialty]").forEach(btn => {
        btn.addEventListener("click", () => {
            if (!specialtySelect || !searchForm) return;
            specialtySelect.value = btn.getAttribute("data-pick-specialty") || "";
            if (syncDoctorOptions) syncDoctorOptions();
            if (doctorSelect) doctorSelect.value = "";
            triggerScanPulse("#ket-qua");
            searchForm.submit();
        });
    });
    document.querySelectorAll("[data-pick-day]").forEach(btn => {
        btn.addEventListener("click", () => {
            if (!dayInput || !searchForm) return;
            dayInput.value = btn.getAttribute("data-pick-day") || "";
            triggerScanPulse("#ket-qua");
            searchForm.submit();
        });
    });
    document.querySelectorAll("[data-pick-session]").forEach(btn => {
        btn.addEventListener("click", () => {
            if (!sessionInput || !searchForm) return;
            sessionInput.value = btn.getAttribute("data-pick-session") || "All";
            triggerScanPulse("#ket-qua");
            searchForm.submit();
        });
    });
    document.querySelectorAll("[data-pick-time]").forEach(btn => {
        btn.addEventListener("click", () => {
            if (!timeInput || !searchForm) return;
            timeInput.value = btn.getAttribute("data-pick-time") || "09:00";
            triggerScanPulse("#ket-qua");
            searchForm.submit();
        });
    });
    document.querySelectorAll("[data-pick-mode]").forEach(btn => {
        btn.addEventListener("click", () => {
            if (!modeInput || !searchForm) return;
            modeInput.value = btn.getAttribute("data-pick-mode") || "Balanced";
            triggerScanPulse("#ket-qua");
            searchForm.submit();
        });
    });

    // 9. Animated SVG Score Rings
    function animateScoreRings(root = document) {
        const circ = 2 * Math.PI * 26;
        root.querySelectorAll("[data-score-ring]").forEach(circle => {
            const score = Math.max(0, Math.min(100, Number(circle.getAttribute("data-score-ring")) || 0));
            circle.style.strokeDasharray = String(circ);
            circle.style.strokeDashoffset = String(circ * (1 - score / 100));
        });
    }
    requestAnimationFrame(() => animateScoreRings());

    // 10. Animated KPI Counters
    const counters = document.querySelectorAll("[data-count-to]");
    if (counters.length > 0) {
        const animateCounter = el => {
            const target = parseFloat(el.getAttribute("data-count-to") || "0");
            const suffix = el.getAttribute("data-count-suffix") || "";
            const decimals = Number(el.getAttribute("data-count-decimals") || "0");
            const startTs = performance.now();
            const step = now => {
                const progress = Math.max(0, Math.min(1, (now - startTs) / 640));
                const val = target * (1 - Math.pow(1 - progress, 3));
                el.textContent = (decimals > 0 ? val.toFixed(decimals) : Math.round(val).toString()) + suffix;
                if (progress < 1) requestAnimationFrame(step);
            };
            requestAnimationFrame(step);
        };
        if ("IntersectionObserver" in window) {
            const io = new IntersectionObserver(entries => {
                entries.forEach(entry => {
                    if (entry.isIntersecting) { animateCounter(entry.target); io.unobserve(entry.target); }
                });
            }, { threshold: 0.2 });
            counters.forEach(el => io.observe(el));
        } else counters.forEach(animateCounter);
    }

    // 11. Drawers & Modals
    function openOverlay(id) {
        const el = document.getElementById(id);
        if (!el) return;
        closeAllOverlays();
        el.classList.add("is-open");
        el.setAttribute("aria-hidden", "false");
        document.body.style.overflow = "hidden";
        const focusTarget = el.querySelector("input:not([type=hidden]), textarea, select, button.btn-primary");
        if (focusTarget) setTimeout(() => {
            if (el.classList.contains("is-open")) focusTarget.focus();
        }, 120);
    }

    function closeAllOverlays() {
        document.querySelectorAll(".overlay-backdrop.is-open").forEach(el => {
            el.classList.remove("is-open");
            el.setAttribute("aria-hidden", "true");
        });
        document.body.style.overflow = "";
    }

    function hasOpenOverlay() {
        return !!document.querySelector(".overlay-backdrop.is-open");
    }

    document.querySelectorAll("[data-open-overlay]").forEach(btn => {
        btn.addEventListener("click", () => openOverlay(btn.getAttribute("data-open-overlay")));
    });
    document.querySelectorAll("[data-close-overlay]").forEach(btn => btn.addEventListener("click", closeAllOverlays));
    document.querySelectorAll(".overlay-backdrop").forEach(b => b.addEventListener("click", e => { if (e.target === b) closeAllOverlays(); }));
    document.addEventListener("keydown", e => { if (e.key === "Escape") { closeAllOverlays(); closeNotifPopover(); } });

    // 12. Booking Drawer, Pending Slot Restoration (US-04) & Searchable Patient Picker (US-09)
    function populateAndOpenBookingDrawer(d) {
        const setVal = (id, val) => { const el = document.getElementById(id); if (el) el.value = val || ""; };
        const setText = (id, val) => { const el = document.getElementById(id); if (el) el.textContent = val || ""; };
        setVal("book-doctor-id", d.doctorId);
        setVal("book-shift-id", d.shiftId);
        setVal("book-start", d.startIso);
        setVal("book-end", d.endIso);
        setVal("book-preferred", d.preferredIso);
        setVal("book-score", d.score);
        setText("drawer-time-range", `${d.startHm} – ${d.endHm}`);
        setText("drawer-day-label", d.dayLabel);
        setText("drawer-doctor-name", d.doctorName);
        setText("drawer-doctor-sub", `${d.doctorTitle} · Phòng ${d.room}`);
        setText("drawer-reason-text", d.reason);
        openOverlay("booking-drawer");
    }

    function bindBookButtons(root = document) {
        const bookingDrawer = document.getElementById("booking-drawer");
        if (bookingDrawer) {
            root.querySelectorAll("[data-book-slot]").forEach(btn => {
                if (btn.dataset.bound === "1") return;
                btn.dataset.bound = "1";
                btn.addEventListener("click", () => populateAndOpenBookingDrawer(btn.dataset));
            });
        }
        // Save guest's chosen slot across Login/Register (US-04)
        root.querySelectorAll("[data-save-pending-slot]").forEach(link => {
            if (link.dataset.bound === "1") return;
            link.dataset.bound = "1";
            link.addEventListener("click", () => {
                try { sessionStorage.setItem("careflow-pending-slot", JSON.stringify({ ...link.dataset })); } catch (_) {}
            });
        });
    }
    bindBookButtons();

    // Auto-restore pending slot right after Login/Register
    if (document.getElementById("booking-drawer")) {
        try {
            const raw = sessionStorage.getItem("careflow-pending-slot");
            if (raw) {
                sessionStorage.removeItem("careflow-pending-slot");
                const saved = JSON.parse(raw);
                if (saved && saved.startIso && saved.doctorId) {
                    const matchBtn = document.querySelector(`[data-book-slot][data-doctor-id="${saved.doctorId}"][data-start-iso="${saved.startIso}"]`);
                    if (matchBtn) {
                        populateAndOpenBookingDrawer(matchBtn.dataset);
                        showToast("info", "Đã khôi phục đúng khung giờ bạn chọn trước khi đăng nhập.");
                    } else {
                        populateAndOpenBookingDrawer(saved);
                    }
                }
            }
        } catch (_) {}
    }

    // Searchable Patient Picker in Admin Booking Drawer (US-09)
    const patFilterInput = document.getElementById("patient-quick-filter");
    const patSelect = document.getElementById("patientId");
    if (patFilterInput && patSelect && patSelect.tagName === "SELECT") {
        const allOptions = Array.from(patSelect.options).map(o => ({ value: o.value, text: o.textContent || "" }));
        patFilterInput.addEventListener("input", () => {
            const q = patFilterInput.value.trim().toLowerCase();
            patSelect.innerHTML = "";
            const filtered = q ? allOptions.filter(o => o.text.toLowerCase().includes(q)) : allOptions;
            filtered.forEach((o, idx) => {
                const opt = document.createElement("option");
                opt.value = o.value;
                opt.textContent = o.text;
                if (idx === 0) opt.selected = true;
                patSelect.appendChild(opt);
            });
        });
    }

    document.querySelectorAll("[data-cancel-visit]").forEach(btn => {
        btn.addEventListener("click", () => {
            const idInput = document.getElementById("cancel-visit-id");
            const stampInput = document.getElementById("cancel-visit-stamp");
            const labelEl = document.getElementById("cancel-visit-label");
            if (idInput) idInput.value = btn.dataset.visitId || "";
            if (stampInput) stampInput.value = btn.dataset.visitStamp || "";
            if (labelEl) labelEl.textContent = btn.dataset.visitLabel || "";
            openOverlay("cancel-modal");
        });
    });

    document.querySelectorAll("[data-rate-visit]").forEach(btn => {
        btn.addEventListener("click", () => {
            const idInput = document.getElementById("feedback-visit-id");
            const labelEl = document.getElementById("feedback-visit-label");
            const commentEl = document.getElementById("feedback-comment");
            const currentRating = Number(btn.dataset.currentRating || "5");
            if (idInput) idInput.value = btn.dataset.visitId || "";
            if (labelEl) labelEl.textContent = btn.dataset.visitLabel || "";
            if (commentEl) commentEl.value = btn.dataset.currentComment || "";
            const radio = document.getElementById(`rate-star-${Math.max(1, Math.min(5, currentRating))}`);
            if (radio) radio.checked = true;
            openOverlay("feedback-modal");
        });
    });

    // 13. Real-Time Notification Bell Center (US-11)
    const notifBtn = document.getElementById("notif-bell-btn");
    const notifPopover = document.getElementById("notif-popover");
    const notifList = document.getElementById("notif-list");
    const notifBadge = document.getElementById("notif-unread-badge");
    const notifMarkAll = document.getElementById("notif-mark-all");
    let notifLoaded = false;

    function closeNotifPopover() {
        if (!notifPopover || !notifBtn) return;
        notifPopover.setAttribute("hidden", "");
        notifBtn.setAttribute("aria-expanded", "false");
    }

    function updateNotifBadge(count) {
        if (!notifBadge) return;
        const n = Math.max(0, Number(count) || 0);
        notifBadge.textContent = n > 9 ? "9+" : String(n);
        if (n > 0) notifBadge.removeAttribute("hidden");
        else notifBadge.setAttribute("hidden", "");
    }

    function renderNotifications(items) {
        if (!notifList) return;
        notifList.innerHTML = "";
        if (!Array.isArray(items) || items.length === 0) {
            const empty = document.createElement("div");
            empty.className = "notif-empty";
            empty.textContent = "Bạn chưa có thông báo mới.";
            notifList.appendChild(empty);
            return;
        }
        const allowedCategories = new Set(["info", "success", "warning", "danger"]);
        items.forEach(item => {
            const row = document.createElement("a");
            row.className = `notif-item ${item.isRead ? "" : "is-unread"}`;
            const safeLink = safeRelativeUrl(item.linkUrl);
            row.href = safeLink;
            const dt = item.createdAtVietnam ? item.createdAtVietnam.replace("T", " ").slice(0, 16) : "";
            const safeCat = allowedCategories.has(item.category) ? item.category : "info";
            const dotCol = document.createElement("div");
            dotCol.className = "notif-dot-col";
            const dot = document.createElement("span");
            dot.className = `notif-cat-dot cat-${safeCat}`;
            dotCol.appendChild(dot);
            const content = document.createElement("div");
            content.className = "notif-content";
            const titleEl = document.createElement("strong");
            titleEl.className = "notif-title";
            titleEl.textContent = item.title || "";
            const bodyEl = document.createElement("p");
            bodyEl.className = "notif-body";
            bodyEl.textContent = item.body || "";
            const timeEl = document.createElement("span");
            timeEl.className = "notif-time";
            timeEl.textContent = dt;
            content.append(titleEl, bodyEl, timeEl);
            row.append(dotCol, content);
            row.addEventListener("click", async e => {
                if (!item.isRead) {
                    try { await fetch(`/api/v1/notifications/${item.id}/read`, { method: "POST" }); } catch (_) {}
                }
                if (safeLink === "#") {
                    e.preventDefault();
                    row.classList.remove("is-unread");
                    loadNotifications();
                }
            });
            notifList.appendChild(row);
        });
    }

    async function loadNotifications() {
        if (document.body.getAttribute("data-is-auth") !== "1" || !notifBtn) return;
        try {
            const resp = await fetch("/api/v1/notifications?take=20", { cache: "no-store" });
            if (!resp.ok) return;
            const data = await resp.json();
            updateNotifBadge(data.unreadCount);
            renderNotifications(data.items);
            notifLoaded = true;
        } catch (_) {}
    }

    if (notifBtn && notifPopover) {
        loadNotifications();
        notifBtn.addEventListener("click", e => {
            e.stopPropagation();
            const isHidden = notifPopover.hasAttribute("hidden");
            if (isHidden) {
                notifPopover.removeAttribute("hidden");
                notifBtn.setAttribute("aria-expanded", "true");
                if (!notifLoaded) loadNotifications();
            } else {
                closeNotifPopover();
            }
        });
        document.addEventListener("click", e => {
            const wrap = document.getElementById("notif-wrap");
            if (wrap && !wrap.contains(e.target)) closeNotifPopover();
        });
        if (notifMarkAll) {
            notifMarkAll.addEventListener("click", async () => {
                try {
                    await fetch("/api/v1/notifications/read-all", { method: "POST" });
                    loadNotifications();
                } catch (_) {}
            });
        }
    }

    function pushLiveNotification(evt) {
        loadNotifications();
        if (evt && evt.title) {
            showToast(evt.category === "success" ? "success" : "info", `${evt.title}: ${evt.body || ""}`);
        }
    }

    // 14. Global Command Palette Ctrl+K (US-03)
    const cmdTrigger = document.getElementById("cmd-palette-trigger");
    const cmdModal = document.getElementById("cmd-palette-modal");
    const cmdInput = document.getElementById("cmd-search-input");
    const cmdResults = document.getElementById("cmd-search-results");
    let cmdTimer = null;
    let cmdActiveIdx = 0;

    async function fetchQuickSearch(q) {
        if (!cmdResults) return;
        try {
            const resp = await fetch(`/api/v1/search/quick?q=${encodeURIComponent(q || "")}`, { cache: "no-store" });
            if (!resp.ok) return;
            const items = await resp.json();
            cmdResults.innerHTML = "";
            cmdActiveIdx = 0;
            if (!Array.isArray(items) || items.length === 0) {
                const div = document.createElement("div");
                div.className = "cmd-empty";
                div.textContent = "Không tìm thấy kết quả phù hợp.";
                cmdResults.appendChild(div);
                return;
            }
            let lastGroup = "";
            items.forEach((item, idx) => {
                if (item.group !== lastGroup) {
                    lastGroup = item.group;
                    const gEl = document.createElement("div");
                    gEl.className = "cmd-group-label";
                    gEl.textContent = lastGroup;
                    cmdResults.appendChild(gEl);
                }
                const a = document.createElement("a");
                a.href = safeRelativeUrl(item.url);
                a.className = `cmd-item ${idx === 0 ? "is-selected" : ""}`;
                const main = document.createElement("div");
                main.className = "cmd-item-main";
                const strongEl = document.createElement("strong");
                strongEl.textContent = item.title || "";
                const smallEl = document.createElement("small");
                smallEl.textContent = item.subtitle || "";
                main.append(strongEl, smallEl);
                const badgeEl = document.createElement("span");
                badgeEl.className = "pill pill-neutral";
                badgeEl.textContent = item.badge || "";
                a.append(main, badgeEl);
                cmdResults.appendChild(a);
            });
        } catch (_) {}
    }

    function openCmdPalette() {
        if (!cmdModal || !cmdInput) return;
        openOverlay("cmd-palette-modal");
        cmdInput.value = "";
        fetchQuickSearch("");
    }

    if (cmdTrigger && cmdModal && cmdInput) {
        cmdTrigger.addEventListener("click", openCmdPalette);
        document.addEventListener("keydown", e => {
            if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
                e.preventDefault();
                openCmdPalette();
            }
        });
        cmdInput.addEventListener("input", () => {
            clearTimeout(cmdTimer);
            cmdTimer = setTimeout(() => fetchQuickSearch(cmdInput.value), 160);
        });
        cmdInput.addEventListener("keydown", e => {
            const links = Array.from(cmdResults?.querySelectorAll(".cmd-item") || []);
            if (links.length === 0) return;
            if (e.key === "ArrowDown") {
                e.preventDefault();
                links[cmdActiveIdx]?.classList.remove("is-selected");
                cmdActiveIdx = (cmdActiveIdx + 1) % links.length;
                links[cmdActiveIdx]?.classList.add("is-selected");
                links[cmdActiveIdx]?.scrollIntoView({ block: "nearest" });
            } else if (e.key === "ArrowUp") {
                e.preventDefault();
                links[cmdActiveIdx]?.classList.remove("is-selected");
                cmdActiveIdx = (cmdActiveIdx - 1 + links.length) % links.length;
                links[cmdActiveIdx]?.classList.add("is-selected");
                links[cmdActiveIdx]?.scrollIntoView({ block: "nearest" });
            } else if (e.key === "Enter") {
                e.preventDefault();
                links[cmdActiveIdx]?.click();
            }
        });
    }

    // 15. Form Confirmation ([data-confirm]) + Submit Loading State + Laser Scan Trigger
    document.querySelectorAll("form").forEach(form => {
        form.addEventListener("submit", e => {
            const confirmMsg = form.getAttribute("data-confirm") || e.submitter?.getAttribute?.("data-confirm");
            if (confirmMsg && !window.confirm(confirmMsg)) {
                e.preventDefault();
                return;
            }
            const scanTarget = form.getAttribute("data-scan-target");
            triggerScanPulse(scanTarget);
            const btn = form.querySelector("button[type=submit][data-loading-text]");
            if (btn && !btn.classList.contains("is-loading")) {
                btn.classList.add("is-loading");
                btn.textContent = btn.getAttribute("data-loading-text") || "Đang xử lý...";
            }
        });
    });

    // 16. One-Click Copy Booking Code ([data-copy-text])
    document.addEventListener("click", async e => {
        const btn = e.target.closest("[data-copy-text]");
        if (!btn) return;
        const text = btn.getAttribute("data-copy-text") || "";
        if (!text) return;

        let copied = false;
        try {
            if (navigator.clipboard && window.isSecureContext) {
                await navigator.clipboard.writeText(text);
                copied = true;
            }
        } catch (_) {}

        if (!copied) {
            try {
                const ta = document.createElement("textarea");
                ta.value = text;
                ta.setAttribute("readonly", "");
                ta.style.position = "fixed";
                ta.style.opacity = "0";
                document.body.appendChild(ta);
                ta.select();
                copied = document.execCommand("copy");
                ta.remove();
            } catch (_) {}
        }

        if (copied) {
            if (!btn.dataset.origLabel) btn.dataset.origLabel = btn.textContent || "Sao chép";
            btn.textContent = "Đã chép ✓";
            btn.classList.add("is-copied");
            const prevTimer = Number(btn.dataset.copyTimer || 0);
            if (prevTimer) clearTimeout(prevTimer);
            const timer = setTimeout(() => {
                btn.textContent = btn.dataset.origLabel || "Sao chép";
                btn.classList.remove("is-copied");
            }, 1800);
            btn.dataset.copyTimer = String(timer);
            showToast("success", `Đã sao chép mã: ${text}`);
        } else {
            showToast("danger", "Không thể sao chép tự động, vui lòng bôi đen mã để sao chép.");
        }
    });

    const normalizeViText = s => (s || "")
        .toLowerCase()
        .normalize("NFD")
        .replace(/[\u0300-\u036f]/g, "")
        .replace(/đ/g, "d");

    // 17. Live Client-Side Filter on Staff Check-In Pending Table (#checkin-pending-filter)
    const checkinFilter = document.getElementById("checkin-pending-filter");
    if (checkinFilter) {
        const table = document.getElementById("checkin-pending-table") || document.querySelector(".checkin-pending-table");
        const emptyRow = document.getElementById("checkin-filter-empty");
        const countBadge = document.getElementById("checkin-visible-count");

        checkinFilter.addEventListener("input", () => {
            if (!table) return;
            const q = normalizeViText(checkinFilter.value.trim());
            const rows = Array.from(table.querySelectorAll("tbody tr[data-checkin-row]"));
            let visible = 0;
            rows.forEach(row => {
                const haystack = normalizeViText(row.getAttribute("data-search-text") || row.textContent || "");
                const match = !q || haystack.includes(q);
                row.hidden = !match;
                if (match) visible++;
            });
            if (emptyRow) emptyRow.hidden = visible > 0 || rows.length === 0;
            if (countBadge) countBadge.textContent = q ? `${visible}/${rows.length} phù hợp` : `${rows.length} chờ tiếp đón`;
        });
    }

    // 17b. Complete / Update Clinical Summary Modal (#complete-visit-modal) & Follow-up Date Chips
    const completeModal = document.getElementById("complete-visit-modal");
    if (completeModal) {
        const form = document.getElementById("complete-visit-form");
        const visitIdInput = document.getElementById("cv-visit-id");
        const visitLabelEl = document.getElementById("cv-visit-label");
        const modalTitleEl = document.getElementById("cv-modal-title");
        const diagnosisInput = document.getElementById("cv-diagnosis");
        const adviceInput = document.getElementById("cv-advice");
        const followupInput = document.getElementById("cv-followup");
        const defaultAction = form?.getAttribute("action") || "";
        const defaultTitle = modalTitleEl?.textContent || "Hoàn tất khám & Ghi kết quả";

        const getVnTodayIso = () => {
            const vn = getVietnamNowDate();
            return `${vn.getUTCFullYear()}-${pad2(vn.getUTCMonth() + 1)}-${pad2(vn.getUTCDate())}`;
        };

        document.addEventListener("click", e => {
            const trigger = e.target.closest("[data-open-complete-modal]");
            if (!trigger) return;
            const d = trigger.dataset;
            if (form) {
                const targetAction = d.formAction || d.action || defaultAction;
                if (targetAction) form.setAttribute("action", targetAction);
            }
            if (visitIdInput) visitIdInput.value = d.visitId || "";
            if (visitLabelEl) visitLabelEl.textContent = d.visitLabel || "";
            if (modalTitleEl) modalTitleEl.textContent = d.modalTitle || defaultTitle;
            if (diagnosisInput) diagnosisInput.value = d.visitDiagnosis ?? d.diagnosis ?? "";
            if (adviceInput) adviceInput.value = d.visitAdvice ?? d.advice ?? d.doctorAdvice ?? "";
            if (followupInput) followupInput.value = d.visitFollowup ?? d.followup ?? d.followUp ?? d.followUpDate ?? "";
            completeModal.dataset.baseDay = d.baseDay || getVnTodayIso();
            openOverlay("complete-visit-modal");
        });

        completeModal.querySelectorAll("[data-followup-days]").forEach(btn => {
            btn.addEventListener("click", () => {
                if (!followupInput) return;
                const days = Number(btn.getAttribute("data-followup-days"));
                if (!Number.isFinite(days) || days <= 0) {
                    followupInput.value = "";
                    return;
                }
                const baseStr = completeModal.dataset.baseDay || getVnTodayIso();
                const parts = baseStr.split("-").map(Number);
                let dt;
                if (parts.length === 3 && parts.every(Number.isFinite)) {
                    dt = new Date(Date.UTC(parts[0], parts[1] - 1, parts[2]));
                } else {
                    const vn = getVietnamNowDate();
                    dt = new Date(Date.UTC(vn.getUTCFullYear(), vn.getUTCMonth(), vn.getUTCDate()));
                }
                dt.setUTCDate(dt.getUTCDate() + days);
                followupInput.value = `${dt.getUTCFullYear()}-${pad2(dt.getUTCMonth() + 1)}-${pad2(dt.getUTCDate())}`;
            });
        });
    }

    // 17c. Walk-in Fast Check-In Modal (#walkin-modal): Tabs, Diacritic Patient Filter & Specialty -> Doctor Cascade
    const walkinModal = document.getElementById("walkin-modal");
    if (walkinModal) {
        const tabButtons = Array.from(walkinModal.querySelectorAll("[data-walkin-tab]"));
        const panes = Array.from(walkinModal.querySelectorAll("[data-walkin-pane]"));

        const shouldBeRequired = el =>
            el.getAttribute("data-walkin-required") === "1" ||
            el.id === "walkin-existing-patient" ||
            el.id === "walkin-new-name" ||
            el.id === "walkin-new-phone";

        const activateWalkinTab = mode => {
            tabButtons.forEach(btn => {
                const isActive = btn.getAttribute("data-walkin-tab") === mode;
                btn.classList.toggle("active", isActive);
                btn.setAttribute("aria-selected", String(isActive));
            });
            panes.forEach(pane => {
                const isActive = pane.getAttribute("data-walkin-pane") === mode;
                pane.hidden = !isActive;
                pane.querySelectorAll("input, select, textarea").forEach(ctrl => {
                    ctrl.disabled = !isActive;
                    if (isActive && shouldBeRequired(ctrl)) {
                        ctrl.required = true;
                    } else {
                        ctrl.required = false;
                    }
                });
            });
        };

        tabButtons.forEach(btn => {
            btn.addEventListener("click", () => {
                const mode = btn.getAttribute("data-walkin-tab") || "existing";
                activateWalkinTab(mode);
            });
        });

        const initialTab = tabButtons.find(b => b.classList.contains("active"))?.getAttribute("data-walkin-tab") || "existing";
        activateWalkinTab(initialTab);

        // Diacritic-insensitive patient filter
        const walkinFilter = document.getElementById("walkin-patient-filter");
        const walkinPatientSelect = document.getElementById("walkin-existing-patient");
        if (walkinFilter && walkinPatientSelect && walkinPatientSelect.tagName === "SELECT") {
            const rawOptions = Array.from(walkinPatientSelect.options).map(o => ({
                value: o.value,
                text: o.textContent || "",
                norm: normalizeViText(o.textContent || "")
            }));
            const placeholderOpt = rawOptions.find(o => o.value === "") || null;
            const patientOpts = rawOptions.filter(o => o.value !== "");

            walkinFilter.addEventListener("input", () => {
                const prev = walkinPatientSelect.value;
                const q = normalizeViText(walkinFilter.value.trim());
                const matches = q ? patientOpts.filter(o => o.norm.includes(q)) : patientOpts;

                walkinPatientSelect.innerHTML = "";
                if (!q && placeholderOpt) {
                    const ph = document.createElement("option");
                    ph.value = "";
                    ph.textContent = placeholderOpt.text;
                    walkinPatientSelect.appendChild(ph);
                }

                if (matches.length === 0) {
                    const none = document.createElement("option");
                    none.value = "";
                    none.textContent = "Không tìm thấy hồ sơ phù hợp";
                    none.disabled = true;
                    none.selected = true;
                    walkinPatientSelect.appendChild(none);
                    return;
                }

                matches.forEach((item, idx) => {
                    const opt = document.createElement("option");
                    opt.value = item.value;
                    opt.textContent = item.text;
                    if (item.value === prev || (q && idx === 0)) {
                        opt.selected = true;
                    }
                    walkinPatientSelect.appendChild(opt);
                });
            });
        }

        // Specialty -> Doctor cascading filter
        const walkinSpecialty = document.getElementById("walkin-specialty");
        const walkinDoctor = document.getElementById("walkin-doctor");
        if (walkinSpecialty && walkinDoctor && walkinDoctor.tagName === "SELECT") {
            const optGroups = Array.from(walkinDoctor.querySelectorAll("optgroup"));
            if (optGroups.length > 0) {
                const syncWalkinDoctors = () => {
                    const prev = walkinDoctor.value;
                    const specVal = walkinSpecialty.value;
                    optGroups.forEach(g => g.remove());
                    if (!specVal) {
                        optGroups.forEach(g => walkinDoctor.append(g));
                    } else {
                        const match = optGroups.find(g => g.dataset.specialty === specVal);
                        if (match) walkinDoctor.append(match);
                    }
                    walkinDoctor.value = Array.from(walkinDoctor.options).some(o => o.value === prev) ? prev : "";
                };
                walkinSpecialty.addEventListener("change", syncWalkinDoctors);
                syncWalkinDoctors();
            } else {
                const allDocOpts = Array.from(walkinDoctor.options).map(o => ({
                    value: o.value,
                    text: o.textContent || "",
                    spec: o.dataset.specialty || ""
                }));
                const syncFlatDoctors = () => {
                    const prev = walkinDoctor.value;
                    const specVal = walkinSpecialty.value;
                    walkinDoctor.innerHTML = "";
                    allDocOpts.forEach(o => {
                        if (!o.value || !specVal || o.spec === specVal) {
                            const opt = document.createElement("option");
                            opt.value = o.value;
                            opt.textContent = o.text;
                            if (o.spec) opt.dataset.specialty = o.spec;
                            walkinDoctor.appendChild(opt);
                        }
                    });
                    walkinDoctor.value = Array.from(walkinDoctor.options).some(o => o.value === prev) ? prev : "";
                };
                walkinSpecialty.addEventListener("change", syncFlatDoctors);
                syncFlatDoctors();
            }
        }
    }

    // 18. Register Lightweight PWA Service Worker (Android Emulator / Mobile App Mode)
    if ("serviceWorker" in navigator) {
        window.addEventListener("load", () => {
            navigator.serviceWorker.register("/sw.js").catch(() => {});
        });
    }

    window.CareFlowUI = {
        toast: showToast,
        openOverlay,
        closeAllOverlays,
        hasOpenOverlay,
        animateScoreRings,
        bindBookButtons,
        updateCountdowns,
        pushLiveNotification,
        refreshNotifications: loadNotifications
    };
})();
