"""Python replay of src/no_repaint_backtest_check.pine, to check its ledger logic and preview the table.

Mirrors the Pine step by step: daily reset at 18:00 ET, pending orders filled at the next open, exits
walked through each bar in Strategy Tester's assumed order (open, nearer extreme, other extreme, close),
force close and daily limits at the close, signals decided at the close, backdated pivot entries
replayed from the pivot bar. Defaults match the Pine inputs.

Usage: python tools/nr_backtest_replica.py path/to/NQ_1min_bars.parquet [months]
The parquet holds 1-minute NQ bars stamped at the bar's close in New York time.
"""
import sys
from dataclasses import dataclass
import numpy as np
import pandas as pd

# ---- inputs (Pine defaults) ----
PV, TICK = 20.0, 0.25
CONTRACTS = 1
EXIT_MODE = "Static"          # Static / ATR / Trailing
STATIC_SL, STATIC_TP = 120, 240
ATR_LEN, ATR_SL, ATR_TP = 14, 1.5, 3.0
TRAIL_STOP, TRAIL_OFFSET = 80, 20
BE_ON, BE_TRIG, BE_OFF = False, 20, 2
P_ON, PARTS = False, [(1, 40), (0, 60), (0, 80)]
SESSIONS = [(9 * 60 + 30, 15 * 60)]
FC_ON, FC_MIN = True, 15 * 60 + 55
MT_ON, MT_N = True, 5
DP_ON, DP_USD, DL_ON, DL_USD = False, 200.0, False, 200.0
EXIT_ON_OPP = True
PIV_L, PIV_R = 5, 5
SIDE = 2.5 + 1 * TICK * PV


@dataclass
class L:
    pos: int = 0; qty: int = 0; entry: float = np.nan; sl: float = np.nan; tp: float = np.nan
    best: float = np.nan; be_done: bool = False; p: list = None; trade_pnl: float = 0.0
    net: float = 0.0; peak: float = 0.0; dd: float = 0.0; trades: int = 0; wins: int = 0
    pending: int = 0; pend_exit: bool = False; pend_sl: int = 0; pend_tp: int = 0
    day_start: float = 0.0; last_eq: float = 0.0; day_trades: int = 0; halted: bool = False

    def equity(s, px):
        return s.net + ((px - s.entry) * s.pos * PV * s.qty if s.pos else 0.0)

    def book(s, px, n):
        if s.pos and n > 0:
            q = min(n, s.qty); g = (px - s.entry) * s.pos * PV * q - SIDE * q
            s.net += g; s.trade_pnl += g; s.qty -= q
            if s.qty == 0:
                s.trades += 1; s.wins += s.trade_pnl > 0
                s.pos, s.entry, s.sl, s.tp = 0, np.nan, np.nan, np.nan

    def enter(s, d, px, slt, tpt):
        s.pos, s.qty, s.entry = d, CONTRACTS, px
        s.sl = px - d * slt * TICK; s.tp = px + d * tpt * TICK if tpt > 0 else np.nan
        s.best, s.be_done = px, False
        s.p = [px + d * t * TICK if (P_ON and q > 0) else np.nan for q, t in PARTS]
        s.trade_pnl = -SIDE * CONTRACTS; s.net -= SIDE * CONTRACTS; s.day_trades += 1

    def walk(s, a, b):
        if not s.pos:
            return
        d = s.pos
        if (b - a) * d > 0:
            for i, (q, _) in enumerate(PARTS):
                if s.pos and not np.isnan(s.p[i]) and (b - s.p[i]) * d >= 0:
                    s.book(s.p[i], q); s.p[i] = np.nan
            if s.pos and not np.isnan(s.tp) and (b - s.tp) * d >= 0:
                s.book(s.tp, s.qty)
            if s.pos:
                s.best = max(s.best, b) if d > 0 else min(s.best, b)
                exc = (s.best - s.entry) * d
                if BE_ON and not s.be_done and exc >= BE_TRIG * TICK:
                    s.be_done = True; be = s.entry + d * BE_OFF * TICK
                    s.sl = max(s.sl, be) if d > 0 else min(s.sl, be)
                if EXIT_MODE == "Trailing" and exc >= TRAIL_OFFSET * TICK:
                    tr = s.best - d * TRAIL_STOP * TICK
                    s.sl = max(s.sl, tr) if d > 0 else min(s.sl, tr)
        elif (s.sl - b) * d >= 0:
            s.book(a if (s.sl - a) * d >= 0 else s.sl, s.qty)

    def bar(s, o, h, l, c):
        if s.pos:
            if (s.sl - o) * s.pos >= 0 or (not np.isnan(s.tp) and (o - s.tp) * s.pos >= 0):
                s.book(o, s.qty)
        if s.pos:
            if abs(h - o) < abs(o - l):
                s.walk(o, h); s.walk(h, l); s.walk(l, c)
            else:
                s.walk(o, l); s.walk(l, h); s.walk(h, c)

    def can_enter(s):
        return not s.halted and (not MT_ON or s.day_trades < MT_N)

    def decide(s, sig, time_ok, force, slt, tpt):
        if not sig:
            return
        ok = time_ok and not force and s.can_enter()
        if s.pos == 0:
            if ok:
                s.pending, s.pend_sl, s.pend_tp = sig, slt, tpt
        elif s.pos != sig and EXIT_ON_OPP:
            if ok:
                s.pending, s.pend_sl, s.pend_tp = sig, slt, tpt
            else:
                s.pend_exit = True


def run(b, mode, htf_h, htf_r):
    o, h, l, c = (b[k].to_numpy() for k in ("open", "high", "low", "close"))
    t_open = b.index
    tod = (t_open.hour * 60 + t_open.minute).to_numpy()
    close_min = ((t_open + pd.Timedelta(minutes=5)).hour * 60 + (t_open + pd.Timedelta(minutes=5)).minute).to_numpy()
    trade_day = (t_open - pd.Timedelta(hours=18)).date
    new_day = np.r_[False, trade_day[1:] != trade_day[:-1]]
    tr = np.maximum(h - l, np.maximum(abs(h - np.r_[np.nan, c[:-1]]), abs(l - np.r_[np.nan, c[:-1]])))
    atr = pd.Series(tr).ewm(alpha=1 / ATR_LEN, adjust=False).mean().to_numpy()
    time_ok = np.zeros(len(c), bool)
    for a_, z_ in SESSIONS:
        time_ok |= (tod >= a_) & (tod < z_)
    force = FC_ON & (close_min >= FC_MIN)
    hon, rep = L(), L()
    n = len(c)
    for i in range(n):
        if new_day[i]:
            for s in (hon, rep):
                s.day_start, s.day_trades, s.halted = s.last_eq, 0, False
        for s in (hon, rep):
            if s.pend_exit and s.pos:
                s.book(o[i], s.qty)
            if s.pending:
                if s.pos and s.pos != s.pending:
                    s.book(o[i], s.qty)
                if s.pos == 0:
                    s.enter(s.pending, o[i], s.pend_sl, s.pend_tp)
            s.pending, s.pend_exit = 0, False
        hon.bar(o[i], h[i], l[i], c[i]); rep.bar(o[i], h[i], l[i], c[i])
        for s in (hon, rep):
            if force[i] and s.pos:
                s.book(c[i], s.qty)
            dp = s.equity(c[i]) - s.day_start
            if (DL_ON and dp <= -DL_USD) or (DP_ON and dp >= DP_USD):
                s.halted = True
                if s.pos:
                    s.book(c[i], s.qty)
        slt = max(1, round(atr[i] * ATR_SL / TICK)) if EXIT_MODE == "ATR" else TRAIL_STOP if EXIT_MODE == "Trailing" else STATIC_SL
        tpt = round(atr[i] * ATR_TP / TICK) if EXIT_MODE == "ATR" else 0 if EXIT_MODE == "Trailing" else STATIC_TP
        if mode == "htf":
            if i > 0:
                hs = 0 if htf_h[i] == htf_h[i - 1] else (1 if htf_h[i] else -1)
                rs = 0 if htf_r[i] == htf_r[i - 1] else (1 if htf_r[i] else -1)
                hon.decide(hs, time_ok[i], force[i], slt, tpt)
                rep.decide(rs, time_ok[i], force[i], slt, tpt)
        else:
            j = i - PIV_R
            if j - PIV_L >= 0:
                wh, wl = h[j - PIV_L:i + 1], l[j - PIV_L:i + 1]
                is_ph = (wh[:PIV_L] < h[j]).all() and (wh[PIV_L + 1:] <= h[j]).all()
                is_pl = (wl[:PIV_L] > l[j]).all() and (wl[PIV_L + 1:] >= l[j]).all()
                sig = 1 if is_pl else -1 if is_ph else 0
                px = l[j] if is_pl else h[j]
                hon.decide(sig, time_ok[i], force[i], slt, tpt)
                if sig and (rep.pos == 0 or (rep.pos != sig and EXIT_ON_OPP)):
                    if rep.pos:
                        rep.book(px, rep.qty)
                    if time_ok[j] and rep.can_enter():
                        rep.enter(sig, px, slt, tpt)
                        up_first = abs(h[j] - o[j]) < abs(o[j] - l[j])
                        if sig > 0:
                            if up_first: rep.walk(l[j], c[j])
                            else: rep.walk(l[j], h[j]); rep.walk(h[j], c[j])
                        else:
                            if up_first: rep.walk(h[j], l[j]); rep.walk(l[j], c[j])
                            else: rep.walk(h[j], c[j])
                        for k in range(j + 1, i + 1):
                            rep.bar(o[k], h[k], l[k], c[k])
        for s in (hon, rep):
            eq = s.equity(c[i]); s.peak = max(s.peak, eq); s.dd = max(s.dd, s.peak - eq); s.last_eq = eq
    return hon, rep


def show(label, hon, rep):
    wr = lambda s: f"{100 * s.wins / s.trades:.1f}%" if s.trades else "-"
    print(label)
    print(f"  {'':12}{'repainting':>14}{'honest':>12}")
    for name, f in (("net", lambda s: f"{s.net:,.0f}"), ("trades", lambda s: s.trades), ("win rate", wr), ("max DD", lambda s: f"{s.dd:,.0f}")):
        print(f"  {name:12}{f(rep):>14}{f(hon):>12}")


if __name__ == "__main__":
    months = int(sys.argv[2]) if len(sys.argv) > 2 else 3
    d = pd.read_parquet(sys.argv[1], columns=["open", "high", "low", "close"])
    d.index = d.index - pd.Timedelta(minutes=1)          # close-stamped 1-minute bars to open-stamped
    b5 = d.resample("5min").agg({"open": "first", "high": "max", "low": "min", "close": "last"}).dropna()
    h60 = d.resample("60min").agg({"open": "first", "close": "last"}).dropna()
    green = h60["close"] > h60["open"]
    key = b5.index.floor("60min")
    htf_r = green.reindex(key).fillna(False).to_numpy()
    htf_h = green.shift(1).reindex(key).fillna(False).astype(bool).to_numpy()
    m = b5.index >= b5.index[-1] - pd.DateOffset(months=months)
    b = b5[m]
    rng_ = f"{b.index[0]:%d %b %Y} to {b.index[-1]:%d %b %Y}"
    print(f"NQ 5-minute, {rng_}, {len(b)} bars; exits {EXIT_MODE} SL {STATIC_SL}t TP {STATIC_TP}t; session 09:30-15:00; force 15:55; max {MT_N}/day")
    show("Higher timeframe, 60-minute candles", *run(b, "htf", htf_h[m], htf_r[m]))
    show("Pivots 5/5", *run(b, "piv", None, None))
