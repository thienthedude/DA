(() => {
    "use strict";

    const reducedMotion = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

    function initNeuralCanvas(canvas) {
        if (canvas.dataset.neuralReady === "1") return;
        const ctx = canvas.getContext("2d");
        const parent = canvas.parentElement;
        if (!ctx || !parent) return;
        canvas.dataset.neuralReady = "1";

        let width = 0;
        let height = 0;
        let dpr = Math.min(window.devicePixelRatio || 1, 2);
        let nodes = [];
        let pulses = [];
        let mouse = { x: -9999, y: -9999, active: false };
        let rafId = 0;
        let running = !reducedMotion;

        function seedNodes() {
            const area = width * height;
            const targetCount = Math.max(22, Math.min(54, Math.round(area / 10500)));
            nodes = [];
            for (let i = 0; i < targetCount; i++) {
                const huePick = i % 3;
                nodes.push({
                    x: Math.random() * width,
                    y: Math.random() * height,
                    vx: (Math.random() - 0.5) * 0.45,
                    vy: (Math.random() - 0.5) * 0.45,
                    r: 1.6 + Math.random() * 2.1,
                    phase: Math.random() * Math.PI * 2,
                    color: huePick === 0 ? "34, 211, 238" : huePick === 1 ? "20, 184, 166" : "167, 139, 250"
                });
            }
            pulses = [];
        }

        function drawFrame(now, animate) {
            ctx.clearRect(0, 0, width, height);

            const maxDist = Math.min(160, Math.max(104, width * 0.15));
            const maxDistSq = maxDist * maxDist;

            if (animate) {
                for (let i = 0; i < nodes.length; i++) {
                    const n = nodes[i];
                    n.x += n.vx;
                    n.y += n.vy;

                    if (n.x < 6 || n.x > width - 6) n.vx *= -1;
                    if (n.y < 6 || n.y > height - 6) n.vy *= -1;
                    n.x = Math.max(4, Math.min(width - 4, n.x));
                    n.y = Math.max(4, Math.min(height - 4, n.y));

                    if (mouse.active) {
                        const dx = mouse.x - n.x;
                        const dy = mouse.y - n.y;
                        const d2 = dx * dx + dy * dy;
                        if (d2 < 22500 && d2 > 4) {
                            n.x += dx * 0.0065;
                            n.y += dy * 0.0065;
                        }
                    }
                }
            }

            // Synaptic connections
            ctx.lineWidth = 1;
            for (let i = 0; i < nodes.length; i++) {
                const a = nodes[i];
                for (let j = i + 1; j < nodes.length; j++) {
                    const b = nodes[j];
                    const dx = a.x - b.x;
                    const dy = a.y - b.y;
                    const d2 = dx * dx + dy * dy;
                    if (d2 < maxDistSq) {
                        const alpha = (1 - Math.sqrt(d2) / maxDist) * 0.44;
                        ctx.strokeStyle = `rgba(56, 189, 248, ${alpha.toFixed(3)})`;
                        ctx.beginPath();
                        ctx.moveTo(a.x, a.y);
                        ctx.lineTo(b.x, b.y);
                        ctx.stroke();

                        if (animate && pulses.length < 14 && Math.random() < 0.0028) {
                            pulses.push({ a, b, t: 0, speed: 0.018 + Math.random() * 0.022, color: a.color });
                        }
                    }
                }
            }

            // Synaptic light pulses
            if (animate) {
                for (let i = pulses.length - 1; i >= 0; i--) {
                    const p = pulses[i];
                    p.t += p.speed;
                    if (p.t >= 1) {
                        pulses.splice(i, 1);
                        continue;
                    }
                    const px = p.a.x + (p.b.x - p.a.x) * p.t;
                    const py = p.a.y + (p.b.y - p.a.y) * p.t;
                    ctx.beginPath();
                    ctx.fillStyle = `rgba(${p.color}, 0.96)`;
                    ctx.arc(px, py, 2.5, 0, Math.PI * 2);
                    ctx.fill();
                }
            }

            // Glowing neural nodes
            const tSec = now * 0.0022;
            for (let i = 0; i < nodes.length; i++) {
                const n = nodes[i];
                const glow = 0.55 + 0.45 * Math.sin(tSec + n.phase);
                ctx.beginPath();
                ctx.fillStyle = `rgba(${n.color}, ${(0.22 * glow).toFixed(3)})`;
                ctx.arc(n.x, n.y, n.r * 3.4, 0, Math.PI * 2);
                ctx.fill();

                ctx.beginPath();
                ctx.fillStyle = `rgba(${n.color}, ${(0.78 + 0.22 * glow).toFixed(3)})`;
                ctx.arc(n.x, n.y, n.r, 0, Math.PI * 2);
                ctx.fill();
            }
        }

        function resize() {
            const rect = parent.getBoundingClientRect();
            width = Math.max(160, Math.floor(rect.width || parent.offsetWidth || 320));
            height = Math.max(120, Math.floor(rect.height || parent.offsetHeight || 220));
            dpr = Math.min(window.devicePixelRatio || 1, 2);
            canvas.width = Math.floor(width * dpr);
            canvas.height = Math.floor(height * dpr);
            ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
            seedNodes();
            drawFrame(performance.now(), false);
        }

        function tick(now) {
            if (!running) return;
            drawFrame(now, true);
            rafId = requestAnimationFrame(tick);
        }

        parent.addEventListener("mousemove", e => {
            const rect = parent.getBoundingClientRect();
            mouse.x = e.clientX - rect.left;
            mouse.y = e.clientY - rect.top;
            mouse.active = true;
        }, { passive: true });

        parent.addEventListener("mouseleave", () => {
            mouse.active = false;
        }, { passive: true });

        if ("ResizeObserver" in window) {
            const ro = new ResizeObserver(() => resize());
            ro.observe(parent);
        } else {
            window.addEventListener("resize", resize, { passive: true });
        }

        if (!reducedMotion) {
            document.addEventListener("visibilitychange", () => {
                if (document.hidden) {
                    running = false;
                    if (rafId) cancelAnimationFrame(rafId);
                } else if (!running) {
                    running = true;
                    rafId = requestAnimationFrame(tick);
                }
            });
        }

        resize();
        if (running) {
            rafId = requestAnimationFrame(tick);
        }
    }

    function boot() {
        document.querySelectorAll("canvas[data-neural-canvas]").forEach(initNeuralCanvas);
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", boot);
    } else {
        boot();
    }
})();
