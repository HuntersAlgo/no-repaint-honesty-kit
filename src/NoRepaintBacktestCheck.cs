// NoRepaintBacktestCheck - NinjaTrader 8 port of src/no_repaint_backtest_check.pine (No-Repaint Backtest Check).
// Mozilla Public License 2.0, by HuntersAlgo.
//
// One simple entry rule runs two ways on the same bars, through the same exits, session, force-close
// and daily-limit rules and the same costs, and both results are shown side by side: once using
// information that was really available at each bar (honest), once using information that repaints.
//
//   Higher timeframe  Long when the higher-timeframe candle turns green, short when it turns red.
//                     Repainting: the colour of the higher-timeframe candle the bar belongs to, read
//                     before that candle has closed (the Pine request.security lookahead bug). In a
//                     backtest this peeks at later bars of the same candle; live it is the forming colour.
//                     Honest: the colour of the previous, finished higher-timeframe candle.
//   Pivots            Buy pivot lows, sell pivot highs. Backdated: enters at the pivot's own low or high,
//                     then plays out the bars since. Honest: enters at the next open after the pivot is
//                     confirmed, PivotRight bars later.
//
// The two ledgers are booked by the strategy itself, bar by bar, exactly as in the Pine script: orders
// decided at a close fill at the next open, exits are walked through each bar in the order open,
// nearer extreme, other extreme, close. NinjaTrader's own orders (the Strategy Analyzer report) trade the
// honest version by default; set "Strategy Analyzer trades" to Repainting to see that version's report
// in Higher timeframe mode. Backdated pivot entries cannot be placed by a real order, so Pivots mode
// always trades the honest version natively; the table and the report file show both.
//
// Differences from the Pine script, forced by NinjaTrader:
//   - Higher-timeframe candles are built from the chart's own bars, bucketed on the New York clock
//     (intraday) or by the 18:00 New York trading day (1440 minutes and up). TradingView aligns them to
//     the exchange session, which is the same for 60 minutes on CME futures.
//   - Force close and daily-limit exits are market orders, so they fill at the next bar's open rather
//     than at the close (Pine closes immediately). The ledgers book them at the close, as Pine does.
//   - Break-even and trailing stops are moved on the native orders at each bar close to the ledger's
//     stop price; Pine's trailing exit follows price intrabar.
//   - Colours are fixed (honest orange, repainting red). Sessions are typed as HHMM-HHMM, New York time.
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
	public class NoRepaintBacktestCheck : Strategy
	{
		// One ledger per version. Both book the same fills, exits, limits and costs.
		private class Ledger
		{
			public NoRepaintBacktestCheck P;
			public string Name;
			public int Pos, Qty;
			public double Entry = double.NaN, Sl = double.NaN, SlInit = double.NaN, Tp = double.NaN, Best = double.NaN;
			public bool BeDone;
			public double P1 = double.NaN, P2 = double.NaN, P3 = double.NaN;
			public double TradePnl, Net, Peak, MaxDD;
			public int Trades, Wins;
			public int Pending, PendSl, PendTp, TSl, TTp;
			public bool PendExit;
			public double DayStart, LastEq;
			public int DayTrades;
			public bool Halted;
			public DateTime EntryTime;
			public List<string> Log = new List<string>();

			public double Equity(double px)
			{
				return Net + (Pos != 0 ? (px - Entry) * Pos * P.pointValue * Qty : 0.0);
			}

			// Close n contracts at px.
			public void Book(double px, int n)
			{
				if (Pos == 0 || n <= 0)
					return;
				int q = Math.Min(n, Qty);
				double g = (px - Entry) * Pos * P.pointValue * q - P.sideCost * q;
				Net += g;
				TradePnl += g;
				Qty -= q;
				if (Qty == 0)
				{
					Trades++;
					if (TradePnl > 0)
						Wins++;
					if (P.WriteReport)
						Log.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1:yyyy-MM-dd HH:mm},{2},{3},{4:yyyy-MM-dd HH:mm},{5},{6:0.00}",
							Name, EntryTime, Pos > 0 ? "Long" : "Short", Entry, P.Time[0], px, TradePnl));
					Pos = 0;
					Entry = double.NaN;
					Sl = double.NaN;
					Tp = double.NaN;
				}
			}

			public void Enter(int dir, double px, int slT, int tpT, DateTime when)
			{
				double tick = P.TickSize;
				Pos = dir;
				Qty = P.Contracts;
				Entry = px;
				Sl = px - dir * slT * tick;
				SlInit = Sl;
				Tp = tpT > 0 ? px + dir * tpT * tick : double.NaN;
				Best = px;
				BeDone = false;
				P1 = P.PartialOn && P.Partial1Contracts > 0 ? px + dir * P.Partial1Ticks * tick : double.NaN;
				P2 = P.PartialOn && P.Partial2Contracts > 0 ? px + dir * P.Partial2Ticks * tick : double.NaN;
				P3 = P.PartialOn && P.Partial3Contracts > 0 ? px + dir * P.Partial3Ticks * tick : double.NaN;
				TSl = slT;
				TTp = tpT;
				TradePnl = -P.sideCost * P.Contracts;
				Net -= P.sideCost * P.Contracts;
				DayTrades++;
				EntryTime = when;
			}

			// Price moves from a to b inside a bar: book targets and stops it crosses, then ratchet the stop.
			public void Walk(double a, double b)
			{
				if (Pos == 0)
					return;
				int dir = Pos;
				double tick = P.TickSize;
				if ((b - a) * dir > 0)
				{
					if (!double.IsNaN(P1) && (b - P1) * dir >= 0)
					{
						Book(P1, P.Partial1Contracts);
						P1 = double.NaN;
					}
					if (Pos != 0 && !double.IsNaN(P2) && (b - P2) * dir >= 0)
					{
						Book(P2, P.Partial2Contracts);
						P2 = double.NaN;
					}
					if (Pos != 0 && !double.IsNaN(P3) && (b - P3) * dir >= 0)
					{
						Book(P3, P.Partial3Contracts);
						P3 = double.NaN;
					}
					if (Pos != 0 && !double.IsNaN(Tp) && (b - Tp) * dir >= 0)
						Book(Tp, Qty);
					if (Pos != 0)
					{
						Best = dir > 0 ? Math.Max(Best, b) : Math.Min(Best, b);
						double exc = (Best - Entry) * dir;
						if (P.BreakEvenOn && !BeDone && exc >= P.BreakEvenTrigger * tick)
						{
							BeDone = true;
							double be = Entry + dir * P.BreakEvenOffset * tick;
							Sl = dir > 0 ? Math.Max(Sl, be) : Math.Min(Sl, be);
						}
						if (P.ExitMode == NRCExitMode.Trailing && exc >= P.TrailOffset * tick)
						{
							double tr = Best - dir * P.TrailStop * tick;
							Sl = dir > 0 ? Math.Max(Sl, tr) : Math.Min(Sl, tr);
						}
					}
				}
				else if ((Sl - b) * dir >= 0)
					Book((Sl - a) * dir >= 0 ? a : Sl, Qty);
			}

			// One whole bar, in the order Strategy Tester assumes: open, the nearer extreme, the other, close.
			public void Bar(double o, double h, double l, double c)
			{
				if (Pos != 0)
				{
					if ((Sl - o) * Pos >= 0)
						Book(o, Qty);
					else if (!double.IsNaN(Tp) && (o - Tp) * Pos >= 0)
						Book(o, Qty);
				}
				if (Pos != 0)
				{
					if (Math.Abs(h - o) < Math.Abs(o - l))
					{
						Walk(o, h);
						Walk(h, l);
						Walk(l, c);
					}
					else
					{
						Walk(o, l);
						Walk(l, h);
						Walk(h, c);
					}
				}
			}

			public bool CanEnter(int dir)
			{
				return (dir > 0 ? P.TradeDirection != NRCDirection.ShortOnly : P.TradeDirection != NRCDirection.LongOnly)
					&& !Halted && (!P.MaxTradesOn || DayTrades < P.MaxTrades);
			}

			// A signal decided at this bar's close: queue the entry for the next open, or an exit if
			// entries are closed right now.
			public void Decide(int sig, bool timeOK, bool forceNow, int slT, int tpT)
			{
				bool ok = sig != 0 && timeOK && !forceNow && CanEnter(sig);
				bool opp = sig != 0 && Pos != 0 && Pos != sig && P.ReverseOnOpposite;
				if (ok && (Pos == 0 || opp))
				{
					Pending = sig;
					PendSl = slT;
					PendTp = tpT;
				}
				if (opp && !ok)
					PendExit = true;
			}
		}

		private Ledger honest, repaint;
		private TimeZoneInfo nyTz;
		private double pointValue, sideCost;
		private double atrVal;
		private int atrCount;
		private double atrSum;
		private Series<bool> entryTimeOKSeries;
		private int[] sess1, sess2, bo1, bo2;
		private long prevTradingDay = long.MinValue;
		// Higher-timeframe state: the current bucket, its first open and latest close, and the colours
		// seen at the last bar.
		private long htfBucket = long.MinValue;
		private double htfOpen, htfLastClose;
		private bool htfGreenHonest, prevHonestGreen, prevRepaintGreen;
		private long repaintBucket = long.MinValue;
		private bool repaintBucketGreen;
		private bool reportWritten;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Runs one entry rule two ways on the same bars, honest and repainting, through the same exits and costs, and shows both results side by side.";
				Name = "NoRepaintBacktestCheck";
				Calculate = Calculate.OnBarClose;
				EntriesPerDirection = 4;
				EntryHandling = EntryHandling.UniqueEntries;
				IsExitOnSessionCloseStrategy = false;
				ExitOnSessionCloseSeconds = 30;
				IsFillLimitOnTouch = false;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
				OrderFillResolution = OrderFillResolution.Standard;
				Slippage = 1;
				StartBehavior = StartBehavior.WaitUntilFlat;
				TimeInForce = TimeInForce.Gtc;
				TraceOrders = false;
				RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
				StopTargetHandling = StopTargetHandling.PerEntryExecution;
				BarsRequiredToTrade = 0;
				IsInstantiatedOnEachOptimizationIteration = true;

				Mode = NRCMode.HigherTimeframe;
				NativeVersion = NRCVersion.Honest;
				HtfMinutes = 60;
				PivotLeft = 5;
				PivotRight = 5;

				Contracts = 1;
				TradeDirection = NRCDirection.Both;
				ReverseOnOpposite = true;

				ExitMode = NRCExitMode.Static;
				StaticSL = 120;
				StaticTP = 240;
				AtrPeriod = 14;
				AtrSLMultiplier = 1.5;
				AtrTPMultiplier = 3.0;
				TrailStop = 80;
				TrailOffset = 20;
				BreakEvenOn = false;
				BreakEvenTrigger = 20;
				BreakEvenOffset = 2;
				PartialOn = false;
				Partial1Contracts = 1;
				Partial1Ticks = 40;
				Partial2Contracts = 0;
				Partial2Ticks = 60;
				Partial3Contracts = 0;
				Partial3Ticks = 80;

				TimeFilterOn = true;
				Session1 = "0930-1500";
				Session2On = false;
				Session2 = "1330-1530";
				DayFilterOn = false;
				Monday = true;
				Tuesday = true;
				Wednesday = true;
				Thursday = true;
				Friday = true;
				Sunday = true;
				ForceCloseOn = true;
				ForceCloseHour = 15;
				ForceCloseMinute = 55;
				Blackout1On = false;
				Blackout1 = "1200-1300";
				Blackout2On = false;
				Blackout2 = "0828-0835";

				MaxTradesOn = true;
				MaxTrades = 5;
				DailyProfitOn = false;
				DailyProfitUsd = 200;
				DailyLossOn = false;
				DailyLossUsd = 200;

				Commission = 2.5;
				SlippageTicks = 1;

				ShowLines = true;
				ShowSignals = true;
				TablePosition = TextPosition.TopRight;
				WriteReport = true;

				AddPlot(new Stroke(Brushes.DarkGray, 1), PlotStyle.Line, "Stop");
				AddPlot(new Stroke(Brushes.DarkOrange, 1), PlotStyle.Line, "Target");
			}
			else if (State == State.DataLoaded)
			{
				nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
				pointValue = Instrument.MasterInstrument.PointValue;
				sideCost = Commission + SlippageTicks * TickSize * pointValue;
				honest = new Ledger { P = this, Name = "Honest" };
				repaint = new Ledger { P = this, Name = Mode == NRCMode.HigherTimeframe ? "Repainting" : "Backdated" };
				entryTimeOKSeries = new Series<bool>(this);
				sess1 = ParseSession(Session1);
				sess2 = ParseSession(Session2);
				bo1 = ParseSession(Blackout1);
				bo2 = ParseSession(Blackout2);
			}
		}

		private static int[] ParseSession(string s)
		{
			string[] parts = (s ?? "").Trim().Split('-');
			if (parts.Length != 2 || parts[0].Length != 4 || parts[1].Length != 4)
				throw new ArgumentException("Session must be HHMM-HHMM, got '" + s + "'");
			int a = int.Parse(parts[0].Substring(0, 2)) * 60 + int.Parse(parts[0].Substring(2, 2));
			int b = int.Parse(parts[1].Substring(0, 2)) * 60 + int.Parse(parts[1].Substring(2, 2));
			return new[] { a, b };
		}

		// Bar open time in [start, end), New York time; a session that crosses midnight wraps.
		private static bool InSession(int[] s, int minuteOfDay)
		{
			return s[0] <= s[1] ? minuteOfDay >= s[0] && minuteOfDay < s[1] : minuteOfDay >= s[0] || minuteOfDay < s[1];
		}

		private DateTime ToNy(DateTime t)
		{
			return TimeZoneInfo.ConvertTime(t, Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
		}

		// Open time of the bar at absolute index k, New York time. NinjaTrader stamps bars at their close.
		private DateTime OpenNyAt(int k)
		{
			if (BarsPeriod.BarsPeriodType == BarsPeriodType.Minute)
				return ToNy(Bars.GetTime(k).AddMinutes(-BarsPeriod.Value));
			if (BarsPeriod.BarsPeriodType == BarsPeriodType.Second)
				return ToNy(Bars.GetTime(k).AddSeconds(-BarsPeriod.Value));
			return ToNy(k > 0 ? Bars.GetTime(k - 1) : Bars.GetTime(k));
		}

		private static long TradingDay(DateTime openNy)
		{
			return openNy.AddHours(-18).Date.Ticks;
		}

		private long BucketAt(int k)
		{
			DateTime o = OpenNyAt(k);
			if (HtfMinutes >= 1440)
				return TradingDay(o);
			return o.Ticks / (HtfMinutes * TimeSpan.TicksPerMinute);
		}

		// Final colour of the higher-timeframe candle that bar k belongs to: reads the later bars of that
		// candle where they exist, which is exactly the information a live bar does not have.
		private bool RepaintGreenAt(int k, long bucket)
		{
			if (bucket == repaintBucket)
				return repaintBucketGreen;
			int last = k;
			int count = Bars.Count;
			while (last + 1 < count && BucketAt(last + 1) == bucket)
				last++;
			repaintBucket = bucket;
			repaintBucketGreen = Bars.GetClose(last) > htfOpen;
			return repaintBucketGreen;
		}

		private bool HtfValid()
		{
			if (BarsPeriod.BarsPeriodType == BarsPeriodType.Minute)
				return HtfMinutes > BarsPeriod.Value;
			if (BarsPeriod.BarsPeriodType == BarsPeriodType.Second)
				return HtfMinutes * 60 > BarsPeriod.Value;
			return BarsPeriod.BarsPeriodType != BarsPeriodType.Day && BarsPeriod.BarsPeriodType != BarsPeriodType.Week
				&& BarsPeriod.BarsPeriodType != BarsPeriodType.Month && BarsPeriod.BarsPeriodType != BarsPeriodType.Year;
		}

		private double TrueRange()
		{
			return CurrentBar == 0 ? High[0] - Low[0]
				: Math.Max(High[0] - Low[0], Math.Max(Math.Abs(High[0] - Close[1]), Math.Abs(Low[0] - Close[1])));
		}

		protected override void OnBarUpdate()
		{
			double tick = TickSize;
			DateTime openNy = OpenNyAt(CurrentBar);
			DateTime closeNy = ToNy(Time[0]);

			// ATR as Pine's ta.atr: Wilder's average seeded with the simple mean of the first AtrPeriod values.
			double trv = TrueRange();
			if (atrCount < AtrPeriod)
			{
				atrSum += trv;
				atrCount++;
				atrVal = atrCount == AtrPeriod ? atrSum / AtrPeriod : double.NaN;
			}
			else
				atrVal = (atrVal * (AtrPeriod - 1) + trv) / AtrPeriod;

			// Time rules
			int tod = openNy.Hour * 60 + openNy.Minute;
			DayOfWeek dow = openNy.DayOfWeek;
			bool dayOK = !DayFilterOn || (dow == DayOfWeek.Monday && Monday) || (dow == DayOfWeek.Tuesday && Tuesday)
				|| (dow == DayOfWeek.Wednesday && Wednesday) || (dow == DayOfWeek.Thursday && Thursday)
				|| (dow == DayOfWeek.Friday && Friday) || (dow == DayOfWeek.Sunday && Sunday);
			bool sessOK = !TimeFilterOn || InSession(sess1, tod) || (Session2On && InSession(sess2, tod));
			bool blackout = (Blackout1On && InSession(bo1, tod)) || (Blackout2On && InSession(bo2, tod));
			bool entryTimeOK = sessOK && dayOK && !blackout;
			entryTimeOKSeries[0] = entryTimeOK;
			int closeMin = closeNy.Hour * 60 + closeNy.Minute;
			bool forceNow = ForceCloseOn && closeMin >= ForceCloseHour * 60 + ForceCloseMinute;
			long tday = TradingDay(openNy);
			bool newDay = prevTradingDay != long.MinValue && tday != prevTradingDay;
			prevTradingDay = tday;

			// Exit distances for a trade signalled on this bar, in ticks. 0 take-profit ticks means none.
			double atrNow = double.IsNaN(atrVal) ? 0.0 : atrVal;
			int slTicks = ExitMode == NRCExitMode.ATR ? Math.Max(1, (int)Math.Round(atrNow * AtrSLMultiplier / tick, MidpointRounding.AwayFromZero))
				: ExitMode == NRCExitMode.Trailing ? TrailStop : StaticSL;
			int tpTicks = ExitMode == NRCExitMode.ATR ? (int)Math.Round(atrNow * AtrTPMultiplier / tick, MidpointRounding.AwayFromZero)
				: ExitMode == NRCExitMode.Trailing ? 0 : StaticTP;

			Ledger[] both = { honest, repaint };

			// 1. New trading day: reset the daily counters.
			if (newDay)
				foreach (Ledger s in both)
				{
					s.DayStart = s.LastEq;
					s.DayTrades = 0;
					s.Halted = false;
				}

			// 2. Orders decided at the last bar's close fill at this bar's open.
			foreach (Ledger s in both)
			{
				if (s.PendExit && s.Pos != 0)
					s.Book(Open[0], s.Qty);
				if (s.Pending != 0)
				{
					if (s.Pos != 0 && s.Pos != s.Pending)
						s.Book(Open[0], s.Qty);
					if (s.Pos == 0)
						s.Enter(s.Pending, Open[0], s.PendSl, s.PendTp, Time[0]);
				}
				s.Pending = 0;
				s.PendExit = false;
			}

			// 3. Exits inside this bar.
			honest.Bar(Open[0], High[0], Low[0], Close[0]);
			repaint.Bar(Open[0], High[0], Low[0], Close[0]);

			// 4. Force close and daily limits, checked at the close.
			foreach (Ledger s in both)
			{
				if (forceNow && s.Pos != 0)
					s.Book(Close[0], s.Qty);
				double dayPnl = s.Equity(Close[0]) - s.DayStart;
				if ((DailyLossOn && dayPnl <= -DailyLossUsd) || (DailyProfitOn && dayPnl >= DailyProfitUsd))
				{
					s.Halted = true;
					if (s.Pos != 0)
						s.Book(Close[0], s.Qty);
				}
			}

			// Signals
			bool isHtf = Mode == NRCMode.HigherTimeframe;
			bool htfValid = HtfValid();
			int htfHonestSig = 0, htfRepaintSig = 0, pivSig = 0;
			double pivPrice = double.NaN;
			if (isHtf)
			{
				long bucket = BucketAt(CurrentBar);
				if (bucket != htfBucket)
				{
					if (htfBucket != long.MinValue)
						htfGreenHonest = htfLastClose > htfOpen;
					htfBucket = bucket;
					htfOpen = Open[0];
				}
				htfLastClose = Close[0];
				bool repaintGreen = RepaintGreenAt(CurrentBar, bucket);
				if (CurrentBar > 0)
				{
					htfHonestSig = htfGreenHonest != prevHonestGreen ? (htfGreenHonest ? 1 : -1) : 0;
					htfRepaintSig = repaintGreen != prevRepaintGreen ? (repaintGreen ? 1 : -1) : 0;
				}
				prevHonestGreen = htfGreenHonest;
				prevRepaintGreen = repaintGreen;
			}
			else if (CurrentBar >= PivotLeft + PivotRight)
			{
				int j = PivotRight;
				bool isPh = true, isPl = true;
				for (int k = 1; k <= PivotLeft; k++)
				{
					isPh &= High[j + k] < High[j];
					isPl &= Low[j + k] > Low[j];
				}
				for (int k = 1; k <= PivotRight; k++)
				{
					isPh &= High[j - k] <= High[j];
					isPl &= Low[j - k] >= Low[j];
				}
				pivSig = isPl ? 1 : isPh ? -1 : 0;
				pivPrice = isPl ? Low[j] : High[j];
			}

			if (isHtf && htfValid)
			{
				honest.Decide(htfHonestSig, entryTimeOK, forceNow, slTicks, tpTicks);
				repaint.Decide(htfRepaintSig, entryTimeOK, forceNow, slTicks, tpTicks);
			}
			else if (!isHtf)
			{
				honest.Decide(pivSig, entryTimeOK, forceNow, slTicks, tpTicks);
				// Backdated: enter at the pivot's own price on the pivot bar, then play out the bars since.
				if (pivSig != 0 && (repaint.Pos == 0 || (repaint.Pos != pivSig && ReverseOnOpposite)))
				{
					if (repaint.Pos != 0)
						repaint.Book(pivPrice, repaint.Qty);
					if (entryTimeOKSeries[PivotRight] && repaint.CanEnter(pivSig))
					{
						int r = PivotRight;
						repaint.Enter(pivSig, pivPrice, slTicks, tpTicks, Time[r]);
						double o = Open[r], h = High[r], l = Low[r], c = Close[r];
						bool upFirst = Math.Abs(h - o) < Math.Abs(o - l);
						// The rest of the pivot bar after its extreme, then each bar since.
						if (pivSig > 0)
						{
							if (upFirst)
								repaint.Walk(l, c);
							else
							{
								repaint.Walk(l, h);
								repaint.Walk(h, c);
							}
						}
						else
						{
							if (upFirst)
							{
								repaint.Walk(h, l);
								repaint.Walk(l, c);
							}
							else
								repaint.Walk(h, c);
						}
						for (int k = r - 1; k >= 0; k--)
							repaint.Bar(Open[k], High[k], Low[k], Close[k]);
					}
				}
			}

			foreach (Ledger s in both)
			{
				double eq = s.Equity(Close[0]);
				s.Peak = Math.Max(s.Peak, eq);
				s.MaxDD = Math.Max(s.MaxDD, s.Peak - eq);
				s.LastEq = eq;
			}

			// Native orders mirror the chosen ledger's decisions.
			bool useRepaint = isHtf && NativeVersion == NRCVersion.Repainting;
			Ledger drv = useRepaint ? repaint : honest;

			if (Position.MarketPosition != MarketPosition.Flat && (forceNow || drv.Halted || drv.PendExit))
			{
				string why = forceNow ? "Force close" : drv.Halted ? "Daily limit" : "Opposite signal";
				if (Position.MarketPosition == MarketPosition.Long)
					ExitLong(why);
				else
					ExitShort(why);
			}

			if (drv.Pending != 0)
				SubmitEntry(drv.Pending, drv.PendSl, drv.PendTp);
			else if (Position.MarketPosition != MarketPosition.Flat && drv.Pos != 0 && Math.Abs(drv.Sl - drv.SlInit) > tick / 2)
				MoveStops(Position.MarketPosition == MarketPosition.Long ? 1 : -1, drv.Sl);

			// Display
			if (ShowLines && drv.Pos != 0)
			{
				Values[0][0] = drv.Sl;
				if (!double.IsNaN(drv.Tp))
					Values[1][0] = drv.Tp;
			}
			if (ShowSignals)
			{
				if (isHtf && htfValid && htfHonestSig != 0)
					Draw.Diamond(this, "nrH" + CurrentBar, false, 0, htfHonestSig > 0 ? Low[0] - 4 * tick : High[0] + 4 * tick, Brushes.DarkOrange);
				if (isHtf && htfValid && htfRepaintSig != 0)
					Draw.Dot(this, "nrR" + CurrentBar, false, 0, htfRepaintSig > 0 ? Low[0] - 10 * tick : High[0] + 10 * tick, Brushes.IndianRed);
				if (!isHtf && pivSig != 0)
				{
					Draw.Text(this, "nrB" + CurrentBar, false, "x", PivotRight, pivSig > 0 ? Low[PivotRight] - 6 * tick : High[PivotRight] + 6 * tick, 0, Brushes.IndianRed, new SimpleFont("Arial", 10), System.Windows.TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
					if (pivSig > 0)
						Draw.TriangleUp(this, "nrC" + CurrentBar, false, 0, Low[0] - 4 * tick, Brushes.DarkOrange);
					else
						Draw.TriangleDown(this, "nrC" + CurrentBar, false, 0, High[0] + 4 * tick, Brushes.DarkOrange);
				}
			}

			if (CurrentBar >= Bars.Count - 2 || State == State.Realtime)
			{
				string table = TableText(isHtf, htfValid, useRepaint);
				Draw.TextFixed(this, "nrTable", table, TablePosition, Brushes.Gainsboro, new SimpleFont("Consolas", 12),
					Brushes.DimGray, new SolidColorBrush(Color.FromArgb(235, 20, 20, 22)), 100);
				if (WriteReport && (!reportWritten || State == State.Realtime))
					WriteReportFile(table);
			}
		}

		private string[] LegNames(int dir)
		{
			string p = dir > 0 ? "Long" : "Short";
			return new[] { p + " P1", p + " P2", p + " P3", p + " X" };
		}

		// Contracts per leg: up to three partials, the rest is the runner.
		private int[] LegQty()
		{
			int left = Contracts;
			int[] q = new int[4];
			int[] want = PartialOn ? new[] { Partial1Contracts, Partial2Contracts, Partial3Contracts } : new[] { 0, 0, 0 };
			for (int i = 0; i < 3; i++)
			{
				q[i] = Math.Min(Math.Max(0, want[i]), left);
				left -= q[i];
			}
			q[3] = left;
			return q;
		}

		private void SubmitEntry(int dir, int slT, int tpT)
		{
			string[] names = LegNames(dir);
			int[] qty = LegQty();
			int[] legTp = { Partial1Ticks, Partial2Ticks, Partial3Ticks, tpT };
			for (int i = 0; i < 4; i++)
			{
				if (qty[i] <= 0)
					continue;
				SetStopLoss(names[i], CalculationMode.Ticks, slT, false);
				if (legTp[i] > 0)
					SetProfitTarget(names[i], CalculationMode.Ticks, legTp[i]);
				if (dir > 0)
					EnterLong(qty[i], names[i]);
				else
					EnterShort(qty[i], names[i]);
			}
		}

		// Break-even and trailing: move the native stops to the ledger's stop, kept on the right side of price.
		private void MoveStops(int dir, double stop)
		{
			double px = dir > 0 ? Math.Min(stop, Close[0] - TickSize) : Math.Max(stop, Close[0] + TickSize);
			foreach (string n in LegNames(dir))
				SetStopLoss(n, CalculationMode.Price, px, false);
		}

		private static string Money(double v)
		{
			return (v < 0 ? "-$" : "$") + Math.Abs(v).ToString("#,##0", CultureInfo.InvariantCulture);
		}

		private static string WinRate(Ledger s)
		{
			return s.Trades > 0 ? (100.0 * s.Wins / s.Trades).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "-";
		}

		private string ExitText()
		{
			string b = ExitMode == NRCExitMode.Static ? "SL " + StaticSL + "t, TP " + (StaticTP > 0 ? StaticTP + "t" : "none")
				: ExitMode == NRCExitMode.ATR ? "ATR " + AtrSLMultiplier.ToString(CultureInfo.InvariantCulture) + "x / " + AtrTPMultiplier.ToString(CultureInfo.InvariantCulture) + "x"
				: "Trail " + TrailStop + "t after " + TrailOffset + "t";
			return b + (BreakEvenOn ? ", BE" : "") + (PartialOn ? ", partials" : "");
		}

		private string TableText(bool isHtf, bool htfValid, bool useRepaint)
		{
			string[,] rows =
			{
				{ "No-Repaint Backtest Check", isHtf ? "Repainting" : "Backdated", "Honest" },
				{ "Net, after costs", Money(repaint.Net), Money(honest.Net) },
				{ "Trades", repaint.Trades.ToString(), honest.Trades.ToString() },
				{ "Win rate", WinRate(repaint), WinRate(honest) },
				{ "Max drawdown", Money(repaint.MaxDD), Money(honest.MaxDD) },
				{ "Live, achievable?", "no", "yes" },
				{ "Strategy Analyzer trades", useRepaint ? "this column" : "", useRepaint ? "" : "this column" },
				{ "Exits", ExitText(), Contracts + " contract" + (Contracts == 1 ? "" : "s") },
				{ isHtf ? (htfValid ? HtfMinutes + "-minute candles" : "Pick a timeframe above the chart's") : "Pivots " + PivotLeft + "/" + PivotRight, "by HuntersAlgo", "MPL 2.0" },
			};
			int[] w = new int[3];
			for (int r = 0; r < rows.GetLength(0); r++)
				for (int c = 0; c < 3; c++)
					w[c] = Math.Max(w[c], rows[r, c].Length);
			StringBuilder sb = new StringBuilder();
			for (int r = 0; r < rows.GetLength(0); r++)
			{
				sb.Append(rows[r, 0].PadRight(w[0] + 2)).Append(rows[r, 1].PadRight(w[1] + 2)).Append(rows[r, 2]);
				if (r < rows.GetLength(0) - 1)
					sb.Append('\n');
			}
			return sb.ToString();
		}

		// Summary and both ledgers' trades in Documents\NinjaTrader 8\NoRepaintCheck, one file per run setup.
		private void WriteReportFile(string table)
		{
			try
			{
				string dir = Path.Combine(Core.Globals.UserDataDir, "NoRepaintCheck");
				Directory.CreateDirectory(dir);
				string name = string.Format("{0} {1} {2} {3}", Instrument.FullName, BarsPeriod.Value, BarsPeriod.BarsPeriodType, Mode);
				foreach (char ch in Path.GetInvalidFileNameChars())
					name = name.Replace(ch, '_');
				StringBuilder sb = new StringBuilder();
				sb.AppendLine(table);
				sb.AppendLine();
				sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "bars {0:yyyy-MM-dd HH:mm} to {1:yyyy-MM-dd HH:mm} ({2} bars), side cost {3:0.00}",
					Bars.GetTime(0), Time[0], CurrentBar + 1, sideCost));
				sb.AppendLine("version,entry_time,side,entry,exit_time,exit,pnl");
				foreach (string l in honest.Log)
					sb.AppendLine(l);
				foreach (string l in repaint.Log)
					sb.AppendLine(l);
				File.WriteAllText(Path.Combine(dir, name + ".txt"), sb.ToString());
				reportWritten = true;
			}
			catch (Exception e)
			{
				Print("NoRepaintBacktestCheck report not written: " + e.Message);
			}
		}

		#region Properties
		[NinjaScriptProperty]
		[Display(Name = "Kind of repainting", Order = 1, GroupName = "0. What to compare")]
		public NRCMode Mode { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Strategy Analyzer trades", Description = "Pivots mode always trades the honest version, because an order cannot be filled in the past.", Order = 2, GroupName = "0. What to compare")]
		public NRCVersion NativeVersion { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Higher timeframe (minutes)", Order = 3, GroupName = "0. What to compare")]
		public int HtfMinutes { get; set; }

		[NinjaScriptProperty]
		[Range(1, 120)]
		[Display(Name = "Pivot bars to the left", Order = 4, GroupName = "0. What to compare")]
		public int PivotLeft { get; set; }

		[NinjaScriptProperty]
		[Range(1, 120)]
		[Display(Name = "Pivot bars to the right", Order = 5, GroupName = "0. What to compare")]
		public int PivotRight { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Contract Size", Order = 1, GroupName = "1. Entry - Core")]
		public int Contracts { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Trade Direction", Order = 2, GroupName = "1. Entry - Core")]
		public NRCDirection TradeDirection { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Reverse on opposite signal", Description = "On: an opposite signal closes the trade and enters the other way. Outside the session it only closes.", Order = 3, GroupName = "1. Entry - Core")]
		public bool ReverseOnOpposite { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Exit Mode", Order = 1, GroupName = "2a. Exit - Mode")]
		public NRCExitMode ExitMode { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Static SL (Ticks)", Order = 1, GroupName = "2b. Exit - Static & ATR")]
		public int StaticSL { get; set; }

		[NinjaScriptProperty]
		[Range(0, int.MaxValue)]
		[Display(Name = "Static TP (Ticks)", Description = "0 = no take profit", Order = 2, GroupName = "2b. Exit - Static & ATR")]
		public int StaticTP { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "ATR Period", Order = 3, GroupName = "2b. Exit - Static & ATR")]
		public int AtrPeriod { get; set; }

		[NinjaScriptProperty]
		[Range(0.1, double.MaxValue)]
		[Display(Name = "ATR SL Multiplier", Order = 4, GroupName = "2b. Exit - Static & ATR")]
		public double AtrSLMultiplier { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, double.MaxValue)]
		[Display(Name = "ATR TP Multiplier", Description = "0 = no take profit", Order = 5, GroupName = "2b. Exit - Static & ATR")]
		public double AtrTPMultiplier { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Trail Stop (Ticks)", Description = "Exit Mode Trailing: the stop starts this far from entry and follows the best price at this distance.", Order = 1, GroupName = "2c. Exit - Trail")]
		public int TrailStop { get; set; }

		[NinjaScriptProperty]
		[Range(0, int.MaxValue)]
		[Display(Name = "Trail Offset (Ticks)", Description = "Profit needed before the stop starts to follow price.", Order = 2, GroupName = "2c. Exit - Trail")]
		public int TrailOffset { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Break-Even", Order = 1, GroupName = "2d. Exit - Break-Even")]
		public bool BreakEvenOn { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "BE Trigger (Ticks)", Order = 2, GroupName = "2d. Exit - Break-Even")]
		public int BreakEvenTrigger { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "BE Offset (Ticks)", Order = 3, GroupName = "2d. Exit - Break-Even")]
		public int BreakEvenOffset { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Partial TP", Description = "Contracts left after the partials run to the main exit.", Order = 1, GroupName = "2e. Exit - Partials")]
		public bool PartialOn { get; set; }

		[NinjaScriptProperty]
		[Range(0, int.MaxValue)]
		[Display(Name = "Partial 1 Contracts", Order = 2, GroupName = "2e. Exit - Partials")]
		public int Partial1Contracts { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Partial 1 TP (Ticks)", Order = 3, GroupName = "2e. Exit - Partials")]
		public int Partial1Ticks { get; set; }

		[NinjaScriptProperty]
		[Range(0, int.MaxValue)]
		[Display(Name = "Partial 2 Contracts", Order = 4, GroupName = "2e. Exit - Partials")]
		public int Partial2Contracts { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Partial 2 TP (Ticks)", Order = 5, GroupName = "2e. Exit - Partials")]
		public int Partial2Ticks { get; set; }

		[NinjaScriptProperty]
		[Range(0, int.MaxValue)]
		[Display(Name = "Partial 3 Contracts", Order = 6, GroupName = "2e. Exit - Partials")]
		public int Partial3Contracts { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Partial 3 TP (Ticks)", Order = 7, GroupName = "2e. Exit - Partials")]
		public int Partial3Ticks { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Time Filter", Order = 1, GroupName = "3a. Time - Sessions (New York)")]
		public bool TimeFilterOn { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Session 1 (HHMM-HHMM)", Order = 2, GroupName = "3a. Time - Sessions (New York)")]
		public string Session1 { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Session 2", Order = 3, GroupName = "3a. Time - Sessions (New York)")]
		public bool Session2On { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Session 2 (HHMM-HHMM)", Order = 4, GroupName = "3a. Time - Sessions (New York)")]
		public string Session2 { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Day Filter", Order = 1, GroupName = "3b. Time - Days")]
		public bool DayFilterOn { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Mon", Order = 2, GroupName = "3b. Time - Days")]
		public bool Monday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Tue", Order = 3, GroupName = "3b. Time - Days")]
		public bool Tuesday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Wed", Order = 4, GroupName = "3b. Time - Days")]
		public bool Wednesday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Thu", Order = 5, GroupName = "3b. Time - Days")]
		public bool Thursday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Fri", Order = 6, GroupName = "3b. Time - Days")]
		public bool Friday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Sun", Order = 7, GroupName = "3b. Time - Days")]
		public bool Sunday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Force Close EOD", Order = 1, GroupName = "3c. Time - Force Close & Blackout")]
		public bool ForceCloseOn { get; set; }

		[NinjaScriptProperty]
		[Range(0, 23)]
		[Display(Name = "Force Close hour", Order = 2, GroupName = "3c. Time - Force Close & Blackout")]
		public int ForceCloseHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Force Close minute", Order = 3, GroupName = "3c. Time - Force Close & Blackout")]
		public int ForceCloseMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Blackout", Order = 4, GroupName = "3c. Time - Force Close & Blackout")]
		public bool Blackout1On { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Blackout (HHMM-HHMM)", Order = 5, GroupName = "3c. Time - Force Close & Blackout")]
		public string Blackout1 { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Blackout 2", Order = 6, GroupName = "3c. Time - Force Close & Blackout")]
		public bool Blackout2On { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Blackout 2 (HHMM-HHMM)", Order = 7, GroupName = "3c. Time - Force Close & Blackout")]
		public string Blackout2 { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Max Trades/Day", Order = 1, GroupName = "4. Risk (per version, per trading day)")]
		public bool MaxTradesOn { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Max trades", Order = 2, GroupName = "4. Risk (per version, per trading day)")]
		public int MaxTrades { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Daily Profit Target", Order = 3, GroupName = "4. Risk (per version, per trading day)")]
		public bool DailyProfitOn { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, double.MaxValue)]
		[Display(Name = "Daily Profit Target ($)", Order = 4, GroupName = "4. Risk (per version, per trading day)")]
		public double DailyProfitUsd { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Daily Loss Limit", Order = 5, GroupName = "4. Risk (per version, per trading day)")]
		public bool DailyLossOn { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, double.MaxValue)]
		[Display(Name = "Daily Loss Limit ($)", Order = 6, GroupName = "4. Risk (per version, per trading day)")]
		public double DailyLossUsd { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, double.MaxValue)]
		[Display(Name = "Commission per contract per side ($)", Description = "Keep equal to the commission template used by the Strategy Analyzer.", Order = 1, GroupName = "5. Costs in the comparison table")]
		public double Commission { get; set; }

		[NinjaScriptProperty]
		[Range(0, int.MaxValue)]
		[Display(Name = "Slippage per side (ticks)", Description = "Keep equal to the strategy's Slippage setting.", Order = 2, GroupName = "5. Costs in the comparison table")]
		public int SlippageTicks { get; set; }

		[Display(Name = "TP/SL Lines", Order = 1, GroupName = "6. Display")]
		public bool ShowLines { get; set; }

		[Display(Name = "Signal markers", Order = 2, GroupName = "6. Display")]
		public bool ShowSignals { get; set; }

		[Display(Name = "Table position", Order = 3, GroupName = "6. Display")]
		public TextPosition TablePosition { get; set; }

		[Display(Name = "Write report file", Description = "Documents\\NinjaTrader 8\\NoRepaintCheck: the table and both versions' trades.", Order = 4, GroupName = "6. Display")]
		public bool WriteReport { get; set; }
		#endregion
	}

	public enum NRCMode { HigherTimeframe, Pivots }
	public enum NRCVersion { Honest, Repainting }
	public enum NRCDirection { Both, LongOnly, ShortOnly }
	public enum NRCExitMode { Static, ATR, Trailing }
}
