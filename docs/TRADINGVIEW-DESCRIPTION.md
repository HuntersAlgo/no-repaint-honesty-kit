# TradingView publication

Paste-ready text for publishing `src/no_repaint_honesty_kit.pine` as an open-source script. TradingView's House Rules for script publications apply: English, a description that explains what the script does and how, no links or contact details, no promotion, no claims about profit. The HuntersAlgo website belongs in the TradingView profile, not in the script or its description.

**Title:** No-Repaint Honesty Kit

**Category:** Indicators. Tags: repainting, non-repainting, request.security, pivots, education

**Visibility:** Public, open-source

**Chart for the publication image:** NQ1! or ES1!, 5-minute, Higher timeframe mode with 60, both versions shown, nothing else on the chart.

---

## Description

A signal that repaints looks perfect on history and lets you down live. This script puts the same signal on your chart twice, once the way that repaints and once the honest way, so you can see the difference instead of taking anyone's word for it. It makes no prediction and gives no trade advice; it only shows what was knowable at each bar.

**Three kinds of repainting, one at a time**

Pick one under "Kind of repainting":

1. **Forming bar.** The signal (a fast and slow EMA cross by default, or any indicator's plot crossing zero) is checked on every tick of the bar that is still forming. The repainting version, marked R, can appear mid-bar and vanish before the close. The honest version, a triangle, is only drawn once the bar has closed.
2. **Higher timeframe.** `request.security()` with `lookahead_on` and no offset gives every historical bar the higher-timeframe close before it happened, so price seems to respect a level it could not have known. The honest version reads the previous, finished higher-timeframe bar (`close[1]` with lookahead), which is the standard non-repainting pattern. Both lines and their crosses are drawn.
3. **Pivots.** `ta.pivothigh` and `ta.pivotlow` only confirm a pivot some bars after it forms. Many scripts shift the marker back onto the pivot bar, which reads as if it was known there. The honest version marks the bar where the pivot was actually confirmed.

**Ghost signals**

On historical bars the forming-bar pair always matches, because history only stores finished bars. The difference only appears live. On a realtime chart the script remembers every signal that showed up while a bar was forming (using `varip`, which survives the intrabar updates that normal variables lose) and, if that signal is gone by the close, marks the bar "ghost" and adds it to a running count in the table. Leave it running through a busy session and the count tells you how often the live version would have shown you something that never stuck.

**The table**

- This bar: FORMING (the bar is still open and its values can change) or LOCKED (closed and final)
- When the honest version fires, and how the repainting version differs, for the selected mode
- Ghost signals: how many live signals vanished, out of how many appeared, since the script loaded

**Alerts**

"Confirmed long" and "Confirmed short" fire on the honest version of the forming-bar signal. Set them to "Once per bar close".

**Settings**

- Kind of repainting, and whether to show each version
- Signal: EMA lengths, or an external source from another indicator on the chart
- Higher timeframe: must be above the chart's timeframe; the table says so if it is not
- Pivots: bars to the left and right
- Colours and table position

**Notes**

- The ghost count starts at zero every time the script loads and only grows while the market is open and the chart is updating live.
- Bar Replay does not reproduce intrabar ticks the way a live chart does, so use a live chart to see ghosts.
- Nothing here is a trading signal. The EMA cross is only an example of a condition that can flip mid-bar.
