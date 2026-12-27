(() => {
    "use strict";

    const STORAGE_KEY = "careflow-assistant-session-v1";
    const API_URL = "/api/v1/assistant/chat";
    const MAX_STORED_TURNS = 12;
    const MAX_HISTORY_TURNS = 6;
    const MAX_MESSAGE_LEN = 500;

    const WELCOME_TEXT =
        "Xin chào! Mình là Trợ lý đặt lịch CareFlow. Bạn muốn tìm khung giờ trống cho chuyên khoa/bác sĩ nào, hay cần hướng dẫn đổi/hủy và tra cứu lịch hẹn?";

    const DEFAULT_CHIPS = [
        "Sáng mai có giờ trống nào?",
        "Khám da liễu bác sĩ nào rảnh?",
        "Quy định đổi hoặc hủy lịch?",
        "Tra cứu mã lịch hẹn ở đâu?"
    ];

    const root = document.getElementById("cf-assistant-root");
    const fab = document.getElementById("cf-assistant-fab");
    const panel = document.getElementById("cf-assistant-panel");
    const modeEl = document.getElementById("cf-assistant-mode");
    const resetBtn = document.getElementById("cf-assistant-reset");
    const closeBtn = document.getElementById("cf-assistant-close");
    const messagesEl = document.getElementById("cf-assistant-messages");
    const chipsEl = document.getElementById("cf-assistant-chips");
    const form = document.getElementById("cf-assistant-form");
    const input = document.getElementById("cf-assistant-input");
    const sendBtn = document.getElementById("cf-assistant-send");

    if (!root || !fab || !panel || !messagesEl || !chipsEl || !form || !input || !sendBtn) {
        return;
    }

    let state = {
        turns: [],
        mode: "",
        chips: DEFAULT_CHIPS.slice()
    };
    let isSending = false;
    let activeController = null;
    let typingNode = null;

    function pad2(num) {
        return String(num).padStart(2, "0");
    }

    function parseIsoParts(value) {
        if (typeof value !== "string") return null;
        const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(value.trim());
        if (match) {
            return {
                year: match[1],
                month: match[2],
                day: match[3],
                hour: match[4],
                minute: match[5]
            };
        }
        const dt = new Date(value);
        if (Number.isNaN(dt.getTime())) return null;
        return {
            year: String(dt.getFullYear()),
            month: pad2(dt.getMonth() + 1),
            day: pad2(dt.getDate()),
            hour: pad2(dt.getHours()),
            minute: pad2(dt.getMinutes())
        };
    }

    function formatSlotTimeRange(startIso, endIso) {
        const s = parseIsoParts(startIso);
        const e = parseIsoParts(endIso);
        if (!s) return { timeRange: "", dateLabel: "" };
        const timeRange = e
            ? `${s.hour}:${s.minute} – ${e.hour}:${e.minute}`
            : `${s.hour}:${s.minute}`;
        const dateLabel = `${s.day}/${s.month}`;
        return { timeRange, dateLabel };
    }

    function isSafeRelativeUrl(url) {
        if (typeof url !== "string") return false;
        const trimmed = url.trim();
        return (
            trimmed.length > 0 &&
            trimmed.startsWith("/") &&
            !trimmed.startsWith("//") &&
            !/[\r\n\0]/.test(trimmed)
        );
    }

    function sanitizeSlot(raw) {
        if (!raw || typeof raw !== "object") return null;
        return {
            doctorName: typeof raw.doctorName === "string" ? raw.doctorName.trim() : "",
            doctorTitle: typeof raw.doctorTitle === "string" ? raw.doctorTitle.trim() : "",
            specialtyName: typeof raw.specialtyName === "string" ? raw.specialtyName.trim() : "",
            clinicRoom: typeof raw.clinicRoom === "string" ? raw.clinicRoom.trim() : "",
            start: typeof raw.start === "string" ? raw.start : "",
            end: typeof raw.end === "string" ? raw.end : "",
            matchScore: Number.isFinite(Number(raw.matchScore)) ? Math.round(Number(raw.matchScore)) : null,
            reason: typeof raw.reason === "string" ? raw.reason.trim() : "",
            quickPickUrl: isSafeRelativeUrl(raw.quickPickUrl) ? raw.quickPickUrl.trim() : ""
        };
    }

    function sanitizeTurn(raw) {
        if (!raw || typeof raw !== "object") return null;
        const role = raw.role === "user" ? "user" : "assistant";
        const content = typeof raw.content === "string" ? raw.content.trim() : "";
        if (!content) return null;
        const slots = Array.isArray(raw.suggestedSlots)
            ? raw.suggestedSlots.map(sanitizeSlot).filter(Boolean).slice(0, 6)
            : [];
        return {
            role,
            content,
            guardrailTriggered: Boolean(raw.guardrailTriggered),
            isWelcome: Boolean(raw.isWelcome),
            isError: Boolean(raw.isError),
            suggestedSlots: slots
        };
    }

    function loadSession() {
        try {
            const raw = sessionStorage.getItem(STORAGE_KEY);
            if (!raw) return false;
            const parsed = JSON.parse(raw);
            if (!parsed || !Array.isArray(parsed.turns) || parsed.turns.length === 0) {
                return false;
            }
            const turns = parsed.turns.map(sanitizeTurn).filter(Boolean).slice(-MAX_STORED_TURNS);
            if (turns.length === 0) return false;
            const chips = Array.isArray(parsed.chips)
                ? parsed.chips
                      .filter(c => typeof c === "string" && c.trim().length > 0)
                      .map(c => c.trim())
                      .slice(0, 4)
                : DEFAULT_CHIPS.slice();

            state = {
                turns,
                mode: typeof parsed.mode === "string" ? parsed.mode : "",
                chips: chips.length > 0 ? chips : DEFAULT_CHIPS.slice()
            };
            return true;
        } catch (_) {
            return false;
        }
    }

    function saveSession() {
        try {
            const payload = {
                turns: state.turns.slice(-MAX_STORED_TURNS),
                mode: state.mode,
                chips: state.chips.slice(0, 4)
            };
            sessionStorage.setItem(STORAGE_KEY, JSON.stringify(payload));
        } catch (_) {
            // Ignore storage quota or private-mode errors
        }
    }

    function setModePill(mode) {
        if (!modeEl) return;
        const normalized = typeof mode === "string" ? mode.toLowerCase() : "";
        state.mode = normalized;
        if (normalized === "gemini") {
            modeEl.textContent = "Trực tuyến";
            modeEl.setAttribute("data-mode", "gemini");
        } else if (normalized === "offline") {
            modeEl.textContent = "Hỗ trợ tức thì";
            modeEl.setAttribute("data-mode", "offline");
        } else {
            modeEl.textContent = "Sẵn sàng hỗ trợ";
            modeEl.removeAttribute("data-mode");
        }
    }

    function appendMultilineText(container, text) {
        const lines = String(text || "").split(/\r?\n/);
        lines.forEach((line, idx) => {
            if (idx > 0) {
                container.appendChild(document.createElement("br"));
            }
            container.appendChild(document.createTextNode(line));
        });
    }

    function buildSlotCard(slot) {
        const card = document.createElement("article");
        card.className = "cf-slot-mini";

        const topRow = document.createElement("div");
        topRow.className = "cf-slot-mini-top";

        const { timeRange, dateLabel } = formatSlotTimeRange(slot.start, slot.end);
        const timeWrap = document.createElement("div");
        timeWrap.className = "cf-slot-mini-time";

        const timeStrong = document.createElement("strong");
        timeStrong.textContent = timeRange || "Khung giờ trống";
        timeWrap.appendChild(timeStrong);

        if (dateLabel) {
            const dateSpan = document.createElement("span");
            dateSpan.className = "cf-slot-mini-date";
            dateSpan.textContent = dateLabel;
            timeWrap.appendChild(dateSpan);
        }
        topRow.appendChild(timeWrap);

        if (slot.matchScore !== null && slot.matchScore >= 0) {
            const scoreBadge = document.createElement("span");
            scoreBadge.className = "cf-slot-mini-score";
            scoreBadge.textContent = `${slot.matchScore}% phù hợp`;
            topRow.appendChild(scoreBadge);
        }
        card.appendChild(topRow);

        if (slot.doctorName) {
            const doctorEl = document.createElement("div");
            doctorEl.className = "cf-slot-mini-doctor";
            doctorEl.textContent = slot.doctorName;
            card.appendChild(doctorEl);
        }

        const roomText = slot.clinicRoom
            ? (/^phòng\b/i.test(slot.clinicRoom) ? slot.clinicRoom : `Phòng ${slot.clinicRoom}`)
            : "";
        const metaParts = [slot.specialtyName, roomText].filter(Boolean);
        if (metaParts.length > 0) {
            const metaEl = document.createElement("div");
            metaEl.className = "cf-slot-mini-meta";
            metaEl.textContent = metaParts.join(" · ");
            card.appendChild(metaEl);
        }

        if (slot.reason) {
            const reasonEl = document.createElement("div");
            reasonEl.className = "cf-slot-mini-reason";
            reasonEl.textContent = slot.reason;
            card.appendChild(reasonEl);
        }

        if (isSafeRelativeUrl(slot.quickPickUrl)) {
            const cta = document.createElement("a");
            cta.className = "btn btn-primary btn-sm cf-slot-mini-btn";
            cta.setAttribute("href", slot.quickPickUrl);
            cta.textContent = "Chọn khung giờ này →";
            card.appendChild(cta);
        }

        return card;
    }

    function createMessageNode(turn) {
        const wrapper = document.createElement("div");
        wrapper.className = turn.role === "user" ? "cf-msg cf-msg-user" : "cf-msg cf-msg-bot";
        if (turn.guardrailTriggered) {
            wrapper.classList.add("cf-msg-guardrail");
        }
        if (turn.isError) {
            wrapper.classList.add("cf-msg-error");
        }

        const bubble = document.createElement("div");
        bubble.className = "cf-msg-bubble";
        appendMultilineText(bubble, turn.content);
        wrapper.appendChild(bubble);

        if (turn.role !== "user" && Array.isArray(turn.suggestedSlots) && turn.suggestedSlots.length > 0) {
            const list = document.createElement("div");
            list.className = "cf-slot-mini-list";
            turn.suggestedSlots.forEach(slot => {
                list.appendChild(buildSlotCard(slot));
            });
            wrapper.appendChild(list);
        }

        return wrapper;
    }

    function scrollMessagesToBottom() {
        messagesEl.scrollTop = messagesEl.scrollHeight;
    }

    function renderAllMessages() {
        messagesEl.replaceChildren();
        state.turns.forEach(turn => {
            messagesEl.appendChild(createMessageNode(turn));
        });
        scrollMessagesToBottom();
    }

    function renderChips(chips) {
        const list = Array.isArray(chips) && chips.length > 0
            ? chips.filter(c => typeof c === "string" && c.trim().length > 0).map(c => c.trim()).slice(0, 4)
            : DEFAULT_CHIPS.slice();
        state.chips = list;
        chipsEl.replaceChildren();
        list.forEach(promptText => {
            const btn = document.createElement("button");
            btn.type = "button";
            btn.className = "cf-chip-btn";
            btn.setAttribute("data-assistant-prompt", promptText);
            btn.textContent = promptText;
            chipsEl.appendChild(btn);
        });
    }

    function showTypingIndicator() {
        removeTypingIndicator();
        const wrap = document.createElement("div");
        wrap.className = "cf-msg cf-msg-bot cf-msg-typing";
        wrap.setAttribute("aria-label", "Trợ lý đang soạn phản hồi");

        const bubble = document.createElement("div");
        bubble.className = "cf-msg-bubble";

        const dots = document.createElement("span");
        dots.className = "cf-typing-dots";
        for (let i = 0; i < 3; i += 1) {
            const dot = document.createElement("span");
            dots.appendChild(dot);
        }

        bubble.appendChild(dots);
        wrap.appendChild(bubble);
        typingNode = wrap;
        messagesEl.appendChild(wrap);
        scrollMessagesToBottom();
    }

    function removeTypingIndicator() {
        if (typingNode && typingNode.parentNode) {
            typingNode.parentNode.removeChild(typingNode);
        }
        typingNode = null;
    }

    function setBusy(busy) {
        isSending = busy;
        input.disabled = busy;
        sendBtn.disabled = busy;
        sendBtn.classList.toggle("is-loading", busy);
    }

    function appendTurn(turn) {
        state.turns.push(turn);
        if (state.turns.length > MAX_STORED_TURNS) {
            state.turns = state.turns.slice(-MAX_STORED_TURNS);
        }
        messagesEl.appendChild(createMessageNode(turn));
        scrollMessagesToBottom();
        saveSession();
    }

    function buildHistoryForRequest() {
        return state.turns
            .filter(t => !t.isWelcome && !t.isError && t.content)
            .slice(-MAX_HISTORY_TURNS)
            .map(t => ({ role: t.role, content: t.content }));
    }

    async function safeReadJson(response) {
        try {
            return await response.json();
        } catch (_) {
            return null;
        }
    }

    async function sendMessage(rawText) {
        const message = String(rawText || "").trim().slice(0, MAX_MESSAGE_LEN);
        if (!message || isSending) {
            if (!message) input.focus();
            return;
        }

        const history = buildHistoryForRequest();

        appendTurn({
            role: "user",
            content: message,
            guardrailTriggered: false,
            isWelcome: false,
            isError: false,
            suggestedSlots: []
        });

        input.value = "";
        setBusy(true);
        showTypingIndicator();

        const controller = new AbortController();
        activeController = controller;

        try {
            const response = await fetch(API_URL, {
                method: "POST",
                headers: {
                    "Content-Type": "application/json",
                    "Accept": "application/json"
                },
                body: JSON.stringify({ message, history }),
                signal: controller.signal
            });

            if (activeController !== controller) return;

            const data = await safeReadJson(response);
            removeTypingIndicator();

            if (!response.ok) {
                const serverError = data && typeof data.error === "string" ? data.error.trim() : "";
                let friendlyMessage;
                if (response.status === 429) {
                    friendlyMessage =
                        serverError || "Bạn gửi yêu cầu hơi nhanh. Vui lòng chờ một chút rồi thử lại nhé.";
                } else if (response.status === 400) {
                    friendlyMessage =
                        serverError || "Nội dung câu hỏi chưa hợp lệ. Bạn vui lòng nhập lại ngắn gọn hơn nhé.";
                } else {
                    friendlyMessage =
                        serverError || "Trợ lý đang tạm bận. Bạn vui lòng thử lại sau vài giây nhé.";
                }

                appendTurn({
                    role: "assistant",
                    content: friendlyMessage,
                    guardrailTriggered: false,
                    isWelcome: false,
                    isError: true,
                    suggestedSlots: []
                });
                return;
            }

            if (data && typeof data.mode === "string") {
                setModePill(data.mode);
            }

            const replyText =
                data && typeof data.reply === "string" && data.reply.trim().length > 0
                    ? data.reply.trim()
                    : "Mình đã nhận được câu hỏi nhưng chưa có nội dung phản hồi phù hợp. Bạn thử hỏi cụ thể hơn về chuyên khoa hoặc khung giờ muốn khám nhé.";

            const slots =
                data && Array.isArray(data.suggestedSlots)
                    ? data.suggestedSlots.map(sanitizeSlot).filter(Boolean)
                    : [];

            appendTurn({
                role: "assistant",
                content: replyText,
                guardrailTriggered: Boolean(data && data.guardrailTriggered),
                isWelcome: false,
                isError: false,
                suggestedSlots: slots
            });

            if (data && Array.isArray(data.quickSuggestions) && data.quickSuggestions.length > 0) {
                renderChips(data.quickSuggestions);
                saveSession();
            }
        } catch (err) {
            if (err && err.name === "AbortError") {
                return;
            }
            removeTypingIndicator();
            appendTurn({
                role: "assistant",
                content: "Không thể kết nối tới máy chủ lúc này. Bạn vui lòng kiểm tra mạng và thử lại nhé.",
                guardrailTriggered: false,
                isWelcome: false,
                isError: true,
                suggestedSlots: []
            });
        } finally {
            if (activeController === controller) {
                activeController = null;
                setBusy(false);
                if (!panel.hasAttribute("hidden")) {
                    input.focus();
                }
            }
        }
    }

    function isOpen() {
        return !panel.hasAttribute("hidden");
    }

    function openPanel() {
        panel.removeAttribute("hidden");
        root.classList.add("is-open");
        fab.setAttribute("aria-expanded", "true");
        scrollMessagesToBottom();
        window.setTimeout(() => {
            if (isOpen() && !input.disabled) {
                input.focus();
            }
        }, 40);
    }

    function closePanel(restoreFocus) {
        panel.setAttribute("hidden", "");
        root.classList.remove("is-open");
        fab.setAttribute("aria-expanded", "false");
        if (restoreFocus) {
            fab.focus();
        }
    }

    function resetConversation() {
        if (activeController) {
            activeController.abort();
            activeController = null;
        }
        removeTypingIndicator();
        setBusy(false);

        try {
            sessionStorage.removeItem(STORAGE_KEY);
        } catch (_) {
            // Ignore
        }

        state = {
            turns: [
                {
                    role: "assistant",
                    content: WELCOME_TEXT,
                    guardrailTriggered: false,
                    isWelcome: true,
                    isError: false,
                    suggestedSlots: []
                }
            ],
            mode: "",
            chips: DEFAULT_CHIPS.slice()
        };

        setModePill("");
        renderAllMessages();
        renderChips(DEFAULT_CHIPS);
        saveSession();
        if (isOpen()) {
            input.value = "";
            input.focus();
        }
    }

    // Initialize session state
    if (!loadSession()) {
        state = {
            turns: [
                {
                    role: "assistant",
                    content: WELCOME_TEXT,
                    guardrailTriggered: false,
                    isWelcome: true,
                    isError: false,
                    suggestedSlots: []
                }
            ],
            mode: "",
            chips: DEFAULT_CHIPS.slice()
        };
    }

    setModePill(state.mode);
    renderAllMessages();
    renderChips(state.chips);

    // Event listeners
    fab.addEventListener("click", () => {
        if (isOpen()) {
            closePanel(false);
        } else {
            openPanel();
        }
    });

    if (closeBtn) {
        closeBtn.addEventListener("click", () => closePanel(true));
    }

    if (resetBtn) {
        resetBtn.addEventListener("click", resetConversation);
    }

    form.addEventListener("submit", event => {
        event.preventDefault();
        sendMessage(input.value);
    });

    chipsEl.addEventListener("click", event => {
        const target = event.target;
        if (!(target instanceof Element)) return;
        const btn = target.closest("[data-assistant-prompt]");
        if (!btn) return;
        const promptText = btn.getAttribute("data-assistant-prompt") || "";
        if (!promptText.trim() || isSending) return;
        input.value = promptText;
        sendMessage(promptText);
    });

    document.addEventListener("keydown", event => {
        if (event.key === "Escape" && isOpen()) {
            event.preventDefault();
            closePanel(true);
        }
    });
})();
