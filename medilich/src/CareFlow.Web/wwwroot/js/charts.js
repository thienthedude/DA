(() => {
    "use strict";

    const NS = "http://www.w3.org/2000/svg";
    function svgEl(tag, attrs = {}) {
        const el = document.createElementNS(NS, tag);
        for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, String(v));
        return el;
    }

    function isDark() {
        return document.documentElement.getAttribute("data-theme") === "dark";
    }

    function renderStackedBarChart(containerId, data) {
        const host = document.getElementById(containerId);
        if (!host || !Array.isArray(data) || data.length === 0) return;

        const w = 680, h = 254, padL = 36, padR = 16, padT = 20, padB = 38;
        const chartW = w - padL - padR;
        const chartH = h - padT - padB;
        const maxVal = Math.max(4, ...data.map(d => d.total));
        const niceMax = Math.ceil(maxVal / 4) * 4;
        const svg = svgEl("svg", { viewBox: `0 0 ${w} ${h}`, style: "width:100%;height:auto;overflow:visible;" });

        const defs = svgEl("defs");
        const mkGrad = (id, c1, c2) => {
            const g = svgEl("linearGradient", { id, x1: "0%", y1: "0%", x2: "0%", y2: "100%" });
            g.appendChild(svgEl("stop", { offset: "0%", "stop-color": c1 }));
            g.appendChild(svgEl("stop", { offset: "100%", "stop-color": c2 }));
            defs.appendChild(g);
        };
        mkGrad("cfBarConfirmed", "#22d3ee", "#0d9488");
        mkGrad("cfBarPending", "#fbbf24", "#d97706");
        mkGrad("cfBarCancelled", "#fb7185", "#be123c");
        svg.appendChild(defs);

        for (let i = 0; i <= 4; i++) {
            const val = (niceMax / 4) * i;
            const y = padT + chartH - (chartH * i) / 4;
            svg.appendChild(svgEl("line", {
                x1: padL, y1: y, x2: w - padR, y2: y,
                stroke: "var(--border)", "stroke-dasharray": i === 0 ? "" : "3 5"
            }));
            const txt = svgEl("text", { x: padL - 8, y: y + 4, "text-anchor": "end", fill: "var(--muted)", "font-size": 11, "font-family": "var(--font-mono)" });
            txt.textContent = Math.round(val);
            svg.appendChild(txt);
        }

        const step = chartW / data.length;
        const barW = Math.max(14, Math.min(38, step * 0.54));

        data.forEach((d, idx) => {
            const x = padL + idx * step + (step - barW) / 2;
            let cursorY = padT + chartH;
            [
                { count: d.confirmed, fill: "url(#cfBarConfirmed)", label: "Đã xác nhận" },
                { count: d.pending, fill: "url(#cfBarPending)", label: "Chờ xác nhận" },
                { count: d.cancelled, fill: "url(#cfBarCancelled)", label: "Đã hủy" }
            ].forEach(seg => {
                if (seg.count <= 0) return;
                const segH = Math.max(3, (seg.count / niceMax) * chartH);
                cursorY -= segH;
                const rect = svgEl("rect", {
                    x, y: cursorY, width: barW, height: segH, rx: 5, fill: seg.fill, opacity: 0.94,
                    style: `transform-box:fill-box;transform-origin:bottom;animation:cfBarGrow 0.65s cubic-bezier(0.16,1,0.3,1) ${idx * 45}ms both;`
                });
                const title = svgEl("title");
                title.textContent = `${d.label} · ${seg.label}: ${seg.count}`;
                rect.appendChild(title);
                svg.appendChild(rect);
            });

            if (d.total > 0) {
                const topTxt = svgEl("text", {
                    x: x + barW / 2, y: cursorY - 6, "text-anchor": "middle",
                    fill: "var(--ink)", "font-size": 11, "font-weight": 700, "font-family": "var(--font-mono)"
                });
                topTxt.textContent = d.total;
                svg.appendChild(topTxt);
            }

            if (data.length <= 12 || idx % Math.ceil(data.length / 10) === 0) {
                const xTxt = svgEl("text", { x: x + barW / 2, y: padT + chartH + 21, "text-anchor": "middle", fill: "var(--muted)", "font-size": 11 });
                xTxt.textContent = d.label;
                svg.appendChild(xTxt);
            }
        });

        host.innerHTML = "";
        host.appendChild(svg);
    }

    function renderDonutChart(containerId, slices, totalLabel) {
        const host = document.getElementById(containerId);
        if (!host) return;
        const total = slices.reduce((sum, s) => sum + s.value, 0);
        const size = 216, cx = size / 2, cy = size / 2, r = 76, sw = 22;
        const circ = 2 * Math.PI * r;

        const svg = svgEl("svg", { viewBox: `0 0 ${size} ${size}`, style: "width:216px;height:216px;display:block;margin:0 auto;overflow:visible;" });
        svg.appendChild(svgEl("circle", { cx, cy, r, fill: "none", stroke: "var(--bg-subtle)", "stroke-width": sw }));

        let offset = 0;
        if (total > 0) {
            slices.forEach((s, idx) => {
                if (s.value <= 0) return;
                const len = (s.value / total) * circ;
                const seg = svgEl("circle", {
                    cx, cy, r, fill: "none", stroke: s.color, "stroke-width": sw, "stroke-linecap": "butt",
                    "stroke-dasharray": `${len} ${circ - len}`,
                    "stroke-dashoffset": -offset,
                    transform: `rotate(-90 ${cx} ${cy})`,
                    style: `filter:drop-shadow(0 0 6px ${s.color}44);transition:opacity 0.2s ease;animation:cfFadeScale 0.55s ease ${idx * 90}ms both;`
                });
                const title = svgEl("title");
                title.textContent = `${s.label}: ${s.value} (${Math.round((s.value / total) * 100)}%)`;
                seg.appendChild(title);
                svg.appendChild(seg);
                offset += len;
            });
        }

        const big = svgEl("text", { x: cx, y: cy + 4, "text-anchor": "middle", fill: "var(--ink)", "font-size": 30, "font-weight": 800, "font-family": "var(--font-mono)" });
        big.textContent = total;
        svg.appendChild(big);

        const sub = svgEl("text", { x: cx, y: cy + 24, "text-anchor": "middle", fill: "var(--muted)", "font-size": 11.5, "font-weight": 600 });
        sub.textContent = totalLabel || "Tổng lịch";
        svg.appendChild(sub);

        host.innerHTML = "";
        host.appendChild(svg);
    }

    function renderHeatmapChart(containerId, cells) {
        const host = document.getElementById(containerId);
        if (!host || !Array.isArray(cells)) return;

        host.dataset.heatmapCells = JSON.stringify(cells);

        const dark = isDark();
        const dowOrder = [1, 2, 3, 4, 5, 6, 0];
        const dowLabels = { 1: "Thứ 2", 2: "Thứ 3", 3: "Thứ 4", 4: "Thứ 5", 5: "Thứ 6", 6: "Thứ 7", 0: "Chủ Nhật" };
        const hours = [7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17];
        const map = new Map();
        let maxCount = 0;
        cells.forEach(c => {
            const count = Number(c.count) || 0;
            map.set(`${c.dow}-${c.hour}`, count);
            if (count > maxCount) maxCount = count;
        });

        const padL = 70, padT = 28, padR = 14, padB = 14;
        const cellW = 54, cellH = 31, gap = 6;
        const w = padL + hours.length * (cellW + gap) + padR;
        const h = padT + dowOrder.length * (cellH + gap) + padB;

        const svg = svgEl("svg", { viewBox: `0 0 ${w} ${h}`, style: "width:100%;height:auto;min-width:560px;display:block;" });

        hours.forEach((hr, col) => {
            const x = padL + col * (cellW + gap) + cellW / 2;
            const txt = svgEl("text", { x, y: 16, "text-anchor": "middle", fill: "var(--muted)", "font-size": 11, "font-weight": 650, "font-family": "var(--font-mono)" });
            txt.textContent = `${String(hr).padStart(2, "0")}:00`;
            svg.appendChild(txt);
        });

        dowOrder.forEach((dow, row) => {
            const y = padT + row * (cellH + gap);
            const rowTxt = svgEl("text", { x: padL - 10, y: y + cellH / 2 + 4, "text-anchor": "end", fill: "var(--ink-2)", "font-size": 11.5, "font-weight": 650 });
            rowTxt.textContent = dowLabels[dow];
            svg.appendChild(rowTxt);

            hours.forEach((hr, col) => {
                const x = padL + col * (cellW + gap);
                const count = map.get(`${dow}-${hr}`) || 0;
                const ratio = maxCount > 0 ? count / maxCount : 0;
                let fill = dark ? "rgba(30, 41, 59, 0.55)" : "var(--bg-subtle)";
                let textColor = "var(--muted)";
                let stroke = "var(--border)";

                if (count > 0) {
                    if (dark) {
                        if (ratio >= 0.75) { fill = "#7c3aed"; textColor = "#ffffff"; stroke = "rgba(167, 139, 250, 0.7)"; }
                        else if (ratio >= 0.45) { fill = "#0891b2"; textColor = "#ffffff"; stroke = "rgba(34, 211, 238, 0.6)"; }
                        else if (ratio >= 0.2) { fill = "#0f766e"; textColor = "#ecfeff"; stroke = "rgba(45, 212, 191, 0.45)"; }
                        else { fill = "rgba(13, 148, 136, 0.32)"; textColor = "#5eead4"; stroke = "rgba(45, 212, 191, 0.35)"; }
                    } else {
                        if (ratio >= 0.75) { fill = "#6d28d9"; textColor = "#ffffff"; stroke = "rgba(109, 40, 217, 0.45)"; }
                        else if (ratio >= 0.45) { fill = "#0891b2"; textColor = "#ffffff"; stroke = "rgba(8, 145, 178, 0.4)"; }
                        else if (ratio >= 0.2) { fill = "#14b8a6"; textColor = "#ffffff"; stroke = "rgba(20, 184, 166, 0.35)"; }
                        else { fill = "#ccfbf1"; textColor = "#0f766e"; stroke = "rgba(13, 148, 136, 0.28)"; }
                    }
                }

                const rect = svgEl("rect", { x, y, width: cellW, height: cellH, rx: 7, fill, stroke, "stroke-width": 1 });
                const title = svgEl("title");
                title.textContent = `${dowLabels[dow]} · ${String(hr).padStart(2, "0")}:00–${String(hr + 1).padStart(2, "0")}:00: ${count} lượt đặt`;
                rect.appendChild(title);
                svg.appendChild(rect);

                const valTxt = svgEl("text", {
                    x: x + cellW / 2, y: y + cellH / 2 + 4, "text-anchor": "middle",
                    fill: textColor, "font-size": 11.5, "font-weight": count > 0 ? 750 : 500, "font-family": "var(--font-mono)"
                });
                valTxt.textContent = count > 0 ? String(count) : "·";
                svg.appendChild(valTxt);
            });
        });

        host.innerHTML = "";
        host.appendChild(svg);
    }

    window.addEventListener("careflow-theme-changed", () => {
        const heat = document.getElementById("peak-heatmap-chart");
        if (heat && heat.dataset.heatmapCells) {
            try { renderHeatmapChart("peak-heatmap-chart", JSON.parse(heat.dataset.heatmapCells)); } catch (_) {}
        }
    });

    window.CareFlowCharts = { renderStackedBarChart, renderDonutChart, renderHeatmapChart };
})();
