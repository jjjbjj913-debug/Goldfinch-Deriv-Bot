using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    /// <summary>
    /// Self-optimizing, self-checking bot for Volatility indices. Attach to ONE chart (e.g. Volatility 75 Index, M5).
    ///
    /// Every re-optimization:
    ///  1. WALK-FORWARD TEST of the method: for each fold it optimizes on past candles only, then trades the NEXT
    ///     unseen stretch. The combined unseen results must be profitable (profit factor and fold count) or the bot stays out.
    ///  2. If the method passes, it optimizes on all candles. Settings are chosen for ROBUSTNESS: a candidate is scored on
    ///     itself AND on slightly changed neighbours, so isolated lucky peaks lose to stable regions.
    ///  3. Costs: spread and optional commission are charged in every simulated trade.
    ///  4. Each trade's take profit is at least your minimum net profit; trades whose stop would be too big compared with
    ///     that target are skipped.
    ///  5. LIVE WATCHDOG: if recent live trades lose too much, it pauses and re-optimizes; if total live loss gets too big, it stops.
    ///
    /// Testing many combinations still finds lucky fits on random data. These checks reduce that, they do not remove it.
    /// </summary>
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class Vol75OptimizerBot : Robot
    {
        // ---------------- Optimizer ----------------
        [Parameter("Candles to study", Group = "Optimizer", DefaultValue = 2000, MinValue = 800, MaxValue = 5000)]
        public int Lookback { get; set; }

        [Parameter("Combinations per search", Group = "Optimizer", DefaultValue = 20000, MinValue = 1000, MaxValue = 1000000)]
        public int Combinations { get; set; }

        [Parameter("Max seconds per optimization", Group = "Optimizer", DefaultValue = 60, MinValue = 5, MaxValue = 600)]
        public int MaxSeconds { get; set; }

        [Parameter("Walk-forward folds", Group = "Optimizer", DefaultValue = 3, MinValue = 2, MaxValue = 6)]
        public int Folds { get; set; }

        [Parameter("Re-optimize every (bars)", Group = "Optimizer", DefaultValue = 100, MinValue = 10)]
        public int ReoptEvery { get; set; }

        [Parameter("Min trades per candidate (training)", Group = "Optimizer", DefaultValue = 30, MinValue = 5)]
        public int MinTrainTrades { get; set; }

        [Parameter("Min total walk-forward test trades", Group = "Optimizer", DefaultValue = 20, MinValue = 5)]
        public int MinTestTrades { get; set; }

        [Parameter("Min walk-forward profit factor", Group = "Optimizer", DefaultValue = 1.3, MinValue = 1.0, Step = 0.05)]
        public double MinPf { get; set; }

        // ---------------- Costs / exit ----------------
        [Parameter("Commission per 100k units per side", Group = "Costs", DefaultValue = 0, MinValue = 0, Step = 0.1)]
        public double CommissionPer100k { get; set; }

        [Parameter("Take profit when net profit >=", Group = "Exit", DefaultValue = 0.10, MinValue = 0.01, Step = 0.01)]
        public double MinNetProfit { get; set; }

        [Parameter("Skip trade if SL > x times TP", Group = "Exit", DefaultValue = 3.0, MinValue = 0.5, Step = 0.5)]
        public double MaxSlToTp { get; set; }

        // ---------------- Risk ----------------
        [Parameter("Risk per trade (% equity)", Group = "Risk", DefaultValue = 0.25, MinValue = 0.01, MaxValue = 3, Step = 0.05)]
        public double RiskPercent { get; set; }

        [Parameter("Max daily loss (% equity)", Group = "Risk", DefaultValue = 2, MinValue = 0.1)]
        public double MaxDailyLossPercent { get; set; }

        // ---------------- Live watchdog ----------------
        [Parameter("Watchdog: recent trades window", Group = "Watchdog", DefaultValue = 15, MinValue = 5)]
        public int WatchWindow { get; set; }

        [Parameter("Watchdog: pause if recent R below", Group = "Watchdog", DefaultValue = 3.0, MinValue = 0.5, Step = 0.5)]
        public double PauseIfRecentLossR { get; set; }

        [Parameter("Watchdog: pause length (bars)", Group = "Watchdog", DefaultValue = 100, MinValue = 5)]
        public int WatchPauseBars { get; set; }

        [Parameter("Watchdog: stop bot if total loss (R)", Group = "Watchdog", DefaultValue = 8.0, MinValue = 1, Step = 0.5)]
        public double StopIfTotalLossR { get; set; }

        [Parameter("Bot label", Group = "General", DefaultValue = "Vol75OptimizerBot")]
        public string BotLabel { get; set; }

        private class Par
        {
            public int Fast, Slow, Brk, AtrP, Hold;
            public double Sl, Tp;
            public bool Rev;
            public override string ToString()
            {
                return string.Format("EMA {0}/{1}, brk {2}, ATR {3}, SL {4:F1}x, TP {5:F1}x, hold {6}, reverse={7}",
                    Fast, Slow, Brk, AtrP, Sl, Tp, Hold, Rev);
            }
        }

        private class Cand { public Par P; public double S; }

        private struct Result
        {
            public double TotalR, MaxDd, GrossWin, GrossLoss;
            public int Trades;
            public double Pf { get { return GrossLoss > 0 ? GrossWin / GrossLoss : (GrossWin > 0 ? 99 : 0); } }
        }

        private const int MaxEma = 150;
        private const int MaxAtr = 30;
        private const int Warmup = 150;

        private double[] _o, _h, _l, _c;
        private double[][] _ema = new double[MaxEma + 1][];
        private double[][] _atr = new double[MaxAtr + 1][];
        private int _n;

        private Par _best;
        private int _barsSinceOpt = int.MaxValue;
        private double _dayStartEquity;
        private DateTime _day;

        private readonly Queue<double> _recentR = new Queue<double>();
        private double _cumR;
        private int _pauseLeft;

        protected override void OnStart()
        {
            _day = Server.Time.Date;
            _dayStartEquity = Account.Equity;
            Positions.Closed += OnPositionClosed;
        }

        // ---------------- live watchdog ----------------
        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (p.Label != BotLabel || p.SymbolName != SymbolName) return;

            double risk;
            if (!double.TryParse(p.Comment, NumberStyles.Float, CultureInfo.InvariantCulture, out risk) || risk <= 0)
                return;

            double r = p.NetProfit / risk;
            _cumR += r;
            _recentR.Enqueue(r);
            while (_recentR.Count > WatchWindow) _recentR.Dequeue();

            if (_cumR <= -StopIfTotalLossR)
            {
                Print("Watchdog: total live loss reached {0:F1}R. Stopping the bot.", _cumR);
                Stop();
                return;
            }

            if (_recentR.Count >= Math.Min(10, WatchWindow) && _recentR.Sum() <= -PauseIfRecentLossR)
            {
                Print("Watchdog: last {0} trades lost {1:F1}R. Pausing {2} bars, then re-optimizing.",
                    _recentR.Count, -_recentR.Sum(), WatchPauseBars);
                _pauseLeft = WatchPauseBars;
                _recentR.Clear();
                _best = null;
            }
        }

        protected override void OnBar()
        {
            if (Server.Time.Date != _day)
            {
                _day = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }

            ManageTimeExit();

            if (_pauseLeft > 0)
            {
                _pauseLeft--;
                if (_pauseLeft == 0) _barsSinceOpt = int.MaxValue;
                return;
            }

            if (Bars.Count < Lookback / 2 + Warmup) return;

            BuildSeries();
            if (_n < 800) return;

            _barsSinceOpt++;
            if (_barsSinceOpt >= ReoptEvery)
            {
                Optimize();
                _barsSinceOpt = 0;
            }

            if (_best == null) return;
            if (Account.Equity <= _dayStartEquity * (1 - MaxDailyLossPercent / 100.0)) return;
            if (Positions.FindAll(BotLabel, SymbolName).Length > 0) return;

            int sig = Signal(_best, _n - 1);
            if (sig == 0) return;

            double atr = _atr[_best.AtrP][_n - 1];
            if (atr <= 0) return;
            Open(sig > 0 ? TradeType.Buy : TradeType.Sell, atr, _best);
        }

        // ---------------- data ----------------
        private void BuildSeries()
        {
            _n = Math.Min(Lookback, Bars.Count - 1);
            int start = Bars.Count - 1 - _n; // last closed bar is Bars.Count-2
            _o = new double[_n]; _h = new double[_n]; _l = new double[_n]; _c = new double[_n];
            for (int i = 0; i < _n; i++)
            {
                int b = start + i;
                _o[i] = Bars.OpenPrices[b];
                _h[i] = Bars.HighPrices[b];
                _l[i] = Bars.LowPrices[b];
                _c[i] = Bars.ClosePrices[b];
            }

            for (int p = 2; p <= MaxEma; p++)
            {
                var e = new double[_n];
                double a = 2.0 / (p + 1);
                e[0] = _c[0];
                for (int i = 1; i < _n; i++) e[i] = a * _c[i] + (1 - a) * e[i - 1];
                _ema[p] = e;
            }

            var tr = new double[_n];
            tr[0] = _h[0] - _l[0];
            for (int i = 1; i < _n; i++)
                tr[i] = Math.Max(_h[i] - _l[i], Math.Max(Math.Abs(_h[i] - _c[i - 1]), Math.Abs(_l[i] - _c[i - 1])));

            for (int p = 2; p <= MaxAtr; p++)
            {
                var a = new double[_n];
                double sum = 0;
                for (int i = 0; i < _n; i++)
                {
                    sum += tr[i];
                    if (i >= p) sum -= tr[i - p];
                    a[i] = i >= p - 1 ? sum / p : 0;
                }
                _atr[p] = a;
            }
        }

        // ---------------- strategy + simulator ----------------
        private int Signal(Par p, int i)
        {
            if (i < Warmup) return 0;
            double hh = double.MinValue, ll = double.MaxValue;
            for (int k = i - p.Brk; k < i; k++)
            {
                if (_h[k] > hh) hh = _h[k];
                if (_l[k] < ll) ll = _l[k];
            }
            double f = _ema[p.Fast][i], s = _ema[p.Slow][i];
            int sig = 0;
            if (f > s && _c[i] > hh) sig = 1;
            else if (f < s && _c[i] < ll) sig = -1;
            return p.Rev ? -sig : sig;
        }

        private Result Evaluate(Par p, int from, int to, double cost)
        {
            var r = new Result();
            double eq = 0, peak = 0;
            for (int i = from; i < to - 1; i++)
            {
                int sig = Signal(p, i);
                if (sig == 0) continue;
                double atr = _atr[p.AtrP][i];
                if (atr <= 0) continue;

                double sl = atr * p.Sl, tp = atr * p.Tp, entry = _c[i];
                double pnl = 0;
                int j = i + 1;
                int end = Math.Min(i + p.Hold, to - 1);
                bool closed = false;
                for (; j <= end; j++)
                {
                    if (sig > 0)
                    {
                        if (_l[j] <= entry - sl) { pnl = -sl; closed = true; break; }
                        if (_h[j] >= entry + tp) { pnl = tp; closed = true; break; }
                    }
                    else
                    {
                        if (_h[j] >= entry + sl) { pnl = -sl; closed = true; break; }
                        if (_l[j] <= entry - tp) { pnl = tp; closed = true; break; }
                    }
                }
                if (!closed)
                {
                    j = end;
                    pnl = sig > 0 ? _c[j] - entry : entry - _c[j];
                }

                double R = (pnl - cost) / sl;
                r.Trades++;
                r.TotalR += R;
                if (R > 0) r.GrossWin += R; else r.GrossLoss -= R;
                eq += R;
                if (eq > peak) peak = eq;
                if (peak - eq > r.MaxDd) r.MaxDd = peak - eq;
                i = j; // one position at a time
            }
            return r;
        }

        private static double Score(Result r)
        {
            return r.TotalR / (1.0 + r.MaxDd);
        }

        private static int Clamp(int v, int lo, int hi)
        {
            return Math.Max(lo, Math.Min(hi, v));
        }

        private Par Jitter(Par p, Random rng)
        {
            var q = new Par();
            q.Fast = Clamp(p.Fast + rng.Next(-2, 3), 3, 40);
            q.Slow = Clamp(p.Slow + rng.Next(-8, 9), Math.Max(q.Fast + 5, 20), MaxEma);
            q.Brk = Clamp(p.Brk + rng.Next(-3, 4), 3, 50);
            q.AtrP = Clamp(p.AtrP + rng.Next(-2, 3), 7, MaxAtr);
            q.Hold = Clamp(p.Hold + rng.Next(-4, 5), 3, 60);
            q.Sl = Math.Max(0.3, p.Sl * (0.85 + rng.NextDouble() * 0.3));
            q.Tp = Math.Max(0.15, p.Tp * (0.85 + rng.NextDouble() * 0.3));
            q.Rev = p.Rev;
            return q;
        }

        // Random search on [from, to), then robust selection among the best candidates
        private Par RunSearch(int from, int to, double cost, double seconds, int seed)
        {
            var rng = new Random(seed);
            var top = new List<Cand>();
            var sw = Stopwatch.StartNew();

            for (int k = 0; k < Combinations; k++)
            {
                if ((k & 255) == 0 && sw.Elapsed.TotalSeconds > seconds) break;

                var p = new Par();
                p.Fast = rng.Next(3, 41);
                p.Slow = rng.Next(Math.Max(p.Fast + 5, 20), MaxEma + 1);
                p.Brk = rng.Next(3, 51);
                p.AtrP = rng.Next(7, MaxAtr + 1);
                p.Sl = 0.5 + rng.NextDouble() * 3.5;
                p.Tp = 0.2 + rng.NextDouble() * 3.8;
                p.Hold = rng.Next(3, 61);
                p.Rev = rng.Next(2) == 1;

                var r = Evaluate(p, from, to, cost);
                if (r.Trades < MinTrainTrades || r.TotalR <= 0) continue;
                double s = Score(r);

                if (top.Count < 15 || s > top[top.Count - 1].S)
                {
                    top.Add(new Cand { P = p, S = s });
                    top.Sort((a, b) => b.S.CompareTo(a.S));
                    if (top.Count > 15) top.RemoveAt(top.Count - 1);
                }
            }

            // Robust pick: score = average over the candidate and 8 slightly changed neighbours
            Par best = null;
            double bestRobust = 0;
            foreach (var c in top)
            {
                double sum = c.S;
                for (int j = 0; j < 8; j++)
                    sum += Score(Evaluate(Jitter(c.P, rng), from, to, cost));
                double avg = sum / 9.0;
                if (avg > bestRobust) { bestRobust = avg; best = c.P; }
            }
            return best;
        }

        private void Optimize()
        {
            double spread = Symbol.Ask - Symbol.Bid;
            double commCost = 2.0 * CommissionPer100k / 100000.0 * Symbol.TickSize / Symbol.TickValue;
            double cost = spread + commCost;

            double perRun = (double)MaxSeconds / (Folds + 1);

            // ----- 1. Walk-forward test of the method -----
            int usable = _n - Warmup;
            int testSpan = (int)(usable * 0.6);
            int len = testSpan / Folds;
            int firstTest = _n - Folds * len;

            double totalR = 0, gw = 0, gl = 0;
            int trades = 0, posFolds = 0;
            for (int f = 0; f < Folds; f++)
            {
                int ts = firstTest + f * len;
                int te = ts + len;
                var p = RunSearch(Warmup, ts, cost, perRun, 1000 + f);
                if (p == null) continue; // nothing worth trading in this fold
                var r = Evaluate(p, ts, te, cost);
                trades += r.Trades;
                totalR += r.TotalR;
                gw += r.GrossWin;
                gl += r.GrossLoss;
                if (r.TotalR > 0) posFolds++;
            }
            double pf = gl > 0 ? gw / gl : (gw > 0 ? 99 : 0);
            int needFolds = (int)Math.Ceiling(Folds * 0.6);

            bool pass = trades >= MinTestTrades && totalR > 0 && pf >= MinPf && posFolds >= needFolds;
            Print("Walk-forward: {0} unseen trades, {1:F1}R, PF {2:F2}, profitable folds {3}/{4} -> {5}",
                trades, totalR, pf, posFolds, Folds, pass ? "PASS" : "FAIL");

            if (!pass)
            {
                _best = null;
                Print("The method did not hold up on unseen candles. Staying out of the market.");
                return;
            }

            // ----- 2. Final robust optimization on all candles -----
            _best = RunSearch(Warmup, _n, cost, perRun, 777);
            if (_best == null)
                Print("No robust setting found. Staying out of the market.");
            else
                Print("Using: {0}", _best);
        }

        // ---------------- trading ----------------
        private void Open(TradeType side, double atr, Par p)
        {
            double entry = side == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            double slDist = atr * p.Sl;
            double tpDist = atr * p.Tp;

            double riskMoney = Account.Equity * RiskPercent / 100.0;
            double volume = riskMoney / ((slDist / Symbol.TickSize) * Symbol.TickValue);
            volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("Risk budget too small for minimum volume; skipped.");
                return;
            }
            if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

            // Real money at risk with the rounded volume (used by the watchdog)
            double actualRisk = volume * Symbol.TickValue / Symbol.TickSize * slDist;

            // Take profit must be at least the minimum net profit
            double moneyPerPriceUnit = volume * Symbol.TickValue / Symbol.TickSize;
            double minDist = MinNetProfit / moneyPerPriceUnit;
            if (tpDist < minDist) tpDist = minDist;

            if (slDist > tpDist * MaxSlToTp)
            {
                Print("Skipped: stop ({0:F2}) is more than {1}x the target ({2:F2}).", slDist, MaxSlToTp, tpDist);
                return;
            }

            var res = ExecuteMarketOrder(side, SymbolName, volume, BotLabel, (double?)null, (double?)null,
                actualRisk.ToString("F4", CultureInfo.InvariantCulture));
            if (!res.IsSuccessful) { Print("Order failed: {0}", res.Error); return; }

            double sl = side == TradeType.Buy ? entry - slDist : entry + slDist;
            double tp = side == TradeType.Buy ? entry + tpDist : entry - tpDist;
            var m1 = res.Position.ModifyStopLossPrice(sl);
            var m2 = res.Position.ModifyTakeProfitPrice(tp);
            if (!m1.IsSuccessful || !m2.IsSuccessful)
            {
                Print("Could not set SL/TP, closing position for safety.");
                ClosePosition(res.Position);
            }
        }

        private void ManageTimeExit()
        {
            if (_best == null) return;
            foreach (var pos in Positions.FindAll(BotLabel, SymbolName))
            {
                int barsOpen = Bars.Count(b => b.OpenTime >= pos.EntryTime);
                if (barsOpen > _best.Hold) ClosePosition(pos);
            }
        }
    }
}
