(() => {
    "use strict";

    // Pure-JS offline ISO/IEC 18004 QR decoder (Version 1-4, Byte mode, ECC Level L, Masks 0-7)
    // plus native BarcodeDetector fast path, SVG direct path parser, and live camera scanner.

    const QR_SPECS = [
        { version: 1, size: 21, dataCodewords: 19, eccCodewords: 7, align: [] },
        { version: 2, size: 25, dataCodewords: 34, eccCodewords: 10, align: [6, 18] },
        { version: 3, size: 29, dataCodewords: 55, eccCodewords: 15, align: [6, 22] },
        { version: 4, size: 33, dataCodewords: 80, eccCodewords: 20, align: [6, 26] }
    ];

    const MASK_FNS = [
        (r, c) => ((r + c) & 1) === 0,
        (r, _c) => (r & 1) === 0,
        (_r, c) => c % 3 === 0,
        (r, c) => (r + c) % 3 === 0,
        (r, c) => (((r >> 1) + Math.floor(c / 3)) & 1) === 0,
        (r, c) => ((r * c) % 2) + ((r * c) % 3) === 0,
        (r, c) => ((((r * c) % 2) + ((r * c) % 3)) & 1) === 0,
        (r, c) => ((((r + c) % 2) + ((r * c) % 3)) & 1) === 0
    ];

    // Precompute GF(256) log/exp tables with primitive polynomial 0x11D
    const GF_EXP = new Uint8Array(512);
    const GF_LOG = new Uint8Array(256);
    {
        let x = 1;
        for (let i = 0; i < 255; i++) {
            GF_EXP[i] = x;
            GF_LOG[x] = i;
            x <<= 1;
            if (x & 0x100) x ^= 0x11d;
        }
        for (let i = 255; i < 512; i++) {
            GF_EXP[i] = GF_EXP[i - 255];
        }
    }

    function gfMul(a, b) {
        return a === 0 || b === 0 ? 0 : GF_EXP[GF_LOG[a] + GF_LOG[b]];
    }

    function gfDiv(a, b) {
        if (a === 0 || b === 0) return 0;
        return GF_EXP[(GF_LOG[a] - GF_LOG[b] + 255) % 255];
    }

    // Format info lookup: 32 valid 15-bit format codes (BCH + XOR 0x5412)
    const FORMAT_TABLE = [];
    {
        for (let data = 0; data < 32; data++) {
            let rem = data << 10;
            for (let i = 14; i >= 10; i--) {
                if ((rem >> i) & 1) rem ^= 0x537 << (i - 10);
            }
            const code = ((data << 10) | rem) ^ 0x5412;
            FORMAT_TABLE.push({ data, code, ecc: (data >> 3) & 3, mask: data & 7 });
        }
    }

    function popcount15(n) {
        let c = 0;
        let v = n & 0x7fff;
        while (v) {
            v &= v - 1;
            c++;
        }
        return c;
    }

    function extractBookingCode(rawInput) {
        if (typeof rawInput !== "string") return null;
        let trimmed = rawInput.trim();
        if (!trimmed) return null;

        if (/^CAREFLOW\|/i.test(trimmed)) {
            const parts = trimmed.split("|").filter(Boolean);
            if (parts.length >= 2) {
                trimmed = parts[1].trim();
            }
        }

        const upper = trimmed.toUpperCase();
        if (/^CF-[A-Z0-9-]{5,29}$/.test(upper) && upper.length >= 8 && upper.length <= 32) {
            return upper;
        }

        const embedded = rawInput.match(/\bCF-[A-Z0-9]{4,29}(?:-[A-Z0-9]{2,12})?\b/i);
        if (embedded) {
            const cand = embedded[0].toUpperCase();
            if (cand.length >= 8 && cand.length <= 32) return cand;
        }

        return null;
    }

    function buildFunctionMask(spec) {
        const size = spec.size;
        const fn = Array.from({ length: size }, () => new Uint8Array(size));

        const markFinder = (top, left) => {
            for (let r = -1; r <= 7; r++) {
                for (let c = -1; c <= 7; c++) {
                    const rr = top + r;
                    const cc = left + c;
                    if (rr >= 0 && cc >= 0 && rr < size && cc < size) {
                        fn[rr][cc] = 1;
                    }
                }
            }
        };

        markFinder(0, 0);
        markFinder(0, size - 7);
        markFinder(size - 7, 0);

        for (let i = 8; i < size - 8; i++) {
            fn[6][i] = 1;
            fn[i][6] = 1;
        }

        for (const r of spec.align) {
            for (const c of spec.align) {
                if (fn[r][c]) continue;
                for (let dr = -2; dr <= 2; dr++) {
                    for (let dc = -2; dc <= 2; dc++) {
                        fn[r + dr][c + dc] = 1;
                    }
                }
            }
        }

        for (let i = 0; i <= 8; i++) {
            if (i !== 6) {
                fn[8][i] = 1;
                fn[i][8] = 1;
            }
        }
        for (let i = size - 8; i < size; i++) {
            fn[8][i] = 1;
            fn[i][8] = 1;
        }
        fn[size - 8][8] = 1;
        return fn;
    }

    function readFormatMask(matrix, size) {
        let bits1 = 0;
        const pushBit = (acc, val) => (acc << 1) | (val ? 1 : 0);
        for (let i = 0; i <= 5; i++) bits1 = pushBit(bits1, matrix[8][i]);
        bits1 = pushBit(bits1, matrix[8][7]);
        bits1 = pushBit(bits1, matrix[8][8]);
        bits1 = pushBit(bits1, matrix[7][8]);
        for (let i = 9; i < 15; i++) bits1 = pushBit(bits1, matrix[14 - i][8]);

        let bits2 = 0;
        for (let i = 0; i < 7; i++) bits2 = pushBit(bits2, matrix[size - 1 - i][8]);
        for (let i = 7; i < 15; i++) bits2 = pushBit(bits2, matrix[8][size - 15 + i]);

        let best = null;
        let bestDist = 4;
        for (const entry of FORMAT_TABLE) {
            const d = Math.min(popcount15(bits1 ^ entry.code), popcount15(bits2 ^ entry.code));
            if (d < bestDist) {
                bestDist = d;
                best = entry;
            }
        }
        return best;
    }

    function rsCorrect(codewords, eccLen) {
        const n = codewords.length;
        const syn = new Uint8Array(eccLen);
        let hasError = false;
        for (let j = 0; j < eccLen; j++) {
            let s = 0;
            const a = GF_EXP[j];
            for (let i = 0; i < n; i++) {
                s = gfMul(s, a) ^ codewords[i];
            }
            syn[j] = s;
            if (s !== 0) hasError = true;
        }
        if (!hasError) return codewords;

        let C = [1];
        let B = [1];
        let L = 0;
        let m = 1;
        let b = 1;

        for (let k = 0; k < eccLen; k++) {
            let d = syn[k];
            for (let i = 1; i <= L; i++) {
                d ^= gfMul(C[i], syn[k - i]);
            }
            if (d === 0) {
                m++;
            } else {
                const T = C.slice();
                const coef = gfDiv(d, b);
                while (C.length < B.length + m) C.push(0);
                for (let i = 0; i < B.length; i++) {
                    C[i + m] ^= gfMul(coef, B[i]);
                }
                if (2 * L <= k) {
                    L = k + 1 - L;
                    B = T;
                    b = d;
                    m = 1;
                } else {
                    m++;
                }
            }
        }

        if (L === 0 || L > (eccLen >> 1)) return null;

        const errPos = [];
        const errX = [];
        for (let p = 0; p < n; p++) {
            const xInv = GF_EXP[(255 - p) % 255];
            let val = C[0];
            let xPow = xInv;
            for (let i = 1; i <= L; i++) {
                val ^= gfMul(C[i], xPow);
                xPow = gfMul(xPow, xInv);
            }
            if (val === 0) {
                errPos.push(n - 1 - p);
                errX.push(GF_EXP[p]);
            }
        }
        if (errPos.length !== L) return null;

        const omega = new Uint8Array(eccLen);
        for (let i = 0; i < eccLen; i++) {
            let acc = 0;
            for (let j = 0; j <= Math.min(i, L); j++) {
                acc ^= gfMul(C[j], syn[i - j]);
            }
            omega[i] = acc;
        }

        const out = codewords.slice();
        for (let k = 0; k < L; k++) {
            const X = errX[k];
            const xInv = gfDiv(1, X);
            let num = 0;
            let xPow = 1;
            for (let i = 0; i < eccLen; i++) {
                num ^= gfMul(omega[i], xPow);
                xPow = gfMul(xPow, xInv);
            }
            let den = 0;
            let xPowOdd = 1;
            const xInv2 = gfMul(xInv, xInv);
            for (let i = 1; i <= L; i += 2) {
                den ^= gfMul(C[i], xPowOdd);
                xPowOdd = gfMul(xPowOdd, xInv2);
            }
            if (den === 0) return null;
            out[errPos[k]] ^= gfMul(X, gfDiv(num, den));
        }

        // Verify all syndromes vanish after correction
        for (let j = 0; j < eccLen; j++) {
            let s = 0;
            const a = GF_EXP[j];
            for (let i = 0; i < n; i++) {
                s = gfMul(s, a) ^ out[i];
            }
            if (s !== 0) return null;
        }
        return out;
    }

    function decodeBytePayload(dataBytes, dataCodewords) {
        if (dataBytes.length < 2) return null;
        const mode = (dataBytes[0] >> 4) & 0x0f;
        if (mode !== 0x04) return null; // Byte mode (0100)
        const len = ((dataBytes[0] & 0x0f) << 4) | ((dataBytes[1] >> 4) & 0x0f);
        if (len <= 0 || len > dataCodewords - 2) return null;

        const out = new Uint8Array(len);
        for (let i = 0; i < len; i++) {
            const hi = (dataBytes[1 + i] & 0x0f) << 4;
            const lo = (dataBytes[2 + i] >> 4) & 0x0f;
            out[i] = hi | lo;
        }
        try {
            return new TextDecoder("utf-8", { fatal: false }).decode(out);
        } catch (_) {
            let s = "";
            for (let i = 0; i < out.length; i++) s += String.fromCharCode(out[i]);
            return s;
        }
    }

    function decodeMatrixWithMask(matrix, spec, fnMask, maskIndex, requireValidBooking) {
        const size = spec.size;
        const maskFn = MASK_FNS[maskIndex];
        const totalCodewords = spec.dataCodewords + spec.eccCodewords;
        const totalBits = totalCodewords * 8;
        const cw = new Uint8Array(totalCodewords);
        let bitIdx = 0;
        let upward = true;

        for (let right = size - 1; right >= 1 && bitIdx < totalBits; right -= 2) {
            if (right === 6) right = 5;
            for (let step = 0; step < size && bitIdx < totalBits; step++) {
                const r = upward ? (size - 1 - step) : step;
                for (let dx = 0; dx < 2 && bitIdx < totalBits; dx++) {
                    const c = right - dx;
                    if (fnMask[r][c]) continue;
                    const bit = (matrix[r][c] ? 1 : 0) ^ (maskFn(r, c) ? 1 : 0);
                    if (bit) {
                        cw[bitIdx >> 3] |= 1 << (7 - (bitIdx & 7));
                    }
                    bitIdx++;
                }
            }
            upward = !upward;
        }

        const corrected = rsCorrect(cw, spec.eccCodewords);
        if (!corrected) return null;

        const text = decodeBytePayload(corrected, spec.dataCodewords);
        if (!text) return null;
        if (requireValidBooking && !extractBookingCode(text)) return null;
        return text;
    }

    function decodeMatrix(matrix) {
        const size = matrix.length;
        const spec = QR_SPECS.find(s => s.size === size);
        if (!spec) return null;

        const fnMask = buildFunctionMask(spec);
        const fmt = readFormatMask(matrix, size);

        const maskOrder = [];
        if (fmt) maskOrder.push(fmt.mask);
        if (!maskOrder.includes(0)) maskOrder.push(0);
        for (let m = 1; m < 8; m++) {
            if (!maskOrder.includes(m)) maskOrder.push(m);
        }

        // First prefer payloads that contain a valid CareFlow booking code
        for (const m of maskOrder) {
            const text = decodeMatrixWithMask(matrix, spec, fnMask, m, true);
            if (text) return text;
        }
        // Fallback: return any valid decoded text on the primary mask
        const primaryMask = fmt ? fmt.mask : 0;
        return decodeMatrixWithMask(matrix, spec, fnMask, primaryMask, false);
    }

    function decodeSvgText(svgText) {
        if (typeof svgText !== "string" || !svgText) return null;

        // Parse CareFlow OfflineQrSvgGenerator path commands: M{x},{y}h1v1h-1z
        const coords = [];
        const pathRe = /M(\d+),(\d+)h1v1h-1z/g;
        let match;
        let minX = Infinity;
        let minY = Infinity;
        let maxX = -Infinity;
        let maxY = -Infinity;

        while ((match = pathRe.exec(svgText)) !== null) {
            const x = parseInt(match[1], 10);
            const y = parseInt(match[2], 10);
            coords.push(x, y);
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        if (coords.length >= 160) {
            const w = maxX - minX + 1;
            const h = maxY - minY + 1;
            if (w === h && QR_SPECS.some(s => s.size === w)) {
                const matrix = Array.from({ length: w }, () => new Uint8Array(w));
                for (let i = 0; i < coords.length; i += 2) {
                    matrix[coords[i + 1] - minY][coords[i] - minX] = 1;
                }
                const decoded = decodeMatrix(matrix);
                if (decoded) return decoded;
            }
        }

        return null;
    }

    // ---- Grayscale & Binarization ----
    function toGrayscale(imageData) {
        const { data, width, height } = imageData;
        const gray = new Uint8Array(width * height);
        for (let i = 0, p = 0; i < gray.length; i++, p += 4) {
            const a = data[p + 3];
            if (a < 128) {
                gray[i] = 255;
            } else {
                gray[i] = (77 * data[p] + 150 * data[p + 1] + 29 * data[p + 2]) >> 8;
            }
        }
        return gray;
    }

    function binarizeFixed(gray, threshold) {
        const bin = new Uint8Array(gray.length);
        for (let i = 0; i < gray.length; i++) {
            bin[i] = gray[i] < threshold ? 1 : 0;
        }
        return bin;
    }

    function computeOtsuThreshold(gray) {
        const hist = new Int32Array(256);
        for (let i = 0; i < gray.length; i++) hist[gray[i]]++;
        const total = gray.length;
        let sum = 0;
        for (let t = 0; t < 256; t++) sum += t * hist[t];
        let sumB = 0;
        let wB = 0;
        let maxVar = -1;
        let threshold = 128;
        for (let t = 0; t < 256; t++) {
            wB += hist[t];
            if (wB === 0) continue;
            const wF = total - wB;
            if (wF === 0) break;
            sumB += t * hist[t];
            const mB = sumB / wB;
            const mF = (sum - sumB) / wF;
            const between = wB * wF * (mB - mF) * (mB - mF);
            if (between > maxVar) {
                maxVar = between;
                threshold = t;
            }
        }
        return threshold;
    }

    function binarizeAdaptive(gray, w, h) {
        const integral = new Int32Array((w + 1) * (h + 1));
        for (let y = 0; y < h; y++) {
            let rowSum = 0;
            const yOff = y * w;
            const iRow = (y + 1) * (w + 1);
            const iPrev = y * (w + 1);
            for (let x = 0; x < w; x++) {
                rowSum += gray[yOff + x];
                integral[iRow + x + 1] = integral[iPrev + x + 1] + rowSum;
            }
        }

        const radius = Math.max(10, Math.min(48, Math.round(Math.min(w, h) / 14)));
        const bin = new Uint8Array(w * h);
        const w1 = w + 1;

        for (let y = 0; y < h; y++) {
            const y0 = Math.max(0, y - radius);
            const y1 = Math.min(h, y + radius + 1);
            const r0 = y0 * w1;
            const r1 = y1 * w1;
            const yOff = y * w;
            for (let x = 0; x < w; x++) {
                const x0 = Math.max(0, x - radius);
                const x1 = Math.min(w, x + radius + 1);
                const area = (x1 - x0) * (y1 - y0);
                const sum = integral[r1 + x1] - integral[r0 + x1] - integral[r1 + x0] + integral[r0 + x0];
                bin[yOff + x] = gray[yOff + x] * area < sum - 7 * area ? 1 : 0;
            }
        }
        return bin;
    }

    // ---- 1:1:3:1:1 Finder Pattern Detection ----
    function isFinderRatio(s0, s1, s2, s3, s4) {
        const total = s0 + s1 + s2 + s3 + s4;
        if (total < 7) return false;
        const unit = total / 7;
        const tol = unit * 0.56;
        return (
            Math.abs(s0 - unit) < tol &&
            Math.abs(s1 - unit) < tol &&
            Math.abs(s2 - 3 * unit) < 3 * tol &&
            Math.abs(s3 - unit) < tol &&
            Math.abs(s4 - unit) < tol
        );
    }

    function crossCheckVertical(bin, w, h, startY, centerX, maxCenterRun, origTotal) {
        let y = startY;
        const s = [0, 0, 0, 0, 0];

        while (y >= 0 && bin[y * w + centerX]) { s[2]++; y--; }
        if (y < 0 || s[2] > maxCenterRun * 2) return null;
        while (y >= 0 && !bin[y * w + centerX] && s[1] <= maxCenterRun) { s[1]++; y--; }
        if (y < 0 || s[1] === 0 || s[1] > maxCenterRun) return null;
        while (y >= 0 && bin[y * w + centerX] && s[0] <= maxCenterRun) { s[0]++; y--; }
        if (s[0] === 0 || s[0] > maxCenterRun) return null;

        y = startY + 1;
        while (y < h && bin[y * w + centerX]) { s[2]++; y++; }
        if (y >= h || s[2] > maxCenterRun * 2) return null;
        while (y < h && !bin[y * w + centerX] && s[3] <= maxCenterRun) { s[3]++; y++; }
        if (y >= h || s[3] === 0 || s[3] > maxCenterRun) return null;
        while (y < h && bin[y * w + centerX] && s[4] <= maxCenterRun) { s[4]++; y++; }
        if (s[4] === 0 || s[4] > maxCenterRun) return null;

        const total = s[0] + s[1] + s[2] + s[3] + s[4];
        if (Math.abs(total - origTotal) * 5 >= origTotal * 2) return null;
        if (!isFinderRatio(s[0], s[1], s[2], s[3], s[4])) return null;

        return { center: y - s[4] - s[3] - s[2] / 2, total };
    }

    function crossCheckHorizontal(bin, w, h, centerY, startX, maxCenterRun, origTotal) {
        const row = centerY * w;
        let x = startX;
        const s = [0, 0, 0, 0, 0];

        while (x >= 0 && bin[row + x]) { s[2]++; x--; }
        if (x < 0 || s[2] > maxCenterRun * 2) return null;
        while (x >= 0 && !bin[row + x] && s[1] <= maxCenterRun) { s[1]++; x--; }
        if (x < 0 || s[1] === 0 || s[1] > maxCenterRun) return null;
        while (x >= 0 && bin[row + x] && s[0] <= maxCenterRun) { s[0]++; x--; }
        if (s[0] === 0 || s[0] > maxCenterRun) return null;

        x = startX + 1;
        while (x < w && bin[row + x]) { s[2]++; x++; }
        if (x >= w || s[2] > maxCenterRun * 2) return null;
        while (x < w && !bin[row + x] && s[3] <= maxCenterRun) { s[3]++; x++; }
        if (x >= w || s[3] === 0 || s[3] > maxCenterRun) return null;
        while (x < w && bin[row + x] && s[4] <= maxCenterRun) { s[4]++; x++; }
        if (s[4] === 0 || s[4] > maxCenterRun) return null;

        const total = s[0] + s[1] + s[2] + s[3] + s[4];
        if (Math.abs(total - origTotal) * 5 >= origTotal * 2) return null;
        if (!isFinderRatio(s[0], s[1], s[2], s[3], s[4])) return null;

        return { center: x - s[4] - s[3] - s[2] / 2, total };
    }

    function findFinderPatterns(bin, w, h) {
        const clusters = [];
        const skip = Math.max(1, Math.floor(h / 420));

        const tryConfirm = (xEnd, y, s) => {
            if (!isFinderRatio(s[0], s[1], s[2], s[3], s[4])) return;
            const origTotal = s[0] + s[1] + s[2] + s[3] + s[4];
            const estX = xEnd - s[4] - s[3] - s[2] / 2;
            const ix = Math.floor(estX);
            if (ix < 0 || ix >= w) return;

            const vRes = crossCheckVertical(bin, w, h, y, ix, s[2], origTotal);
            if (!vRes) return;
            const iy = Math.floor(vRes.center);
            if (iy < 0 || iy >= h) return;

            const hRes = crossCheckHorizontal(bin, w, h, iy, ix, s[2], vRes.total);
            if (!hRes) return;

            const modSize = (vRes.total + hRes.total) / 14;
            const cx = hRes.center;
            const cy = vRes.center;

            for (const c of clusters) {
                const maxDiff = Math.max(modSize * 1.8, 4.5);
                if (
                    Math.abs(cx - c.x) <= maxDiff &&
                    Math.abs(cy - c.y) <= maxDiff &&
                    Math.abs(modSize - c.modSize) <= Math.max(1.5, c.modSize * 0.4)
                ) {
                    const n = c.count + 1;
                    c.x = (c.x * c.count + cx) / n;
                    c.y = (c.y * c.count + cy) / n;
                    c.modSize = (c.modSize * c.count + modSize) / n;
                    c.count = n;
                    return;
                }
            }
            clusters.push({ x: cx, y: cy, modSize, count: 1 });
        };

        for (let y = 0; y < h; y += skip) {
            const row = y * w;
            const s = [0, 0, 0, 0, 0];
            let state = 0;

            for (let x = 0; x < w; x++) {
                const dark = bin[row + x] === 1;
                if (dark) {
                    if ((state & 1) === 1) state++;
                    s[state]++;
                } else {
                    if ((state & 1) === 0) {
                        if (state === 4) {
                            tryConfirm(x, y, s);
                            s[0] = s[2];
                            s[1] = s[3];
                            s[2] = s[4];
                            s[3] = 1;
                            s[4] = 0;
                            state = 3;
                        } else {
                            state++;
                            s[state]++;
                        }
                    } else {
                        s[state]++;
                    }
                }
            }
            if (state === 4) {
                tryConfirm(w, y, s);
            }
        }

        clusters.sort((a, b) => b.count - a.count);
        return clusters;
    }

    function orderFinderTriple(p0, p1, p2) {
        const dist2 = (a, b) => (a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y);
        const d01 = dist2(p0, p1);
        const d12 = dist2(p1, p2);
        const d20 = dist2(p2, p0);

        let tl, a, b, leg1, leg2, hyp;
        if (d12 >= d01 && d12 >= d20) {
            tl = p0; a = p1; b = p2; leg1 = d01; leg2 = d20; hyp = d12;
        } else if (d20 >= d01 && d20 >= d12) {
            tl = p1; a = p0; b = p2; leg1 = d01; leg2 = d12; hyp = d20;
        } else {
            tl = p2; a = p0; b = p1; leg1 = d20; leg2 = d12; hyp = d01;
        }

        const maxLeg = Math.max(leg1, leg2);
        const minLeg = Math.min(leg1, leg2);
        if (minLeg < 36) return null;
        if ((maxLeg - minLeg) / maxLeg > 0.22) return null;
        if (Math.abs(hyp - (leg1 + leg2)) / hyp > 0.24) return null;

        // Cross product (a - tl) x (b - tl) > 0 => a is TR, b is BL (in screen coords +X right, +Y down)
        const cross = (a.x - tl.x) * (b.y - tl.y) - (a.y - tl.y) * (b.x - tl.x);
        const tr = cross > 0 ? a : b;
        const bl = cross > 0 ? b : a;
        return { tl, tr, bl };
    }

    function sampleBit(bin, w, h, px, py, unit) {
        const cx = Math.round(px);
        const cy = Math.round(py);
        if (cx < 0 || cy < 0 || cx >= w || cy >= h) return 0;
        if (unit < 4.5) return bin[cy * w + cx];

        const d = Math.max(1, Math.round(unit * 0.16));
        let sum = bin[cy * w + cx];
        const pts = [
            [cx - d, cy],
            [cx + d, cy],
            [cx, cy - d],
            [cx, cy + d]
        ];
        for (const [x, y] of pts) {
            if (x >= 0 && y >= 0 && x < w && y < h) sum += bin[y * w + x];
        }
        return sum >= 3 ? 1 : 0;
    }

    function sampleAffineMatrix(bin, w, h, tl, tr, bl, size, shiftX, shiftY) {
        const span = size - 7;
        const ux = (tr.x - tl.x) / span;
        const uy = (tr.y - tl.y) / span;
        const vx = (bl.x - tl.x) / span;
        const vy = (bl.y - tl.y) / span;
        const unit = (Math.hypot(ux, uy) + Math.hypot(vx, vy)) / 2;

        const matrix = Array.from({ length: size }, () => new Uint8Array(size));
        for (let r = 0; r < size; r++) {
            const dr = r - 3 + shiftY;
            for (let c = 0; c < size; c++) {
                const dc = c - 3 + shiftX;
                const px = tl.x + dc * ux + dr * vx;
                const py = tl.y + dc * uy + dr * vy;
                matrix[r][c] = sampleBit(bin, w, h, px, py, unit);
            }
        }
        return matrix;
    }

    function findAlignmentCenter(bin, w, h, estX, estY, unit) {
        const searchR = Math.max(4, Math.round(unit * 2.5));
        const x0 = Math.max(1, Math.round(estX - searchR));
        const x1 = Math.min(w - 2, Math.round(estX + searchR));
        const y0 = Math.max(1, Math.round(estY - searchR));
        const y1 = Math.min(h - 2, Math.round(estY + searchR));

        let best = null;
        let bestScore = Infinity;

        for (let y = y0; y <= y1; y++) {
            const row = y * w;
            for (let x = x0; x <= x1; x++) {
                if (!bin[row + x]) continue;
                // Quick 1:1:1 check horizontally around dark center
                let l = x;
                while (l > x0 && bin[row + l - 1]) l--;
                let r = x;
                while (r < x1 && bin[row + r + 1]) r++;
                const cw = r - l + 1;
                if (cw > unit * 1.9 || cw < unit * 0.45) continue;

                let ll = l - 1;
                while (ll >= 0 && !bin[row + ll]) ll--;
                let rr = r + 1;
                while (rr < w && !bin[row + rr]) rr++;
                const lw = l - 1 - ll;
                const rw = rr - 1 - r;
                if (lw < unit * 0.4 || lw > unit * 1.9 || rw < unit * 0.4 || rw > unit * 1.9) continue;

                const cx = (l + r) / 2;
                const dist = Math.hypot(cx - estX, y - estY);
                if (dist < bestScore) {
                    bestScore = dist;
                    best = { x: cx, y };
                }
            }
        }
        return best;
    }

    function sampleBilinearMatrix(bin, w, h, tl, tr, bl, brEst, size) {
        const span = size - 7;
        const unit = (Math.hypot(tr.x - tl.x, tr.y - tl.y) + Math.hypot(bl.x - tl.x, bl.y - tl.y)) / (2 * span);
        const matrix = Array.from({ length: size }, () => new Uint8Array(size));

        for (let r = 0; r < size; r++) {
            const tv = (r - 3) / span;
            for (let c = 0; c < size; c++) {
                const tu = (c - 3) / span;
                const px = (1 - tu) * (1 - tv) * tl.x + tu * (1 - tv) * tr.x + (1 - tu) * tv * bl.x + tu * tv * brEst.x;
                const py = (1 - tu) * (1 - tv) * tl.y + tu * (1 - tv) * tr.y + (1 - tu) * tv * bl.y + tu * tv * brEst.y;
                matrix[r][c] = sampleBit(bin, w, h, px, py, unit);
            }
        }
        return matrix;
    }

    function decodeBinaryImage(bin, w, h) {
        const finders = findFinderPatterns(bin, w, h).slice(0, 12);
        if (finders.length < 3) return null;

        for (let i = 0; i < finders.length; i++) {
            for (let j = i + 1; j < finders.length; j++) {
                for (let k = j + 1; k < finders.length; k++) {
                    const a = finders[i], b = finders[j], c = finders[k];
                    const maxMod = Math.max(a.modSize, b.modSize, c.modSize);
                    const minMod = Math.min(a.modSize, b.modSize, c.modSize);
                    if (maxMod > minMod * 1.55) continue;

                    const ordered = orderFinderTriple(a, b, c);
                    if (!ordered) continue;

                    const { tl, tr, bl } = ordered;
                    const avgMod = (tl.modSize + tr.modSize + bl.modSize) / 3;
                    const avgSpanPx = (Math.hypot(tr.x - tl.x, tr.y - tl.y) + Math.hypot(bl.x - tl.x, bl.y - tl.y)) / 2;
                    const estSize = Math.round(avgSpanPx / avgMod) + 7;

                    const candidateSpecs = QR_SPECS
                        .map(s => ({ spec: s, diff: Math.abs(s.size - estSize) }))
                        .filter(x => x.diff <= 3)
                        .sort((x, y) => x.diff - y.diff)
                        .map(x => x.spec);

                    for (const spec of candidateSpecs) {
                        // Direct affine sampling + subtle subpixel refinements
                        const shifts = [[0, 0], [0.22, 0], [-0.22, 0], [0, 0.22], [0, -0.22]];
                        for (const [sx, sy] of shifts) {
                            const mat = sampleAffineMatrix(bin, w, h, tl, tr, bl, spec.size, sx, sy);
                            const decoded = decodeMatrix(mat);
                            if (decoded) return decoded;
                        }

                        // For version 2-4, refine bottom-right via alignment pattern for tilted camera frames
                        if (spec.align.length > 0) {
                            const span = spec.size - 7;
                            const ratio = (spec.size - 10) / span;
                            const estAlignX = tl.x + ratio * (tr.x - tl.x) + ratio * (bl.x - tl.x);
                            const estAlignY = tl.y + ratio * (tr.y - tl.y) + ratio * (bl.y - tl.y);
                            const foundAlign = findAlignmentCenter(bin, w, h, estAlignX, estAlignY, avgSpanPx / span);
                            if (foundAlign) {
                                const scale = 1 / ratio;
                                const brEst = {
                                    x: tl.x + (foundAlign.x - tl.x - ratio * (tr.x - tl.x) - ratio * (bl.x - tl.x)) * (scale * scale) + (tr.x - tl.x) + (bl.x - tl.x),
                                    y: tl.y + (foundAlign.y - tl.y - ratio * (tr.y - tl.y) - ratio * (bl.y - tl.y)) * (scale * scale) + (tr.y - tl.y) + (bl.y - tl.y)
                                };
                                const mat = sampleBilinearMatrix(bin, w, h, tl, tr, bl, brEst, spec.size);
                                const decoded = decodeMatrix(mat);
                                if (decoded) return decoded;
                            }
                        }
                    }
                }
            }
        }
        return null;
    }

    function decodeQrFromImageData(imageData) {
        if (!imageData || !imageData.width || !imageData.height) return null;
        const { width, height } = imageData;
        const gray = toGrayscale(imageData);

        // Pass 1: crisp mid-threshold (optimal for clean screenshots, SVG/PNG exports, dark & light themes)
        const res1 = decodeBinaryImage(binarizeFixed(gray, 135), width, height);
        if (res1) return res1;

        // Pass 2: adaptive local threshold (optimal for unevenly lit camera frames / shadows)
        const res2 = decodeBinaryImage(binarizeAdaptive(gray, width, height), width, height);
        if (res2) return res2;

        // Pass 3: global Otsu threshold (optimal for dim or overexposed captures)
        const otsu = computeOtsuThreshold(gray);
        if (Math.abs(otsu - 135) > 10) {
            const res3 = decodeBinaryImage(binarizeFixed(gray, otsu), width, height);
            if (res3) return res3;
        }

        return null;
    }

    // ---- Native BarcodeDetector + Canvas Helper ----
    let nativeDetector = null;
    let nativeChecked = false;

    function getNativeDetector() {
        if (nativeChecked) return nativeDetector;
        nativeChecked = true;
        try {
            if ("BarcodeDetector" in window) {
                nativeDetector = new window.BarcodeDetector({ formats: ["qr_code"] });
            }
        } catch (_) {
            nativeDetector = null;
        }
        return nativeDetector;
    }

    async function decodeSourceWithFallback(source, width, height, canvas, ctx) {
        const detector = getNativeDetector();
        if (detector) {
            try {
                const barcodes = await detector.detect(source);
                if (Array.isArray(barcodes)) {
                    for (const b of barcodes) {
                        if (b && b.rawValue && extractBookingCode(b.rawValue)) {
                            return b.rawValue;
                        }
                    }
                    if (barcodes.length > 0 && barcodes[0]?.rawValue) {
                        return barcodes[0].rawValue;
                    }
                }
            } catch (_) {}
        }

        const maxDim = 1400;
        let targetW = width;
        let targetH = height;
        if (targetW > maxDim || targetH > maxDim) {
            const scale = maxDim / Math.max(targetW, targetH);
            targetW = Math.round(targetW * scale);
            targetH = Math.round(targetH * scale);
        }
        if (targetW < 21 || targetH < 21) return null;

        canvas.width = targetW;
        canvas.height = targetH;
        ctx.fillStyle = "#ffffff";
        ctx.fillRect(0, 0, targetW, targetH);
        ctx.drawImage(source, 0, 0, targetW, targetH);

        const imgData = ctx.getImageData(0, 0, targetW, targetH);
        return decodeQrFromImageData(imgData);
    }

    function loadImageFromUrl(url) {
        return new Promise((resolve, reject) => {
            const img = new Image();
            img.onload = () => resolve(img);
            img.onerror = () => reject(new Error("Image load failed"));
            img.src = url;
        });
    }

    // ---- Check-In Page Wiring ----
    function initCheckInQrScanner() {
        const input = document.getElementById("qr-checkin-input") || document.getElementById("checkin-code-input");
        const startBtn = document.getElementById("btn-start-qr-camera");
        const stopBtn = document.getElementById("btn-stop-qr-camera");
        const panel = document.getElementById("qr-camera-panel");
        const video = document.getElementById("qr-video");
        const statusEl = document.getElementById("qr-scan-status");
        const fileInput = document.getElementById("qr-image-file");

        if (!input || (!startBtn && !fileInput)) return;

        const workCanvas = document.createElement("canvas");
        const workCtx = workCanvas.getContext("2d", { willReadFrequently: true });

        let activeStream = null;
        let scanTimer = null;
        let isScanningFrame = false;
        let submitting = false;

        function setStatus(message) {
            if (statusEl) statusEl.textContent = message;
        }

        function stopCamera(hidePanel = true) {
            if (scanTimer) {
                clearTimeout(scanTimer);
                scanTimer = null;
            }
            if (activeStream) {
                try {
                    activeStream.getTracks().forEach(t => t.stop());
                } catch (_) {}
                activeStream = null;
            }
            if (video) {
                video.pause();
                video.srcObject = null;
            }
            if (hidePanel && panel) {
                panel.setAttribute("hidden", "");
            }
            if (startBtn) {
                startBtn.disabled = false;
            }
        }

        function handleDecodedResult(rawText) {
            const bookingCode = extractBookingCode(rawText);
            if (!bookingCode) return false;
            if (submitting) return true;
            submitting = true;

            stopCamera(true);
            input.value = bookingCode;
            input.focus();

            if (window.CareFlowUI?.toast) {
                window.CareFlowUI.toast("success", `Đã quét mã phiếu hẹn: ${bookingCode}`);
            }

            const form = input.form || document.getElementById("qr-checkin-form");
            if (form) {
                setTimeout(() => {
                    if (typeof form.requestSubmit === "function") {
                        form.requestSubmit();
                    } else {
                        form.submit();
                    }
                }, 120);
            }
            return true;
        }

        function scheduleNextFrame() {
            if (!activeStream || submitting) return;
            scanTimer = setTimeout(async () => {
                if (!activeStream || submitting) return;
                if (isScanningFrame || !video || video.readyState < 2 || !video.videoWidth) {
                    scheduleNextFrame();
                    return;
                }
                isScanningFrame = true;
                try {
                    const decoded = await decodeSourceWithFallback(
                        video,
                        video.videoWidth,
                        video.videoHeight,
                        workCanvas,
                        workCtx
                    );
                    if (decoded && handleDecodedResult(decoded)) {
                        return;
                    }
                } catch (_) {}
                finally {
                    isScanningFrame = false;
                }
                scheduleNextFrame();
            }, 190);
        }

        if (startBtn && panel && video) {
            startBtn.addEventListener("click", async () => {
                if (activeStream) {
                    stopCamera(true);
                    return;
                }
                panel.removeAttribute("hidden");
                setStatus("Đang khởi động camera...");

                if (!navigator.mediaDevices || typeof navigator.mediaDevices.getUserMedia !== "function") {
                    setStatus("Thiết bị hoặc trình duyệt chưa hỗ trợ camera trực tiếp. Hãy dùng nút \"Quét từ ảnh phiếu QR\" hoặc nhập mã phiếu hẹn trực tiếp.");
                    window.CareFlowUI?.toast("info", "Thiết bị chưa hỗ trợ mở camera trực tiếp — bạn có thể chọn ảnh phiếu QR để quét.");
                    return;
                }

                startBtn.disabled = true;
                try {
                    try {
                        activeStream = await navigator.mediaDevices.getUserMedia({
                            video: { facingMode: { ideal: "environment" }, width: { ideal: 1280 }, height: { ideal: 720 } },
                            audio: false
                        });
                    } catch (_) {
                        activeStream = await navigator.mediaDevices.getUserMedia({ video: true, audio: false });
                    }

                    video.srcObject = activeStream;
                    await video.play();
                    setStatus("Đang quét mã QR... Đưa mã QR trên phiếu hẹn vào giữa khung hình.");
                    scheduleNextFrame();
                } catch (err) {
                    stopCamera(false);
                    const errName = err?.name || "";
                    if (errName === "NotAllowedError" || errName === "PermissionDeniedError") {
                        setStatus("Trình duyệt chưa được cấp quyền camera. Hãy cấp quyền hoặc dùng \"Quét từ ảnh phiếu QR\" / nhập mã phiếu hẹn trực tiếp.");
                    } else if (errName === "NotFoundError" || errName === "DevicesNotFoundError") {
                        setStatus("Không tìm thấy camera trên thiết bị. Vui lòng chọn \"Quét từ ảnh phiếu QR\" hoặc nhập mã phiếu hẹn trực tiếp.");
                    } else {
                        setStatus("Không thể khởi động camera lúc này. Vui lòng chọn \"Quét từ ảnh phiếu QR\" hoặc nhập mã trực tiếp.");
                    }
                    window.CareFlowUI?.toast("danger", "Không thể mở camera quét QR. Bạn có thể chọn ảnh phiếu QR để tiếp đón.");
                }
            });
        }

        if (stopBtn) {
            stopBtn.addEventListener("click", () => stopCamera(true));
        }

        if (fileInput) {
            fileInput.addEventListener("change", async () => {
                const file = fileInput.files && fileInput.files[0];
                fileInput.value = "";
                if (!file) return;

                try {
                    let decoded = null;
                    const isSvg = file.type === "image/svg+xml" || /\.svg$/i.test(file.name || "");

                    if (isSvg) {
                        const svgText = await file.text();
                        decoded = decodeSvgText(svgText);
                        if (!decoded) {
                            const blob = new Blob([svgText], { type: "image/svg+xml;charset=utf-8" });
                            const url = URL.createObjectURL(blob);
                            try {
                                const img = await loadImageFromUrl(url);
                                const w = img.naturalWidth || 420;
                                const h = img.naturalHeight || 420;
                                decoded = await decodeSourceWithFallback(img, Math.max(w, 360), Math.max(h, 360), workCanvas, workCtx);
                            } finally {
                                URL.revokeObjectURL(url);
                            }
                        }
                    } else {
                        const url = URL.createObjectURL(file);
                        try {
                            const img = await loadImageFromUrl(url);
                            decoded = await decodeSourceWithFallback(img, img.naturalWidth, img.naturalHeight, workCanvas, workCtx);
                        } finally {
                            URL.revokeObjectURL(url);
                        }
                    }

                    if (decoded && handleDecodedResult(decoded)) {
                        return;
                    }

                    const failMsg = "Không nhận diện được mã QR hợp lệ trong ảnh vừa chọn. Vui lòng chọn ảnh phiếu hẹn rõ nét hơn hoặc nhập mã trực tiếp.";
                    setStatus(failMsg);
                    window.CareFlowUI?.toast("danger", failMsg);
                } catch (_) {
                    const errMsg = "Không thể đọc tệp ảnh vừa chọn. Vui lòng thử ảnh PNG, JPG hoặc SVG phiếu QR.";
                    setStatus(errMsg);
                    window.CareFlowUI?.toast("danger", errMsg);
                }
            });
        }

        window.addEventListener("pagehide", () => stopCamera(true));
        window.addEventListener("beforeunload", () => stopCamera(true));
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initCheckInQrScanner);
    } else {
        initCheckInQrScanner();
    }

    window.CareFlowQr = {
        extractBookingCode,
        decodeSvgText,
        decodeQrFromImageData,
        decodeMatrix
    };
})();
