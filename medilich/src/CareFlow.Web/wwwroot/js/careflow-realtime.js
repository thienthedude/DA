(() => {
    "use strict";

    // Zero-dependency native WebSocket client speaking ASP.NET Core SignalR JSON Hub Protocol v1 (/hubs/schedule)
    const RECORD_SEP = "\x1e";
    const CHIME_STORAGE_KEY = "careflow-queue-chime";
    let ws = null;
    let retryDelay = 1200;
    let chimeEnabled = false;
    let audioCtx = null;

    function getAudioContext() {
        const Ctx = window.AudioContext || window.webkitAudioContext;
        if (!Ctx) return null;
        if (!audioCtx) audioCtx = new Ctx();
        if (audioCtx.state === "suspended") {
            audioCtx.resume().catch(() => {});
        }
        return audioCtx;
    }

    function playClinicChime() {
        try {
            const ctx = getAudioContext();
            if (!ctx) return;
            const now = ctx.currentTime;
            const notes = [
                { freq: 523.25, start: 0, dur: 0.32 },
                { freq: 659.25, start: 0.22, dur: 0.43 }
            ];
            notes.forEach(n => {
                const osc = ctx.createOscillator();
                const gain = ctx.createGain();
                osc.type = "sine";
                osc.frequency.setValueAtTime(n.freq, now + n.start);
                gain.gain.setValueAtTime(0.0001, now + n.start);
                gain.gain.linearRampToValueAtTime(0.14, now + n.start + 0.025);
                gain.gain.exponentialRampToValueAtTime(0.001, now + n.start + n.dur);
                osc.connect(gain);
                gain.connect(ctx.destination);
                osc.start(now + n.start);
                osc.stop(now + n.start + n.dur + 0.02);
            });
        } catch (_) {}
    }

    function syncChimeButton(btn) {
        if (!btn) return;
        btn.classList.toggle("is-on", chimeEnabled);
        btn.setAttribute("aria-pressed", String(chimeEnabled));
        const labelEl = btn.querySelector("[data-chime-label]");
        if (labelEl) {
            labelEl.textContent = chimeEnabled ? "Chuông gọi số: Bật" : "Chuông gọi số: Tắt";
        } else {
            btn.textContent = chimeEnabled ? "🔔 Chuông gọi số: Bật" : "🔕 Chuông gọi số: Tắt";
        }
    }

    function initChimeToggle() {
        const btn = document.getElementById("queue-chime-toggle");
        if (!btn) return;

        try {
            chimeEnabled = sessionStorage.getItem(CHIME_STORAGE_KEY) === "1";
        } catch (_) {
            chimeEnabled = false;
        }
        syncChimeButton(btn);

        if (chimeEnabled) {
            const unlockOnce = () => {
                getAudioContext();
                window.removeEventListener("pointerdown", unlockOnce);
                window.removeEventListener("keydown", unlockOnce);
            };
            window.addEventListener("pointerdown", unlockOnce, { passive: true });
            window.addEventListener("keydown", unlockOnce, { passive: true });
        }

        btn.addEventListener("click", () => {
            chimeEnabled = !chimeEnabled;
            try {
                sessionStorage.setItem(CHIME_STORAGE_KEY, chimeEnabled ? "1" : "0");
            } catch (_) {}
            syncChimeButton(btn);
            if (chimeEnabled) {
                getAudioContext();
                playClinicChime();
                window.CareFlowUI?.toast("info", "Đã bật âm báo gọi số phòng chờ.");
            }
        });
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initChimeToggle);
    } else {
        initChimeToggle();
    }

    function setConnectionStatus(connected) {
        const dot = document.getElementById("realtime-dot");
        const label = document.getElementById("realtime-label");
        if (dot) dot.classList.toggle("reconnecting", !connected);
        if (label) label.textContent = connected ? "Trực tuyến" : "Đang kết nối...";
    }

    async function handleScheduleChanged(evt) {
        const page = document.body.getAttribute("data-realtime-page");
        const summary = evt?.summary || "Lịch khám vừa được cập nhật theo thời gian thực.";

        if (window.CareFlowUI) {
            window.CareFlowUI.toast("info", `Đồng bộ trực tiếp: ${summary}`);
        }

        // Update Date Strip badges immediately via REST API when on home portal (non-disruptive, zero jarring reload!)
        if (page === "home") {
            const spec = document.getElementById("specialtyId")?.value;
            const doc = document.getElementById("doctorId")?.value || "";
            const day = document.getElementById("day")?.value || "";
            const pref = document.getElementById("preferredTime")?.value || "09:00";
            const sess = document.getElementById("session-input")?.value || "All";
            const mode = document.getElementById("mode-input")?.value || "Balanced";

            try {
                const params = new URLSearchParams({ specialtyId: spec || "1", day, preferredTime: pref, session: sess, mode });
                if (doc) params.set("doctorId", doc);
                const resp = await fetch(`/api/v1/schedule/slots?${params.toString()}`, { cache: "no-store" });
                if (resp.ok) {
                    const data = await resp.json();
                    if (Array.isArray(data.dayStrip)) {
                        data.dayStrip.forEach(item => {
                            const chip = document.querySelector(`[data-pick-day="${item.day}"]`);
                            if (!chip) return;
                            const pill = chip.querySelector(".slot-pill");
                            if (pill) pill.textContent = item.freeSlotsCount > 0 ? `${item.freeSlotsCount} chỗ` : "Hết chỗ";
                            chip.classList.toggle("soldout", item.freeSlotsCount === 0);
                        });
                    }
                    const countEl = document.getElementById("live-slot-count");
                    if (countEl) countEl.textContent = `${data.totalAvailable} khung giờ khả dụng`;
                }
            } catch (_) {}

            const banner = document.getElementById("live-sync-banner");
            if (banner) {
                const msg = banner.querySelector("[data-sync-msg]");
                if (msg) msg.textContent = `${summary} · Số khung trống đã cập nhật, bấm để tải lại danh sách.`;
                banner.classList.add("visible");
            }
            return;
        }

        // On Dashboard, Appointments, Doctor Schedule, Check-In Desk, Audit Logs: show non-disruptive refresh banner
        if (page === "dashboard" || page === "appointments" || page === "doctor" || page === "checkin" || page === "audit") {
            const wsBanner = document.getElementById("workspace-sync-banner");
            if (wsBanner) {
                const msg = wsBanner.querySelector("[data-sync-msg]");
                if (msg) msg.textContent = `${summary} · Có dữ liệu mới.`;
                wsBanner.classList.add("visible");
            }
        }
    }

    function renderQueueBoardRooms(container, rooms) {
        container.innerHTML = "";
        if (!Array.isArray(rooms) || rooms.length === 0) {
            const empty = document.createElement("div");
            empty.className = "empty-hero";
            empty.style.gridColumn = "1 / -1";
            empty.innerHTML = "<h3>Chưa có phòng khám nào hoạt động</h3><p>Số thứ tự từng phòng sẽ tự động hiển thị khi lễ tân tiếp đón mã QR.</p>";
            container.appendChild(empty);
            return;
        }
        const pad2 = n => String(n).padStart(2, "0");
        const formatHm = iso => (typeof iso === "string" && iso.length >= 16 ? iso.slice(11, 16) : "");

        rooms.forEach(room => {
            const isServingActive = Boolean(room.isServingActive || room.currentServing?.isInProgress);
            const card = document.createElement("article");
            card.className = `queue-room-card ${room.currentServing ? "is-active-room" : ""}${isServingActive ? " is-serving-now" : ""}`;

            const head = document.createElement("header");
            head.className = "queue-room-head";
            const titleWrap = document.createElement("div");
            const title = document.createElement("strong");
            title.className = "queue-room-title";
            title.textContent = `Phòng ${room.clinicRoom}`;
            const sub = document.createElement("span");
            sub.className = "queue-room-sub";
            sub.textContent = `${room.specialtyName} · ${room.doctorName}`;
            titleWrap.append(title, sub);
            const pill = document.createElement("span");
            pill.className = `pill ${isServingActive ? "pill-teal" : room.currentServing ? "pill-sky" : "pill-neutral"}`;
            pill.textContent = isServingActive ? "Đang khám" : room.currentServing ? "Chờ vào phòng" : "Đang chờ";
            head.append(titleWrap, pill);
            card.appendChild(head);

            if (room.currentServing) {
                const cur = room.currentServing;
                const nowBox = document.createElement("div");
                nowBox.className = "queue-now-box";
                const lbl = document.createElement("span");
                lbl.className = "queue-now-label";
                lbl.textContent = isServingActive ? "ĐANG KHÁM TẠI PHÒNG" : "CHUẨN BỊ MỜI VÀO PHÒNG";
                const row = document.createElement("div");
                row.className = "queue-now-row";
                const num = document.createElement("strong");
                num.className = "queue-now-num";
                num.textContent = `#${pad2(cur.queueNumber)}`;
                const metaWrap = document.createElement("div");
                const nameEl = document.createElement("div");
                nameEl.className = "queue-now-name";
                nameEl.textContent = cur.maskedPatientName;
                const codeEl = document.createElement("div");
                codeEl.className = "queue-now-meta";
                const slotHm = formatHm(cur.slotStart);
                const startedHm = formatHm(cur.startedAtVietnam);
                if (isServingActive && startedHm) {
                    codeEl.textContent = `Vào khám lúc ${startedHm}${slotHm ? ` · Hẹn ${slotHm}` : ""}`;
                } else {
                    codeEl.textContent = `Mã ${cur.bookingCode}${slotHm ? ` · Hẹn ${slotHm}` : ""}`;
                }
                metaWrap.append(nameEl, codeEl);
                row.append(num, metaWrap);
                nowBox.append(lbl, row);
                card.appendChild(nowBox);

                const waitList = Array.isArray(room.waitingList) ? room.waitingList : [];
                if (waitList.length > 0) {
                    const nextLbl = document.createElement("div");
                    nextLbl.className = "queue-next-label";
                    nextLbl.textContent = `TIẾP THEO (${waitList.length})`;
                    const ul = document.createElement("ul");
                    ul.className = "queue-wait-list";
                    waitList.slice(0, 6).forEach(w => {
                        const li = document.createElement("li");
                        const n = document.createElement("span");
                        n.className = "queue-wait-num";
                        n.textContent = `#${pad2(w.queueNumber)}`;
                        const nm = document.createElement("span");
                        nm.className = "queue-wait-name";
                        nm.textContent = w.maskedPatientName;
                        const est = document.createElement("span");
                        est.className = "queue-wait-est";
                        est.textContent = `Chờ ~${w.estimatedWaitMinutes} phút`;
                        li.append(n, nm, est);
                        ul.appendChild(li);
                    });
                    card.append(nextLbl, ul);
                } else {
                    const idle = document.createElement("div");
                    idle.className = "queue-idle-note";
                    idle.textContent = "Không còn bệnh nhân đang chờ tiếp theo.";
                    card.appendChild(idle);
                }
            } else {
                const idle = document.createElement("div");
                idle.className = "queue-idle-note";
                idle.style.cssText = "padding:26px 12px;text-align:center;";
                idle.textContent = "Chưa có lượt tiếp đón trong ngày.";
                card.appendChild(idle);
            }
            container.appendChild(card);
        });
    }

    async function handleQueueChanged(evt) {
        const page = document.body.getAttribute("data-realtime-page");
        const eventType = evt?.eventType || "CHECKED_IN";

        if (chimeEnabled && (eventType === "CALLED_IN" || eventType === "CHECKED_IN")) {
            playClinicChime();
        }

        if (evt && window.CareFlowUI) {
            const numStr = String(evt.queueNumber || 1).padStart(2, "0");
            if (eventType === "CALLED_IN") {
                window.CareFlowUI.toast("success", `Phòng ${evt.clinicRoom} · Đang mời số #${numStr} (${evt.maskedPatientName}) vào khám`);
            } else if (eventType === "COMPLETED") {
                window.CareFlowUI.toast("info", `Phòng ${evt.clinicRoom} · Hoàn tất lượt khám số #${numStr}`);
            } else if (eventType === "NO_SHOW") {
                window.CareFlowUI.toast("info", `Phòng ${evt.clinicRoom} · Đã cập nhật vắng mặt số #${numStr}`);
            } else {
                window.CareFlowUI.toast("success", `Phòng ${evt.clinicRoom} · Đã tiếp đón số #${numStr} (${evt.maskedPatientName})`);
            }
        }

        if (page === "queueboard") {
            const container = document.getElementById("queue-board-container");
            const header = document.querySelector("[data-queue-board-day]");
            if (!container) return;
            const day = header?.getAttribute("data-queue-board-day") || "";
            try {
                const resp = await fetch(`/api/v1/queue/board${day ? `?day=${encodeURIComponent(day)}` : ""}`, { cache: "no-store" });
                if (resp.ok) {
                    const data = await resp.json();
                    renderQueueBoardRooms(container, data.rooms || []);
                }
            } catch (_) {}
        } else if (page === "checkin") {
            const wsBanner = document.getElementById("workspace-sync-banner");
            if (wsBanner) {
                const msg = wsBanner.querySelector("[data-sync-msg]");
                if (msg) msg.textContent = "Trạng thái hàng đợi vừa thay đổi · Bấm để cập nhật danh sách.";
                wsBanner.classList.add("visible");
            }
        }
    }

    async function connectSignalR() {
        try {
            setConnectionStatus(false);
            const negResp = await fetch("/hubs/schedule/negotiate?negotiateVersion=1", { method: "POST" });
            if (!negResp.ok) throw new Error("Negotiate failed");
            const neg = await negResp.json();
            const token = neg.connectionToken || neg.connectionId;
            if (!token) throw new Error("Missing connection token");

            const proto = window.location.protocol === "https:" ? "wss:" : "ws:";
            const wsUrl = `${proto}//${window.location.host}/hubs/schedule?id=${encodeURIComponent(token)}`;
            ws = new WebSocket(wsUrl);

            ws.onopen = () => {
                ws.send(JSON.stringify({ protocol: "json", version: 1 }) + RECORD_SEP);
            };

            ws.onmessage = event => {
                if (typeof event.data !== "string") return;
                const frames = event.data.split(RECORD_SEP).filter(Boolean);
                for (const raw of frames) {
                    let msg;
                    try { msg = JSON.parse(raw); } catch { continue; }

                    if (msg.type === undefined && !msg.error) {
                        retryDelay = 1200;
                        setConnectionStatus(true);
                        continue;
                    }
                    if (msg.type === 6) {
                        if (ws && ws.readyState === WebSocket.OPEN) {
                            ws.send(JSON.stringify({ type: 6 }) + RECORD_SEP);
                        }
                        continue;
                    }
                    if (msg.type === 1 && Array.isArray(msg.arguments)) {
                        if (msg.target === "ScheduleChanged") {
                            handleScheduleChanged(msg.arguments[0]);
                        } else if (msg.target === "UserNotification") {
                            window.CareFlowUI?.pushLiveNotification(msg.arguments[0]);
                        } else if (msg.target === "QueueChanged") {
                            handleQueueChanged(msg.arguments[0]);
                        }
                    }
                }
            };

            ws.onclose = () => {
                setConnectionStatus(false);
                scheduleReconnect();
            };

            ws.onerror = () => {
                try { ws.close(); } catch (_) {}
            };
        } catch (_) {
            setConnectionStatus(false);
            scheduleReconnect();
        }
    }

    function scheduleReconnect() {
        setTimeout(connectSignalR, retryDelay);
        retryDelay = Math.min(15000, Math.round(retryDelay * 1.6));
    }

    if ("WebSocket" in window) {
        connectSignalR();
    }

    window.CareFlowRealtime = {
        playClinicChime
    };
})();
