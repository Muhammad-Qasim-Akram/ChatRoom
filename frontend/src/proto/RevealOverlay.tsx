import React, { useCallback, useEffect, useRef, useState } from 'react';

const DUR = 7.4;
const CY = 540;
const MARK = 190;
const S0 = 2.4;
const GAP = 46;
const EG = 26;
const ED = 110;
const RM = typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

const E = {
  outBack: (x: number) => {
    const c = 1.70158;
    return 1 + (c + 1) * Math.pow(x - 1, 3) + c * Math.pow(x - 1, 2);
  },
  outCubic: (x: number) => 1 - Math.pow(1 - x, 3),
  inCubic: (x: number) => x * x * x,
  inOutCubic: (x: number) => (x < 0.5 ? 4 * x * x * x : 1 - Math.pow(-2 * x + 2, 3) / 2),
  inOutQuint: (x: number) => (x < 0.5 ? 16 * x ** 5 : 1 - Math.pow(-2 * x + 2, 5) / 2),
  outExpo: (x: number) => (x >= 1 ? 1 : 1 - Math.pow(2, -10 * x)),
  outElastic: (x: number) =>
    x <= 0 ? 0 : x >= 1 ? 1 : Math.pow(2, -10 * x) * Math.sin(((x * 10 - 0.75) * 2 * Math.PI) / 3) + 1,
};

const clamp = (x: number) => Math.min(1, Math.max(0, x));
const seg = (t: number, a: number, b: number) => clamp((t - a) / (b - a));
const lerp = (a: number, b: number, e: number) => a + (b - a) * e;

type Layout = { fcx: number; el: number };

export default function RevealOverlay({
  onDone,
  leaving = false,
}: {
  onDone: () => void;
  leaving?: boolean;
}) {
  const rootRef = useRef<HTMLDivElement>(null);
  const wordRef = useRef<HTMLDivElement>(null);
  const camRef = useRef<HTMLDivElement>(null);
  const markRef = useRef<HTMLDivElement>(null);
  const bsvgRef = useRef<SVGSVGElement>(null);
  const arcRef = useRef<SVGPathElement>(null);
  const ringRef = useRef<HTMLDivElement>(null);
  const pillRef = useRef<HTMLDivElement>(null);
  const paperRef = useRef<HTMLDivElement>(null);
  const dotsRef = useRef<(HTMLDivElement | null)[]>([]);
  const ellRef = useRef<(HTMLDivElement | null)[]>([]);
  const lettersRef = useRef<HTMLElement[]>([]);
  const rafRef = useRef<number | null>(null);
  const doneRef = useRef(false);
  const leavingRef = useRef(leaving);
  const [done, setDone] = useState(false);

  useEffect(() => {
    leavingRef.current = leaving;
  }, [leaving]);

  const layout = useCallback((): Layout | null => {
    const word = wordRef.current;
    if (!word) return null;
    const ww = word.offsetWidth;
    const Wt = MARK + GAP + ww + 30 + ED;
    const left = (1920 - Wt) / 2;
    word.style.left = left + MARK + GAP + 'px';
    word.style.top = CY - 95 + 8 + 'px';
    lettersRef.current = Array.from(word.querySelectorAll('.lt i')) as HTMLElement[];
    return { fcx: left + MARK / 2, el: left + MARK + GAP + ww + 30 };
  }, []);

  const draw = useCallback((t: number, L: Layout) => {
    const pill = pillRef.current;
    const mark = markRef.current;
    const cam = camRef.current;
    if (!pill || !mark || !cam) return;

    const pu = E.outBack(seg(t, 0.75, 1.35));
    const c = E.inCubic(seg(t, 2.95, 3.3));
    const show = t < 3.3;
    const pw = lerp(300, 110, c);
    pill.style.transform = `translate(810px,${CY - 60}px) scale(${pu * (pw / 300)},${pu * (1 - 0.12 * c)})`;
    pill.style.opacity = show && t > 0.75 ? '1' : '0';

    dotsRef.current.forEach((d, k) => {
      if (!d) return;
      const t0 = 0.5 + 0.22 * k;
      const tl = t0 + 0.5;
      const u = seg(t, t0, tl);
      let dy = 0;
      let sy = 1;
      if (t < tl) dy = -(CY + 120) * (1 - u * u);
      else {
        const tau = t - tl;
        dy = -70 * Math.exp(-4.5 * tau) * Math.abs(Math.sin((Math.PI * tau) / 0.34));
        if (tau < 0.12) sy = 1 - 0.35 * Math.exp(-tau * 14);
      }
      const A = 22 * seg(t, 1.9, 2.2) * (1 - c);
      const w = t > 1.9 ? -A * Math.max(0, Math.sin(2 * Math.PI * (t - 1.9) * 1.5 - k * 1.1)) : 0;
      const x = 960 + (k - 1) * 74 * (1 - c);
      const sx = 1 / sy;
      d.style.transform = `translate(${x - 22}px,${CY - 22 + dy + w}px) scale(${sx * (1 - 0.3 * c)},${sy * (1 - 0.3 * c)})`;
      d.style.opacity = show && t > t0 ? '1' : '0';
    });

    const m = E.inOutQuint(seg(t, 4.7, 5.5));
    const s = lerp(S0, 1, m);
    const cx = lerp(960, L.fcx, m);
    const wob = t > 5.6 ? 7 * Math.sin((t - 5.6) * 14) * Math.exp(-(t - 5.6) * 5) : 0;
    mark.style.transform = `translate(${cx - MARK / 2}px,${CY - MARK / 2}px) rotate(${wob}deg) scale(${s})`;

    if (bsvgRef.current) bsvgRef.current.style.transform = `scale(${E.outElastic(seg(t, 3.3, 4.05))})`;
    if (arcRef.current) {
      const du = E.outCubic(seg(t, 3.55, 4.15));
      arcRef.current.style.strokeDashoffset = String(1 - du);
      arcRef.current.style.opacity = du > 0 ? '1' : '0';
    }
    if (ringRef.current) {
      const r = seg(t, 3.3, 4.0);
      ringRef.current.style.transform = `translate(${960 - 30}px,${CY - 30}px) scale(${(0.7 + r * 10).toString()})`;
      ringRef.current.style.opacity = r > 0 && r < 1 ? String((1 - r) * 0.8) : '0';
    }
    if (paperRef.current) {
      const wp = E.inOutQuint(seg(t, 4.1, 4.85));
      paperRef.current.style.transform = `scale(${wp})`;
    }

    for (let i = 0; i < lettersRef.current.length; i += 1) {
      const letter = lettersRef.current[i];
      const u = seg(t, 5.0 + 0.05 * i, 5.55 + 0.05 * i);
      letter.style.opacity = u > 0 ? '1' : '0';
      letter.style.transform = `translateY(${(1 - E.outBack(u)) * 118}%) scale(${1 + 0.5 * (1 - E.outCubic(u))})`;
    }

    ellRef.current.forEach((d, k) => {
      if (!d) return;
      const u = seg(t, 5.7 + 0.1 * k, 6.05 + 0.1 * k);
      const A = RM ? 0 : 11 * seg(t, 6.4, 6.9);
      const w = -A * Math.max(0, Math.sin(2 * Math.PI * (t - 6.4) * 1.2 - k * 1.1));
      d.style.transform = `translate(${L.el + k * (EG + 16)}px,${CY + 42 + w}px) scale(${E.outBack(u)})`;
      d.style.opacity = u > 0 ? '1' : '0';
    });

    let z =
      1.25 -
      0.25 * E.outCubic(seg(t, 0, 1.5)) +
      0.14 * E.inOutCubic(seg(t, 1.9, 2.95)) -
      0.1 * E.inOutCubic(seg(t, 2.95, 3.3)) -
      0.04 * E.outCubic(seg(t, 3.3, 3.8));
    if (t > 3.3) z += 0.15 * Math.exp(-(t - 3.3) * 6);
    z += 0.34 * E.inCubic(seg(t, 4.1, 4.7)) - 0.34 * E.outExpo(seg(t, 4.7, 5.7)) + 0.04 * seg(t, 6.2, DUR);
    cam.style.transform = `scale(${z})`;

    if (t >= 6.4 && !doneRef.current) {
      doneRef.current = true;
      setDone(true);
    }
  }, []);

  const play = useCallback(
    (L: Layout) => {
      if (rafRef.current !== null) cancelAnimationFrame(rafRef.current);
      doneRef.current = false;
      setDone(false);
      const t0 = performance.now();
      const tick = (now: number) => {
        const t = (now - t0) / 1000;
        if (t >= DUR) {
          draw(DUR, L);
          rafRef.current = null;
          onDone();
          return;
        }
        draw(t, L);
        rafRef.current = requestAnimationFrame(tick);
      };
      rafRef.current = requestAnimationFrame(tick);
    },
    [draw, onDone]
  );

  const replay = useCallback(() => {
    if (leavingRef.current) return;
    const L = layout();
    if (L) play(L);
  }, [layout, play]);

  useEffect(() => {
    const root = rootRef.current;
    if (!root) return;
    const cap = window.location.search.includes('cap');
    let cancelled = false;

    const fit = () => {
      const stage = root.querySelector('#stage') as HTMLElement | null;
      if (stage) {
        const scale = Math.max(window.innerWidth / 1920, window.innerHeight / 1080);
        stage.style.transform = `translate(-50%,-50%) scale(${scale})`;
      }
    };

    const start = (retry = false) => {
      if (cancelled) return;
      const L = layout();
      if (!L) return;
      fit();
      if (RM) {
        draw(DUR, L);
        onDone();
        return;
      }
      if (cap) {
        root.classList.add('cap');
        draw(0, L);
        return;
      }
      play(L);
    };

    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'r' || e.key === 'R' || e.key === ' ') {
        e.preventDefault();
        replay();
      }
    };

    // Start immediately so the intro never waits on fonts (which can hang in
    // some browsers/deploys); re-fit once fonts settle for correct metrics.
    start();
    Promise.all([
      document.fonts.load('700 190px "Schibsted Grotesk"'),
      document.fonts.load('700 190px "Bricolage Grotesque"'),
      document.fonts.ready,
    ])
      .then(() => {
        if (!cancelled && !leavingRef.current) fit();
      })
      .catch(() => {
        /* keep the initial playback */
      });

    // Hard fallback: never leave the intro stuck on screen.
    const fallback = window.setTimeout(() => {
      if (!doneRef.current) {
        doneRef.current = true;
        setDone(true);
        onDone();
      }
    }, 12000);

    window.addEventListener('resize', fit);
    window.addEventListener('keydown', onKey);

    return () => {
      cancelled = true;
      window.clearTimeout(fallback);
      if (rafRef.current !== null) cancelAnimationFrame(rafRef.current);
      window.removeEventListener('resize', fit);
      window.removeEventListener('keydown', onKey);
    };
  }, [layout, draw, play, replay, onDone]);

  return (
    <div className={`rv${done ? ' done' : ''}${leaving ? ' leaving' : ''}`} ref={rootRef}>
      <div id="stage" role="img" aria-label="ChatRoom logo animation">
        <div id="cam" ref={camRef}>
          <div id="paper" ref={paperRef} />
          <div id="pill" ref={pillRef} />
          {[0, 1, 2].map((k) => (
            <div
              key={`d${k}`}
              ref={(el) => {
                dotsRef.current[k] = el;
              }}
              className="d"
              style={{ background: ['#f49a5c', '#f7c65a', '#dd8fb0'][k] }}
            />
          ))}
          <div id="ring" ref={ringRef} />
          <div id="mark" ref={markRef}>
            <div id="mi">
              <svg id="bsvg" ref={bsvgRef} viewBox="0 0 40 40" aria-hidden="true">
                <path
                  d="M20 3C10.6 3 3 10 3 18.8c0 4.4 2 8.3 5.2 11L7 36.5l6.6-3.2c2 .7 4.2 1 6.4 1 9.4 0 17-7 17-15.8S29.4 3 20 3z"
                  fill="#f49a5c"
                />
              </svg>
              <svg id="asvg" viewBox="0 0 40 40" aria-hidden="true">
                <path
                  id="arc"
                  ref={arcRef}
                  pathLength="1"
                  d="M26 13a8.5 8.5 0 100 12"
                  fill="none"
                  stroke="#221e1f"
                  strokeWidth="3.4"
                  strokeLinecap="round"
                  strokeDasharray="1 1"
                  strokeDashoffset="1"
                />
              </svg>
            </div>
          </div>
          <div id="word" ref={wordRef} aria-hidden="true">
            {'ChatRoom'.split('').map((ch, i) => (
              <span className="lt" key={i}>
                <i>{ch}</i>
              </span>
            ))}
          </div>
          {[0, 1, 2].map((k) => (
            <div
              key={`e${k}`}
              ref={(el) => {
                ellRef.current[k] = el;
              }}
              className="e"
              style={{ background: ['#f49a5c', '#f7c65a', '#dd8fb0'][k] }}
            />
          ))}
        </div>
      </div>
      <button
        id="replay"
        type="button"
        onClick={(e) => {
          e.stopPropagation();
          replay();
        }}
      >
        Replay
      </button>
    </div>
  );
}