# TradingView publication: No-Repaint Backtest Check

Paste-ready text for publishing `src/no_repaint_backtest_check.pine` as an open-source strategy. TradingView's House Rules for strategies apply on top of the indicator rules: realistic commission and slippage in the Properties, sensible position size for the account, enough trades, and a default that does not show a misleading backtest. The script defaults to the honest version with $2.50 commission per contract per side and 1 tick of slippage, so the published report is the honest one.

**Title:** No-Repaint Backtest Check

**Category:** Strategies. Tags: repainting, lookahead, backtest, request.security, pivots, education

**Visibility:** Public, open-source

**Chart for the publication image:** MNQ1! or NQ1!, 5-minute, Higher timeframe mode, 60-minute candles, Strategy Tester trading the honest version. Nothing else on the chart.

## Expected result (preview)

`tools/nr_backtest_replica.py` replays the strategy's ledger on NQ 1-minute data resampled to 5-minute bars, with the Pine defaults: 1 contract, Static exits (120-tick stop, 240-tick target), session 09:30-15:00 New York, force close 15:55, max 5 trades a day, $2.50 commission and 1 tick slippage per side.

| NQ 5-min, 30 Jun to 30 Sep 2026 | Repainting | Honest |
|---|---|---|
| 60-minute candle rule: net after costs | +$55,605 | -$3,985 |
| win rate | 56.0% | 34.1% |
| max drawdown | $3,435 | $15,698 |
| Pivots 5/5: net after costs | +$379,950 | +$2,850 |
| win rate | 99.7% | 37.7% |

With tight exits the higher-timeframe gap shrinks: at a 40-tick stop and 80-tick target over the same months it was -$220 against -$3,140, because a 10-point NQ stop is hit inside the hour whatever the hour's colour. Backdated pivots stay near 100% wins at any setting, because the entry is the extreme itself. TradingView's own data and bar alignment will give different figures. These are not results of any HuntersAlgo product.

---|---|---|
| 60-minute candle colour: net after costs | +$1,273,732 | −$51,722 |
| win rate | 85.7% | 38.8% |
| max drawdown | $9,945 | $87,515 |
| Pivots 5/5: net after costs | +$3,577,158 | +$12,088 |
| win rate | 98.4% | 43.5% |

TradingView's own data and bar alignment will give different figures; the gap is the point. These are not results of any HuntersAlgo product.

---

## Description

A repainting script can produce a backtest that looks unbeatable and cannot be traded. This strategy shows how large that gap is on your own symbol. It runs one deliberately simple entry rule two ways on the same bars, through the same stops, targets, trailing, break-even, partials, session rules and daily limits, with the same commission and slippage, and puts the two results side by side in a table: once using only information that existed at each bar, and once using information that repaints.

**Two kinds of repainting**

1. **Higher timeframe.** Rule: hold long while the higher-timeframe candle is green, short while it is red. The repainting version uses `request.security()` with `lookahead_on` and no offset, which tells each chart bar the colour of the higher-timeframe candle before that candle has closed. The honest version uses the previous, finished candle (`close[1] > open[1]` with lookahead), the standard non-repainting pattern.
2. **Pivots.** Rule: buy pivot lows, sell pivot highs. The backdated version fills at the pivot's exact high or low, which is how a chart that draws pivots back in time makes a strategy look. The honest version fills at the next bar's open after the pivot is confirmed, which is the earliest anyone could have known.

**How to read it**

- The table shows net result after costs, number of trades, win rate and maximum drawdown for both versions, plus which one is live-achievable.
- Strategy Tester trades the honest version by default. In higher-timeframe mode you can switch "Strategy Tester trades" to Repainting to see the full report a repainting script would show you. Pivots mode always trades the honest version in Strategy Tester, because an order cannot be filled in the past.
- Diamonds mark where the honest higher-timeframe signal flips; circles mark the repainting flips. In pivots mode, crosses sit on the backdated pivot bar and triangles on the bar where the pivot was confirmed.

**Settings**

- Kind of repainting and which version Strategy Tester trades; higher timeframe (must be above the chart's); pivot bars left and right
- Entry: contract size, trade direction, reverse on opposite signal
- Exit Mode: Static (stop and target in ticks), ATR (multiples of ATR) or Trailing (starting stop, then follows price once in profit by the trail offset)
- Break-even trigger and offset; up to three partial take-profits with a runner
- Up to two sessions and two blackouts in New York time, a day filter, and force close at a set time
- Per day: max trades, profit target and loss limit, applied to each version separately
- Commission and slippage used in the table. Keep these equal to the Properties tab so the honest column matches Strategy Tester.
- Defaults are sized for NQ on a 5-minute chart; scale the ticks for other markets.

**Notes**

- Forming-bar repainting is not included: history only stores finished bars, so it cannot inflate a historical backtest. The companion indicator, No-Repaint Honesty Kit, tracks it live.
- Both rules are examples chosen because they make repainting easy to see. Neither is a recommended way to trade, and the honest results show that.
- The table's honest column books the same fills as Strategy Tester; small differences can come from how the open trade at the end is counted.
