// The site's movement. One idea everywhere: what is crooked gets pulled straight.
//   <ortho-smile>  a row of teeth that a hot archwire straightens (landing page and sign-in pages)
//   <count-up>     a number that counts up to its value
//   <snap-row>     a group whose items click into line the first time it is seen
// People who ask their device for less movement get the finished picture at once.
(() => {
    'use strict';

    const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
    const clamp = (v, a = 0, b = 1) => Math.min(b, Math.max(a, v));
    const ease = t => t < .5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    const span = (t, from, length) => clamp((t - from) / length);
    const mix = (a, b, t) => a + (b - a) * t;
    const rgb = (a, b, t, alpha = 1) => `rgba(${a.map((v, i) => Math.round(mix(v, b[i], t))).join(',')},${alpha})`;

    const REST = 10000; // how long the finished teeth stay before they start again

    const STEEL = [206, 220, 225], EMBER = [255, 166, 64], HOT = [255, 240, 205], MINT = [94, 226, 206];

    // From the middle of the mouth outwards: width, height, shape (incisor, canine, premolar, molar).
    const KINDS = [[1, 1.32, 'i'], [.8, 1.16, 'i'], [.9, 1.3, 'c'], [.82, 1.08, 'p'], [.82, 1, 'p'], [1.1, .95, 'm']];
    // How far each tooth starts from its place, per side: sideways, down, turn.
    const CROOKED = {
        left: [[-.1, .13, .17], [.13, -.22, -.3], [-.06, .24, .24], [.1, -.13, -.2], [-.05, .12, .22], [0, -.06, -.12]],
        right: [[.07, -.08, -.13], [-.12, .2, .27], [.1, -.2, -.32], [-.08, .16, .18], [.06, -.12, -.2], [0, .08, .13]],
    };

    function crown(w, h, kind) {
        const p = new Path2D(), x = w / 2, t = -h / 2, b = h / 2;
        p.moveTo(-x * .7, t);
        p.bezierCurveTo(-x * .84, t + h * .28, -x * 1.01, t + h * .5, -x, b - h * .24);
        if (kind === 'i') {
            p.quadraticCurveTo(-x * .99, b, -x * .7, b);
            p.quadraticCurveTo(0, b + h * .025, x * .7, b);
            p.quadraticCurveTo(x * .99, b, x, b - h * .24);
        } else if (kind === 'm') {
            p.quadraticCurveTo(-x * .95, b, -x * .5, b);
            p.quadraticCurveTo(-x * .2, b, 0, b - h * .1);
            p.quadraticCurveTo(x * .2, b, x * .5, b);
            p.quadraticCurveTo(x * .95, b, x, b - h * .24);
        } else {
            const tip = kind === 'c' ? b + h * .05 : b;
            p.quadraticCurveTo(-x * .92, b - h * .08, -x * .22, tip);
            p.quadraticCurveTo(0, tip + h * .025, x * .22, tip);
            p.quadraticCurveTo(x * .92, b - h * .08, x, b - h * .24);
        }
        p.bezierCurveTo(x * 1.01, t + h * .5, x * .84, t + h * .28, x * .7, t);
        p.quadraticCurveTo(0, t - h * .15, -x * .7, t);
        p.closePath();
        return p;
    }

    function root(w, h) {
        const p = new Path2D(), x = w / 2 * .72, t = -h / 2;
        p.moveTo(-x, t + h * .06);
        p.bezierCurveTo(-x * .9, t - h * .4, -x * .45, t - h * .8, 0, t - h * .95);
        p.bezierCurveTo(x * .45, t - h * .8, x * .9, t - h * .4, x, t + h * .06);
        p.closePath();
        return p;
    }

    class OrthoSmile extends HTMLElement {
        static observedAttributes = ['shake'];

        connectedCallback() {
            if (this.canvas) { this.watch(); return; }
            this.form = this.getAttribute('mode') === 'form';
            this.rtl = document.documentElement.dir === 'rtl';
            this.glow = this.appendChild(document.createElement('div'));
            this.glow.className = 'smile-glow';
            this.canvas = this.appendChild(document.createElement('canvas'));
            this.canvas.setAttribute('aria-hidden', 'true');
            this.ctx = this.canvas.getContext('2d');
            if (!this.form) this.addScale();
            this.sparks = [];
            this.pointer = null;
            this.reset();
            this.watch();

            this.canvas.addEventListener('pointermove', e => this.push(e), { passive: true });
            this.canvas.addEventListener('pointerdown', e => this.push(e, true), { passive: true });
            this.canvas.addEventListener('pointerleave', () => this.pointer = null);
        }

        disconnectedCallback() {
            cancelAnimationFrame(this.frame);
            this.frame = 0;
            clearTimeout(this.next);
            clearTimeout(this.leaving);
            this.sizes?.disconnect();
            this.seen?.disconnect();
            if (this.onType) ['input', 'change'].forEach(n => document.removeEventListener(n, this.onType, true));
        }

        // A wrong password knocks the teeth out of line for a moment.
        attributeChangedCallback(_, before, now) {
            if (before === null || before === now || !this.teeth || still) return;
            this.teeth.forEach((t, i) => { const s = i % 2 ? 1 : -1; t.vx += s * 1.6; t.vy -= 1.5; t.vr += s * 5; t.heat = 1; });
            this.wake();
        }

        watch() {
            this.sizes = new ResizeObserver(() => this.resize());
            this.sizes.observe(this);
            this.seen = new IntersectionObserver(([e]) => { this.visible = e.isIntersecting; this.wake(); }, { threshold: .05 });
            this.seen.observe(this);
            if (this.form) {
                this.onType = () => this.readForm();
                ['input', 'change'].forEach(n => document.addEventListener(n, this.onType, true));
                setTimeout(this.onType, 900); // what the browser filled in by itself
            }
        }

        // The scale under the teeth: the treatment's months, filled as the teeth move.
        addScale() {
            const scale = document.createElement('div');
            scale.className = 'smile-scale';
            scale.innerHTML = '<span class="smile-month"></span><span class="smile-rail"><b></b></span><button type="button"></button>';
            this.month = scale.querySelector('.smile-month');
            this.rail = scale.querySelector('b');
            const again = scale.querySelector('button');
            again.textContent = this.getAttribute('again') || '';
            again.addEventListener('click', () => this.replay());
            this.appendChild(scale);
        }

        readForm() {
            const card = this.closest('[data-smile-form]') || document;
            const fields = [...card.querySelectorAll('input[required], input[aria-required="true"]')].filter(i => i.type !== 'checkbox');
            const filled = fields.filter(i => i.value.trim() || i.matches(':-webkit-autofill')).length;
            const goal = fields.length ? filled / fields.length : 0;
            if (goal === this.goal) return;
            if (goal === 1) this.gleamAt = this.time + .5;
            this.goal = goal;
            this.wake();
        }

        reset() {
            this.time = 0;
            this.goal = 0;
            this.formP = 0;
            this.gleamAt = this.form ? Infinity : 4.75;
            this.sparks.length = 0;
            this.build();
            if (this.unit) this.paint(); // new teeth need their pictures (Watch again)
            if (still) {
                this.time = 60;
                this.formP = this.goal = 1;
                this.gleamAt = -60;
                this.teeth.forEach(t => { t.x = t.y = t.r = 0; t.shown = t.bracket = 1; });
                this.progress = 1;
                this.fillScale();
            }
        }

        build() {
            const each = this.perSide || 5;
            const kinds = KINDS.slice(0, each);
            const total = kinds.reduce((s, k) => s + k[0], 0);
            const R = total / 1.06;
            this.teeth = [];
            for (const side of [-1, 1]) {
                let arc = 0;
                kinds.forEach(([w, h, kind], rank) => {
                    const angle = side * (arc + w / 2) / R;
                    arc += w;
                    const deep = 1 - Math.cos(angle), size = 1 / (1 + deep * .34);
                    const [cx, cy, cr] = CROOKED[side < 0 ? 'left' : 'right'][rank];
                    this.teeth.push({
                        rank, w, h, side, deep, size,
                        crown: crown(w, h, kind), root: root(w, h),
                        homeX: R * Math.sin(angle) * size, homeY: -deep * .5,
                        wide: size * (.2 + .8 * Math.cos(angle)),
                        cx, cy, cr, x: cx, y: cy + 1.5, r: cr * 2.4, vx: 0, vy: 0, vr: 0,
                        shown: 0, bracket: 0, sparked: false, heat: 0,
                    });
                });
            }
            this.teeth.sort((a, b) => a.homeX - b.homeX);
            const far = this.teeth[this.teeth.length - 1];
            this.reach = far.homeX + far.w * far.wide / 2;
            this.teeth.forEach((t, i) => t.order = this.rtl ? this.teeth.length - 1 - i : i);
        }

        resize() {
            const w = this.canvas.clientWidth, h = this.canvas.clientHeight;
            if (!w || !h) return;
            const each = this.form ? 3 : w < 560 ? 3 : w < 900 ? 4 : 5;
            if (each !== this.perSide) { this.perSide = each; this.build(); if (this.time > 5) this.teeth.forEach(t => { t.x = t.y = t.r = 0; t.shown = t.bracket = 1; t.sparked = true; }); if (still) this.reset(); }
            const dpr = Math.min(devicePixelRatio || 1, this.slow ? 1 : 1.75);
            this.canvas.width = Math.round(w * dpr);
            this.canvas.height = Math.round(h * dpr);
            this.dpr = dpr; this.w = w; this.h = h;
            this.unit = Math.min(w * (this.form ? .4 : .475) / this.reach, h / (this.form ? 1.95 : 2.25));
            this.midY = h - this.unit * (this.form ? .86 : .92);
            this.paint();
            this.draw();
            this.wake();
        }

        push(e, tap) {
            if (still || this.time < (this.form ? .8 : 4.6)) return;
            const box = this.canvas.getBoundingClientRect();
            const x = (e.clientX - box.left - this.w / 2) / this.unit, y = (e.clientY - box.top - this.midY) / this.unit;
            this.rest();
            const was = this.pointer;
            this.pointer = { x, y };
            if (!was && !tap) return;
            const dx = tap ? 0 : clamp(x - was.x, -.5, .5), dy = tap ? .28 : clamp(y - was.y, -.5, .5);
            for (const t of this.teeth) {
                const near = clamp(1 - Math.hypot(x - t.homeX - t.x, (y - t.homeY - t.y) * .75) / .95);
                if (!near) continue;
                const f = near * near;
                t.vx += dx * f * 7; t.vy += dy * f * 7;
                t.vr += (dx * 9 + (x - t.homeX) * dy * 12) * f;
                t.heat = clamp(t.heat + f * (Math.abs(dx) + Math.abs(dy)) * 4);
            }
            this.wake();
        }

        wake() {
            if (this.frame || !this.visible || !this.unit) return;
            if (still) { this.draw(); return; }
            let last = performance.now();
            const loop = now => {
                const gap = now - last, busy = this.step(clamp(gap / 1000, 0, .05));
                last = now;
                this.draw();
                // A device that can't keep up gets a smaller picture instead of a jerky one.
                this.late = gap > 30 ? (this.late || 0) + 1 : Math.max(0, (this.late || 0) - .25);
                if (this.late > 20 && !this.slow && this.dpr > 1) { this.slow = true; this.resize(); }
                this.frame = busy && this.visible ? requestAnimationFrame(loop) : 0;
                if (!busy) this.rest();
            };
            this.frame = requestAnimationFrame(loop);
        }

        /** Finished: leave the straight teeth for a while, then play again. Touching them starts the wait over. */
        rest() {
            if (this.form || still) return;
            clearTimeout(this.next);
            // Out of sight nothing plays; coming back into view starts a new wait (see watch).
            this.next = setTimeout(() => document.hidden ? this.rest() : this.visible && this.replay(), REST);
        }

        replay() {
            clearTimeout(this.next);
            clearTimeout(this.leaving);
            if (still) return;
            this.classList.add('leaving'); // fades out, so the teeth don't jump back
            this.leaving = setTimeout(() => {
                clearTimeout(this.next);
                this.reset();
                this.draw();
                this.classList.remove('leaving');
                this.wake();
            }, 450);
        }

        /** Moves everything on by dt seconds; false once nothing moves any more. */
        step(dt) {
            const t = this.time += dt;
            const form = this.form, n = this.teeth.length;
            if (form) this.formP += (this.goal - this.formP) * Math.min(1, dt * 3.2);
            this.wire = form ? ease(span(t, .55, .6)) : ease(span(t, 1.55, .85));
            const working = form ? clamp(Math.abs(this.goal - this.formP) * 3) : span(t, 2.4, .35) * (1 - span(t, 4.5, 1.1));
            this.progress = form ? this.formP : ease(span(t, 2.6, 2.1));
            let moving = t < (form ? 1.6 : 6.4) || (this.gleamAt < Infinity && t < this.gleamAt + 1.2) || this.sparks.length > 0 || Math.abs(this.goal - this.formP) > .002;

            for (const o of this.teeth) {
                const startsAt = .1 + o.rank * .07;
                o.shown = span(t, startsAt, .3);
                const landsAt = form ? .3 + o.order * .04 : .9 + o.order * .055;
                o.bracket = span(t, landsAt, .16);
                if (!form && o.bracket === 1 && !o.sparked) { o.sparked = true; this.burst(o.homeX + o.x, o.homeY + o.y, 7, 1.5); }

                const straight = form ? this.formP : ease(span(t, 2.6 + o.rank * .13, 1.35));
                const waiting = t < startsAt ? 1.5 : 0;
                const k = 120, c = 9.5;
                for (const [pos, speed, goal] of [['x', 'vx', o.cx * (1 - straight)], ['y', 'vy', o.cy * (1 - straight) + waiting], ['r', 'vr', o.cr * (1 - straight)]]) {
                    o[speed] += ((goal - o[pos]) * k - o[speed] * c) * dt;
                    o[pos] += o[speed] * dt;
                }
                o.x = clamp(o.x, -.7, .7); o.r = clamp(o.r, -1, 1);
                o.heat = Math.max(working, o.heat - dt * 1.1);
                if (working > .5 && !form && Math.random() < dt * 5) this.burst(o.homeX + o.x, o.homeY + o.y, 2, 1.1);
                if (Math.abs(o.vx) + Math.abs(o.vy) + Math.abs(o.vr) > .01 || o.heat > .01) moving = true;
            }

            // Sparks fly off the tip of the wire while it runs through the brackets.
            if (!form && this.wire > 0 && this.wire < 1) {
                const tip = this.tip();
                if (tip) this.burst((tip.x - this.w / 2) / this.unit, (tip.y - this.midY) / this.unit, 3, 1.9);
            }
            for (const s of this.sparks) { s.vy += 5.5 * dt; s.x += s.vx * dt; s.y += s.vy * dt; s.life -= dt * s.fade; }
            this.sparks = this.sparks.filter(s => s.life > 0);

            this.fillScale();
            return moving;
        }

        fillScale() {
            if (this.month) {
                const months = Math.round(this.progress * 18);
                if (months !== this.shownMonths) {
                    this.shownMonths = months;
                    this.month.textContent = (this.getAttribute('month') || '{0}').replace('{0}', months);
                }
                this.rail.style.transform = `scaleX(${this.progress})`;
            }
        }

        burst(x, y, count, force) {
            for (let i = 0; i < count && this.sparks.length < 240; i++) {
                const a = Math.random() * Math.PI * 2, v = force * (.35 + Math.random());
                this.sparks.push({ x, y, vx: Math.cos(a) * v, vy: Math.sin(a) * v - force * .5, life: 1, fade: 1.3 + Math.random() * 1.6 });
            }
        }

        points() {
            const at = t => ({ x: this.w / 2 + (t.homeX + t.x) * this.unit, y: this.midY + (t.homeY + t.y) * this.unit, heat: t.heat });
            const list = this.teeth.map(at), a = list[0], b = list[list.length - 1], edge = this.form ? this.unit * .75 : 0;
            list.unshift({ x: this.form ? a.x - edge : -30, y: a.y - this.unit * .16, heat: a.heat * .6 });
            list.push({ x: this.form ? b.x + edge : this.w + 30, y: b.y - this.unit * .16, heat: b.heat * .6 });
            return list;
        }

        /** The wire as a smooth line through the brackets, cut where its tip has reached. */
        line() {
            const p = this.points(), out = [], cuts = 10;
            for (let i = 0; i < p.length - 1; i++) {
                const a = p[i - 1] || p[i], b = p[i], c = p[i + 1], d = p[i + 2] || c;
                for (let j = 0; j < cuts; j++) {
                    const t = j / cuts, t2 = t * t, t3 = t2 * t;
                    const f = k => .5 * (2 * b[k] + (c[k] - a[k]) * t + (2 * a[k] - 5 * b[k] + 4 * c[k] - d[k]) * t2 + (3 * b[k] - a[k] - 3 * c[k] + d[k]) * t3);
                    out.push({ x: f('x'), y: f('y'), heat: mix(b.heat, c.heat, t) });
                }
            }
            out.push(p[p.length - 1]);
            if (this.rtl) out.reverse();
            return out.slice(0, Math.max(0, Math.round(out.length * (this.wire ?? 1))));
        }

        tip() { const l = this.line(); return l[l.length - 1]; }

        draw() {
            const g = this.ctx, u = this.unit;
            if (!u) return;
            g.setTransform(this.dpr, 0, 0, this.dpr, 0, 0);
            g.clearRect(0, 0, this.w, this.h);
            if (still) this.wire = 1;

            // The glow of the hot wire on everything behind it.
            const warm = this.teeth.reduce((s, t) => s + t.heat, 0) / this.teeth.length * (this.wire ?? 1);
            this.glow.style.opacity = warm.toFixed(3);

            const order = [...this.teeth].sort((a, b) => b.rank - a.rank);
            for (const t of order) this.tooth(g, t, u);
            for (const t of order) if (t.bracket > 0) this.brace(g, t, u);
            this.drawWire(g, u);
            for (const t of order) if (t.bracket === 1) this.tie(g, t, u);
            this.drawSparks(g, u);
            this.glint(g, u);
        }

        place(g, t, u, flat) {
            g.translate(this.w / 2 + (t.homeX + t.x) * u, this.midY + (t.homeY + t.y) * u);
            g.rotate(t.r);
            g.scale(u * (flat ? t.size * (.45 + .55 * t.wide / t.size) : t.wide), u * t.size);
        }

        /** Draws each tooth and the bracket once; every frame then only moves these pictures. */
        paint() {
            const k = this.unit * this.dpr, sheet = (w, h, draw) => {
                const c = document.createElement('canvas');
                c.width = Math.ceil(w * k); c.height = Math.ceil(h * k);
                const g = c.getContext('2d');
                g.scale(k, k);
                draw(g);
                return { c, w, h };
            };
            for (const t of this.teeth) {
                const { w, h } = t, tall = h * 2.1, wide = w + .12;
                const middle = g => g.translate(wide / 2, h * 1.5);
                t.cold = sheet(wide, tall, g => {
                    middle(g);
                    // Roots show faintly, as on an X-ray.
                    let c = g.createLinearGradient(0, -h * 1.45, 0, -h * .4);
                    c.addColorStop(0, 'rgba(150,214,222,.05)'); c.addColorStop(1, 'rgba(176,230,235,.34)');
                    g.fillStyle = c; g.fill(t.root);

                    c = g.createLinearGradient(-w / 2, 0, w / 2, 0);
                    c.addColorStop(0, '#b9d3d8'); c.addColorStop(.2, '#eaf5f6'); c.addColorStop(.45, '#ffffff'); c.addColorStop(.8, '#e3f0f2'); c.addColorStop(1, '#a3c2c9');
                    g.fillStyle = c; g.fill(t.crown);

                    c = g.createLinearGradient(0, -h / 2, 0, h / 2);
                    c.addColorStop(0, 'rgba(58,110,122,.42)'); c.addColorStop(.26, 'rgba(58,110,122,0)'); c.addColorStop(.74, 'rgba(120,190,205,0)'); c.addColorStop(1, 'rgba(92,168,188,.5)');
                    g.fillStyle = c; g.fill(t.crown);

                    if (t.deep > .02) { g.fillStyle = `rgba(9,32,39,${clamp(t.deep * .95, 0, .55)})`; g.fill(t.crown); }
                });
                t.warm = sheet(wide, tall, g => {
                    middle(g);
                    const c = g.createRadialGradient(0, 0, 0, 0, 0, h * .55);
                    c.addColorStop(0, rgb(EMBER, EMBER, 0, .6)); c.addColorStop(1, rgb(EMBER, EMBER, 0, 0));
                    g.fillStyle = c; g.fill(t.crown);
                });
            }
            this.bracket = sheet(.52, .52, g => {
                const s = .2;
                g.translate(.26, .26);
                g.fillStyle = 'rgba(8,34,42,.28)';
                g.beginPath(); g.roundRect(-s + .02, -s + .045, s * 2, s * 2, s * .34); g.fill();
                const c = g.createLinearGradient(-s, -s, s, s);
                c.addColorStop(0, '#fbfdfd'); c.addColorStop(.45, '#b4c6cb'); c.addColorStop(1, '#6f8a92');
                g.fillStyle = c;
                g.beginPath(); g.roundRect(-s, -s, s * 2, s * 2, s * .34); g.fill();
                g.fillStyle = 'rgba(20,58,68,.6)';
                g.fillRect(-s, -s * .2, s * 2, s * .4);
                g.fillRect(-s * .13, -s, s * .26, s * 2);
            });
        }

        tooth(g, t, u) {
            if (!t.shown) return;
            g.save();
            g.globalAlpha = t.shown;
            this.place(g, t, u);
            const put = s => g.drawImage(s.c, -s.w / 2, -t.h * 1.5, s.w, s.h);
            put(t.cold);
            if (t.heat > .02 && (this.wire ?? 1) > .5) { g.globalAlpha = t.shown * t.heat; put(t.warm); g.globalAlpha = t.shown; }

            // One sweep of light over the finished row.
            const sweep = span(this.time, this.gleamAt, 1);
            if (sweep > 0 && sweep < 1) {
                const way = this.rtl ? -1 : 1, at = mix(-this.reach - 1, this.reach + 1, sweep) * way - t.homeX;
                if (Math.abs(at) < 1.4) {
                    const c = g.createLinearGradient(at - .42, -.2, at + .42, .2);
                    c.addColorStop(0, 'rgba(255,255,255,0)'); c.addColorStop(.5, 'rgba(255,255,255,.95)'); c.addColorStop(1, 'rgba(255,255,255,0)');
                    g.globalCompositeOperation = 'lighter'; g.fillStyle = c; g.fill(t.crown);
                }
            }
            g.restore();
        }

        brace(g, t, u) {
            g.save();
            this.place(g, t, u, true);
            const size = this.bracket.w * (1 + (1 - ease(t.bracket)) * 1.6);
            g.globalAlpha = t.bracket;
            g.drawImage(this.bracket.c, -size / 2, -size / 2, size, size);
            g.restore();
        }

        // The small rubber tie that holds the wire in the bracket.
        tie(g, t, u) {
            const held = clamp(((this.wire ?? 1) * (this.teeth.length + 2) - t.order - 1.2) * 2);
            if (!held) return;
            g.save();
            this.place(g, t, u, true);
            g.strokeStyle = rgb(MINT, EMBER, t.heat, held); g.lineWidth = .05;
            for (const s of [-1, 1]) { g.beginPath(); g.moveTo(s * .115, -.135); g.lineTo(s * .115, .135); g.stroke(); }
            g.restore();
        }

        drawWire(g, u) {
            const l = this.line();
            if (l.length < 2) return;
            const thick = clamp(u * .032, 2, 5.5), size = 5;
            g.save();
            g.lineCap = 'round'; g.lineJoin = 'round';
            const pieces = [];
            for (let i = 0; i < l.length - 1; i += size) pieces.push(l.slice(i, i + size + 1));
            const trace = piece => { g.beginPath(); piece.forEach((p, i) => i ? g.lineTo(p.x, p.y) : g.moveTo(p.x, p.y)); g.stroke(); };
            g.strokeStyle = 'rgba(6,28,35,.35)'; g.lineWidth = thick; g.translate(0, thick * .7);
            pieces.forEach(trace); g.translate(0, -thick * .7);
            for (const piece of pieces) {
                const heat = piece.reduce((s, p) => s + p.heat, 0) / piece.length;
                if (heat > .03) {
                    g.globalCompositeOperation = 'lighter';
                    g.strokeStyle = rgb(EMBER, EMBER, 0, .11 * heat); g.lineWidth = thick * 7; trace(piece);
                    g.strokeStyle = rgb(EMBER, EMBER, 0, .3 * heat); g.lineWidth = thick * 3; trace(piece);
                    g.globalCompositeOperation = 'source-over';
                }
                g.strokeStyle = heat < .5 ? rgb(STEEL, EMBER, heat * 2) : rgb(EMBER, HOT, (heat - .5) * 2);
                g.lineWidth = thick; trace(piece);
            }
            if (this.wire < 1) {
                const p = l[l.length - 1], r = u * .4, c = g.createRadialGradient(p.x, p.y, 0, p.x, p.y, r);
                c.addColorStop(0, rgb(HOT, HOT, 0, 1)); c.addColorStop(.2, rgb(EMBER, EMBER, 0, .75)); c.addColorStop(1, rgb(EMBER, EMBER, 0, 0));
                g.globalCompositeOperation = 'lighter'; g.fillStyle = c;
                g.fillRect(p.x - r, p.y - r, r * 2, r * 2);
            }
            g.restore();
        }

        drawSparks(g, u) {
            if (!this.sparks.length) return;
            g.save();
            g.globalCompositeOperation = 'lighter'; g.lineCap = 'round';
            for (const s of this.sparks) {
                const x = this.w / 2 + s.x * u, y = this.midY + s.y * u;
                g.strokeStyle = rgb(EMBER, HOT, s.life, s.life); g.lineWidth = clamp(u * .017, 1, 3);
                g.beginPath(); g.moveTo(x, y); g.lineTo(x - s.vx * u * .035, y - s.vy * u * .035); g.stroke();
            }
            g.restore();
        }

        glint(g, u) {
            const life = span(this.time, this.gleamAt + .5, .7);
            if (life <= 0 || life >= 1) return;
            const t = this.teeth.find(o => !o.rank && o.side > 0), r = u * .55 * Math.sin(life * Math.PI);
            g.save();
            g.translate(this.w / 2 + (t.homeX + t.x + .2) * u, this.midY + (t.homeY + t.y - t.h * .3) * u);
            g.rotate(life * .9);
            g.globalCompositeOperation = 'lighter'; g.fillStyle = '#fff';
            g.beginPath();
            for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4, d = i % 2 ? r * .1 : r; g.lineTo(Math.cos(a) * d, Math.sin(a) * d); }
            g.closePath(); g.fill();
            g.restore();
        }
    }

    class CountUp extends HTMLElement {
        static observedAttributes = ['text'];

        connectedCallback() {
            if (still) { this.textContent = this.getAttribute('text'); return; }
            this.textContent = this.render(this.from = 0);
            this.seen = new IntersectionObserver(([e]) => { if (e.isIntersecting) { this.seen.disconnect(); this.ready = true; this.run(); } });
            this.seen.observe(this);
        }

        disconnectedCallback() { this.seen?.disconnect(); cancelAnimationFrame(this.frame); }

        attributeChangedCallback() {
            if (still && this.isConnected) this.textContent = this.getAttribute('text');
            else if (this.ready) this.run();
        }

        parts() {
            const text = this.getAttribute('text') || '', m = text.match(/\d[\d,]*(\.\d+)?/);
            return m ? { text, before: text.slice(0, m.index), after: text.slice(m.index + m[0].length), to: +m[0].replaceAll(',', ''), digits: m[1] ? m[1].length - 1 : 0, commas: m[0].includes(',') } : { text };
        }

        render(value) {
            const p = this.parts();
            if (p.to === undefined) return p.text;
            return p.before + value.toLocaleString('en-US', { minimumFractionDigits: p.digits, maximumFractionDigits: p.digits, useGrouping: p.commas }) + p.after;
        }

        run() {
            cancelAnimationFrame(this.frame);
            const { to, text } = this.parts(), from = this.from;
            if (to === undefined || to === from) { this.textContent = text; this.from = to ?? 0; return; }
            const start = performance.now();
            const tick = now => {
                const t = clamp((now - start) / 1700), value = mix(from, to, t === 1 ? 1 : 1 - Math.pow(2, -10 * t));
                this.from = value;
                this.textContent = t === 1 ? text : this.render(value);
                if (t < 1) this.frame = requestAnimationFrame(tick); else this.from = to;
            };
            this.frame = requestAnimationFrame(tick);
        }
    }

    class SnapRow extends HTMLElement {
        connectedCallback() {
            this.seen = new IntersectionObserver(([e]) => { if (e.isIntersecting) { this.classList.add('in'); this.seen.disconnect(); } }, { threshold: .12 });
            this.seen.observe(this);
        }

        disconnectedCallback() { this.seen?.disconnect(); }
    }

    document.documentElement.classList.add('motion'); // without this file nothing stays hidden
    customElements.define('ortho-smile', OrthoSmile);
    customElements.define('count-up', CountUp);
    customElements.define('snap-row', SnapRow);

    // The opening picture stays until the first real page is there.
    const boot = document.getElementById('boot');
    if (boot) {
        const open = () => { watch.disconnect(); clearTimeout(late); boot.classList.add('gone'); setTimeout(() => boot.remove(), 450); };
        const watch = new MutationObserver(() => document.querySelector('[data-page-ready]') && open());
        const late = setTimeout(open, 15000);
        watch.observe(document.body, { childList: true, subtree: true });
        if (document.querySelector('[data-page-ready]')) open();
    }
})();
