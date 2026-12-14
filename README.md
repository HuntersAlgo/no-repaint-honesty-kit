# No-Repaint Honesty Kit

A free, open-source TradingView indicator (Pine Script v6) that draws a repainting signal next to its honest version on the user's own chart, for three common kinds of repainting: the forming bar, `request.security()` lookahead, and backdated pivots. On a live chart it records "ghost" signals: ones that appeared while a bar was forming and were gone by the close.

It is published from the HuntersAlgo TradingView profile as a trust builder. It never contains HuntersAlgo strategy logic.

| Path | What |
|---|---|
| `src/no_repaint_honesty_kit.pine` | The script. Paste into the TradingView Pine Editor. |
| `docs/TRADINGVIEW-DESCRIPTION.md` | Publication title, description and chart guidance, written to TradingView's House Rules. |
| `src/no_repaint_backtest_check.pine` | Strategy companion: one rule booked two ways (repainting vs honest) on the same bars and costs, results side by side. |
| `docs/TRADINGVIEW-DESCRIPTION-STRATEGY.md` | Publication text for the strategy, with the Python replay preview. |
| `tools/nr_backtest_replica.py` | Python replay of the strategy's ledger on NQ 1-minute data: `python tools/nr_backtest_replica.py path/to/NQ_1min_bars.parquet` |

Licence: Mozilla Public License 2.0 (TradingView's default for open-source scripts).
