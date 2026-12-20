using System;
using System.Collections.Generic;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchXAUUSD : Robot
    {
        private const string BotLabel = "GOLDFINCH_XAUUSD";
        private const int AtrPeriod = 14;
        private const int Horizon = 5;
        private const int HistoryWindow = 500;
        private const double StopAtr = 1.5;
        private const double MinVote = 0.60;
        private const double SessionDrawdownLimit = 0.04;
        // Optimized continuous scan cycle; no post-trade cooldown.

        [Parameter("Enable trading (demo only)", DefaultValue = true)]
        public bool EnableTrading { get; set; }

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        [Parameter("Orders per signal", DefaultValue = 1, MinValue = 1, MaxValue = 5)]
        public int OrdersPerSignal { get; set; }

        [Parameter("Maximum combinations per scan", DefaultValue = 30400, MinValue = 1000, MaxValue = 30400)]
        public int MaxCombinationsPerScan { get; set; }

        [Parameter("Maximum open positions", DefaultValue = 1, MinValue = 1, MaxValue = 10)]
        public int MaxOpenPositions { get; set; }

        [Parameter("Take profit (ATR)", DefaultValue = 1.0, MinValue = 0.5, MaxValue = 2.0, Step = 0.1)]
        public double TargetAtr { get; set; }

        [Parameter("Gann swing confirmation bars", DefaultValue = 3, MinValue = 2, MaxValue = 10)]
        public int GannPivotStrength { get; set; }

        [Parameter("Gann 1x1 angle: bars per ATR", DefaultValue = 10, MinValue = 2, MaxValue = 50)]
        public int GannBarsPerAtr { get; set; }

        [Parameter("Gann pivot search lookback", DefaultValue = 120, MinValue = 40, MaxValue = 400)]
        public int GannLookback { get; set; }


        private Bars _hourBars;
        private Bars _fiveMinuteBars;
        private int _buyLosses;
        private int _sellLosses;
        private int _buyWins;
        private int _sellWins;
        private double _sessionStartEquity;
        private int _forcedScanIndex = -1;
        private bool _halted;
        private bool _rescanRequested;
        private bool _scanInProgress;
        private int _lastCandlesScanned;
        private int _lastCombinationsTested;
        private int _lastCandidatesAccepted;
        private int _lastCandidatesRejected;
        private int _lastRejectedNoSignal;
        private int _lastRejectedInsufficient;
        private int _lastRejectedPerformance;
        private string _lastSignal = "NONE";
        private DateTime _lastScanCompleted = DateTime.MinValue;
        private DateTime _lastStatusLog = DateTime.MinValue;
        private int _sessionTradesClosed;
        private int _sessionWins;
        private int _sessionLosses;
        private double _sessionRealizedNet;
        private double[] _closePrefix;

        protected override void OnStart()
        {
            if (Account.IsLive)
            {
                Print("BLOCKED: Goldfinch is demo-account only. No orders will be sent.");
                Stop();
                return;
            }

            _sessionStartEquity = Account.Equity;
            _hourBars = MarketData.GetBars(TimeFrame.Hour);
            _fiveMinuteBars = MarketData.GetBars(TimeFrame.Minute5);
            Positions.Closed += OnPositionClosed;
            Timer.Start(TimeSpan.FromMilliseconds(250));

            Print("");
            Print("=======================================");
            Print("          GOLDFINCH INITIALIZED");
            Print("SYMBOL: {0}  |  DEMO ONLY  |  ENABLED: {1}", SymbolName, EnableTrading);
            Print("=======================================");
            Print("Strategy: ATR-normalized Gann 1x1 angle breakout from the latest confirmed swing; H1 and completed M5 trend filters plus M1 momentum confirmation.",
                HistoryWindow, TimeFrame, MaxCombinationsPerScan);
            Print("Execution: {0} order(s) per signal, max {1} open position(s); no post-trade countdown.",
                OrdersPerSignal, MaxOpenPositions);
            Print("Risk: SL={0} ATR, fallback TP={1} ATR; 4% session drawdown protection remains active. No consecutive-loss halt.", StopAtr, TargetAtr);

            if (!EnableTrading)
                Print("SAFE MODE: Enable trading is false. Signals will be scanned but no orders will be placed.");
        }

        protected override void OnTick()
        {
            if (_halted)
                return;

            Position[] open = Positions.FindAll(BotLabel, SymbolName);
            foreach (Position position in open)
            {
                if (position.NetProfit <= 0.0)
                    continue;

                Print("PROFIT EXIT TRIGGER: position={0} net={1:F2}; closing because net profit is above 0.00.",
                    position.Id, position.NetProfit);
                TradeResult close = ClosePosition(position);
                if (close == null || !close.IsSuccessful)
                    Print("PROFIT EXIT FAILED: position={0} error={1}",
                        position.Id, close == null ? "no trade result" : close.Error.ToString());
                else
                {
                    Print("PROFIT EXIT SUCCEEDED: position={0}.", position.Id);
                    _rescanRequested = true;
                }
            }

            // Wait until every Goldfinch position on this symbol is flat before starting the next cycle.
            if (_rescanRequested && Positions.FindAll(BotLabel, SymbolName).Length == 0)
            {
                _rescanRequested = false;
                _forcedScanIndex = Math.Max(0, Bars.Count - 2); // use the newest fully closed candle, not the still-forming bar
                Print("CYCLE RESTART: all Goldfinch positions are flat; immediately rescanning 500 candles through the latest closed candle (index {0}).", _forcedScanIndex);
                OnBarClosed();
            }
        }

        protected override void OnTimer()
        {
            Position[] open = Positions.FindAll(BotLabel, SymbolName);
            if (!_halted && _rescanRequested && open.Length == 0 && !_scanInProgress)
            {
                _rescanRequested = false;
                _forcedScanIndex = Math.Max(0, Bars.Count - 2);
                Print("FAST CYCLE: flat; immediately starting the next scan on the latest completed candle.");
                OnBarClosed();
                open = Positions.FindAll(BotLabel, SymbolName);
            }
            double floatingNet = 0.0;
            foreach (Position position in open)
                floatingNet += position.NetProfit;

            if (_lastStatusLog != DateTime.MinValue && (Server.Time - _lastStatusLog).TotalSeconds < 5.0)
                return;
            _lastStatusLog = Server.Time;

            Print("");
            Print("========== GOLDFINCH STATUS ==========");
            Print("TIME       : {0:HH:mm:ss} UTC     SYMBOL: {1}", Server.Time, SymbolName);
            Print("SCAN       : candles {0}/{1}     combinations {2}/{3}",
                _lastCandlesScanned, HistoryWindow, _lastCombinationsTested, MaxCombinationsPerScan);
            Print("CANDIDATES : accepted {0}     rejected {1}", _lastCandidatesAccepted, _lastCandidatesRejected);
            Print("REJECTIONS : no signal {0} | insufficient {1} | weak/OOS {2}",
                _lastRejectedNoSignal, _lastRejectedInsufficient, _lastRejectedPerformance);
            Print("SIGNAL     : {0}     SCAN: {1}     LAST COMPLETE: {2} UTC",
                _lastSignal, _scanInProgress ? "IN PROGRESS" : "IDLE",
                _lastScanCompleted == DateTime.MinValue ? "not yet" : _lastScanCompleted.ToString("HH:mm:ss"));
            Print("ACCOUNT    : balance {0:F2} | equity {1:F2}", Account.Balance, Account.Equity);
            Print("POSITIONS  : {0} open | floating net {1:F2}", open.Length, floatingNet);
            Print("BOT        : trading {0} | state {1}", EnableTrading, _halted ? "HALTED" : "RUNNING");
            Print("=======================================");
        }

        protected override void OnBarClosed()
        {
            if (_halted || Bars.Count < 550 || _hourBars == null || _hourBars.Count < 55 || _fiveMinuteBars == null || _fiveMinuteBars.Count < 55)
                return;

            if (Account.IsLive)
            {
                Halt("account changed to live");
                return;
            }

            if (Account.Equity <= _sessionStartEquity * (1.0 - SessionDrawdownLimit))
            {
                Halt("4% session drawdown limit reached");
                return;
            }

            _rescanRequested = true; // stay in the scan loop while flat; a live position pauses rescanning
            int index = _forcedScanIndex >= 0 ? _forcedScanIndex : Bars.Count - 1;
            _forcedScanIndex = -1;
            double atr = AtrAt(Bars, index, AtrPeriod);
            double baseAtr = AverageAtr(Bars, index, 100);
            if (atr <= 0 || baseAtr <= 0)
                return;

            double regime = atr / baseAtr;
            if (regime < 0.5 || regime > 3.0)
            {
                Print("FILTER: volatility regime rejected ({0:F2}).", regime);
                return;
            }

            double h1Mean = MeanClose(_hourBars, _hourBars.Count - 2, 50);
            double lastClose = Bars.ClosePrices[index];
            int m5Index = _fiveMinuteBars.Count - 2; // use the last completed M5 candle
            double m5Close = _fiveMinuteBars.ClosePrices[m5Index];
            double m5Fast = MeanClose(_fiveMinuteBars, m5Index, 20);
            double m5Slow = MeanClose(_fiveMinuteBars, m5Index, 50);
            if (h1Mean <= 0 || m5Fast <= 0 || m5Slow <= 0)
                return;

            ScanResult scan = Scan(index);
            if (scan == null)
            {
                Print("SCAN INCOMPLETE: insufficient completed candle history.");
                return;
            }

            Print("SCAN SUMMARY: candles={0} | validated candidates={1} | BUY weight={2:F4} | SELL weight={3:F4} | selected={4}",
                scan.CandlesScanned, scan.ValidatedCandidates, scan.BuyWeight, scan.SellWeight,
                scan.Direction > 0 ? "BUY" : scan.Direction < 0 ? "SELL" : "NONE");

            if (scan.Direction == 0 || scan.VoteShare < MinVote)
            {
                Print("NO TRADE: no validated directional consensus reached the {0:P0} vote threshold.", MinVote);
                return;
            }

            if ((scan.Direction > 0 && lastClose < h1Mean) ||
                (scan.Direction < 0 && lastClose > h1Mean))
            {
                Print("FILTER: H1 trend disagrees with signal.");
                return;
            }

            bool m5Bullish = m5Close > m5Slow && m5Fast > m5Slow;
            bool m5Bearish = m5Close < m5Slow && m5Fast < m5Slow;
            if ((scan.Direction > 0 && !m5Bullish) || (scan.Direction < 0 && !m5Bearish))
            {
                Print("FILTER: completed M5 trend (20/50 average and close) disagrees with signal.");
                return;
            }

            double m1Momentum = lastClose - Bars.ClosePrices[index - 5];
            if ((scan.Direction > 0 && m1Momentum < 0.15 * atr) ||
                (scan.Direction < 0 && m1Momentum > -0.15 * atr))
            {
                Print("FILTER: M1 momentum is too weak or points against the signal.");
                return;
            }

            Print("GANN SIGNAL: {0} | angle-break confidence={1:P0} | distance={2:F3} ATR | ATR={3:F2} | regime={4:F2}",
                scan.Direction > 0 ? "BUY" : "SELL", scan.VoteShare, scan.Score, atr, regime);

            if (!EnableTrading)
                return;

            int openPositions = Positions.FindAll(BotLabel, SymbolName).Length;
            if (openPositions >= MaxOpenPositions)
            {
                Print("RISK BLOCK: open positions {0} reached maximum {1}.", openPositions, MaxOpenPositions);
                return;
            }

            double volume = Symbol.NormalizeVolumeInUnits(
                Symbol.QuantityToVolumeInUnits(VolumeLots), RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("RISK BLOCK: requested volume is below symbol minimum.");
                return;
            }

            double stopPips = (StopAtr * atr) / Symbol.PipSize;
            double takePips = (TargetAtr * atr) / Symbol.PipSize;
            if (stopPips <= 0 || takePips <= 0)
                return;

            // Deliberately execute opposite to the validated signal.
            TradeType type = scan.Direction > 0 ? TradeType.Sell : TradeType.Buy;
            Print("");
            Print("========== ORDER EXECUTION ==========");
            Print("SIGNAL: {0}  |  ORDER: {1}",
                scan.Direction > 0 ? "BUY" : "SELL", type);
            int ordersToPlace = Math.Min(OrdersPerSignal, MaxOpenPositions - openPositions);
            Print("ORDER BATCH: direction={0} | requested={1} | volume/order={2} units | SL={3:F1} pips | TP={4:F1} pips.",
                type, ordersToPlace, volume, stopPips, takePips);

            for (int orderIndex = 1; orderIndex <= ordersToPlace; orderIndex++)
            {
                TradeResult result = ExecuteMarketOrder(type, SymbolName, volume, BotLabel,
                    stopPips, takePips, "Goldfinch 500-candle signal");

                if (result == null || !result.IsSuccessful)
                    Print("ORDER {0}/{1} FAILED: {2}", orderIndex, ordersToPlace,
                        result == null ? "no trade result" : result.Error.ToString());
                else
                    Print("ORDER {0}/{1} OPENED: position={2} | {3} {4} units | SL={5:F1} pips | TP={6:F1} pips.",
                        orderIndex, ordersToPlace, result.Position.Id, type, volume, stopPips, takePips);
            }
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            Position p = args.Position;
            if (p.Label != BotLabel || p.SymbolName != SymbolName)
                return;

            _sessionTradesClosed++;
            _sessionRealizedNet += p.NetProfit;
            string resultLabel = p.NetProfit > 0 ? "PROFIT" : p.NetProfit < 0 ? "LOSS" : "BREAKEVEN";
            if (p.NetProfit > 0)
            {
                _sessionWins++;
                if (p.TradeType == TradeType.Buy) _buyWins++; else _sellWins++;
            }
            else if (p.NetProfit < 0)
            {
                _sessionLosses++;
                if (p.TradeType == TradeType.Buy) _buyLosses++; else _sellLosses++;
            }

            Print("");
            Print("========== TRADE CLOSED: {0} ==========", resultLabel);
            Print("POSITION   : ID {0} | {1} | {2}", p.Id, p.SymbolName, p.TradeType);
            Print("VOLUME     : {0} units", p.VolumeInUnits);
            Print("PRICES     : entry {0} | exit {1}",
                p.EntryPrice,
                p.TradeType == TradeType.Buy
                    ? p.EntryPrice + p.Pips * Symbol.PipSize
                    : p.EntryPrice - p.Pips * Symbol.PipSize);
            Print("RESULT     : {0:F2} pips | gross {1:F2} | net {2:F2}",
                p.Pips, p.GrossProfit, p.NetProfit);
            Print("CLOSE REASON: {0}", args.Reason);
            Print("---------------------------------------");
            Print("SESSION TOTALS");
            Print("TRADES     : {0} closed | {1} wins | {2} losses",
                _sessionTradesClosed, _sessionWins, _sessionLosses);
            Print("NET P/L    : {0:F2}", _sessionRealizedNet);
            Print("BUY STATS  : {0} wins | {1} losses", _buyWins, _buyLosses);
            Print("SELL STATS : {0} wins | {1} losses", _sellWins, _sellLosses);
            Print("=======================================");

            _rescanRequested = true;
            Print("TRADE CLOSED: next scan is queued immediately when all Goldfinch positions are flat; no win/loss cooldown.");
        }

        private void Halt(string reason)
        {
            if (_halted)
                return;
            _halted = true;
            Print("GOLDFINCH HALTED: {0}. Stop the instance and review before restarting.", reason);
            Stop();
        }

        private sealed class Metrics
        {
            public int Count;
            public int Wins;
            public double Expectancy;
            public double WinRate => Count == 0 ? 0 : (double)Wins / Count;
        }

        private sealed class Candidate
        {
            public int Fast;
            public int Slow;
            public int Momentum;
            public bool Reverse;
            public int Direction;
            public double Score;
        }

        private sealed class ScanResult
        {
            public int Direction;
            public double VoteShare;
            public double Score;
            public int CandlesScanned;
            public int ValidatedCandidates;
            public double BuyWeight;
            public double SellWeight;
        }

        private ScanResult Scan(int current)
        {
            _scanInProgress = true;
            _lastCombinationsTested = 1;
            _lastCandidatesAccepted = 0;
            _lastCandidatesRejected = 1;
            _lastRejectedNoSignal = 0;
            _lastRejectedInsufficient = 0;
            _lastRejectedPerformance = 0;
            _lastSignal = "GANN SCANNING";

            int strength = GannPivotStrength;
            int first = Math.Max(110, current - GannLookback);
            int lastPivot = current - strength;
            if (lastPivot - first < strength * 2 + 5 || current < 2)
            {
                _scanInProgress = false;
                _lastSignal = "INSUFFICIENT HISTORY";
                _lastRejectedInsufficient = 1;
                return null;
            }

            int pivotIndex = -1;
            int pivotDirection = 0; // +1 = swing low / rising angle, -1 = swing high / falling angle
            for (int i = lastPivot; i >= first + strength; i--)
            {
                bool swingLow = true;
                bool swingHigh = true;
                double low = Bars.LowPrices[i];
                double high = Bars.HighPrices[i];
                for (int k = 1; k <= strength; k++)
                {
                    if (low > Bars.LowPrices[i - k] || low > Bars.LowPrices[i + k])
                        swingLow = false;
                    if (high < Bars.HighPrices[i - k] || high < Bars.HighPrices[i + k])
                        swingHigh = false;
                    if (!swingLow && !swingHigh)
                        break;
                }

                if (swingLow || swingHigh)
                {
                    pivotIndex = i;
                    // If an outside candle qualifies as both, use the more recent close-side break only once below.
                    pivotDirection = swingLow && swingHigh
                        ? (Bars.ClosePrices[i] >= (Bars.HighPrices[i] + Bars.LowPrices[i]) / 2.0 ? 1 : -1)
                        : swingLow ? 1 : -1;
                    break;
                }
            }

            if (pivotIndex < 0)
            {
                _scanInProgress = false;
                _lastSignal = "NO CONFIRMED GANN PIVOT";
                _lastRejectedNoSignal = 1;
                _lastScanCompleted = Server.Time;
                return new ScanResult { CandlesScanned = current - first + 1 };
            }

            double pivotAtr = AtrAt(Bars, pivotIndex, AtrPeriod);
            if (pivotAtr <= 0)
            {
                _scanInProgress = false;
                _lastSignal = "INVALID PIVOT ATR";
                _lastRejectedInsufficient = 1;
                return null;
            }

            // An ATR-normalized Gann 1x1 approximation: one ATR of price movement
            // for every GannBarsPerAtr completed candles from the confirmed pivot.
            double slopePerBar = pivotAtr / GannBarsPerAtr;
            int elapsed = current - pivotIndex;
            int previousElapsed = elapsed - 1;
            double angleNow = pivotDirection > 0
                ? Bars.LowPrices[pivotIndex] + slopePerBar * elapsed
                : Bars.HighPrices[pivotIndex] - slopePerBar * elapsed;
            double anglePrevious = pivotDirection > 0
                ? Bars.LowPrices[pivotIndex] + slopePerBar * previousElapsed
                : Bars.HighPrices[pivotIndex] - slopePerBar * previousElapsed;

            double closeNow = Bars.ClosePrices[current];
            double closePrevious = Bars.ClosePrices[current - 1];
            bool crossed = pivotDirection > 0
                ? closePrevious <= anglePrevious && closeNow > angleNow
                : closePrevious >= anglePrevious && closeNow < angleNow;

            _scanInProgress = false;
            _lastScanCompleted = Server.Time;
            _lastCandlesScanned = current - first + 1;
            _lastCandidatesAccepted = crossed ? 1 : 0;
            _lastCandidatesRejected = crossed ? 0 : 1;
            _lastRejectedNoSignal = crossed ? 0 : 1;

            ScanResult result = new ScanResult
            {
                CandlesScanned = _lastCandlesScanned,
                ValidatedCandidates = crossed ? 1 : 0,
                Direction = crossed ? pivotDirection : 0,
                VoteShare = crossed ? 1.0 : 0.0,
                Score = Math.Abs(closeNow - angleNow) / pivotAtr,
                BuyWeight = pivotDirection > 0 && crossed ? 1.0 : 0.0,
                SellWeight = pivotDirection < 0 && crossed ? 1.0 : 0.0
            };

            _lastSignal = crossed
                ? (pivotDirection > 0 ? "GANN BUY" : "GANN SELL")
                : (pivotDirection > 0 ? "WAITING ABOVE RISING 1X1" : "WAITING BELOW FALLING 1X1");

            Print("GANN ANGLE: pivot={0} at index={1} | pivot price={2} | ATR={3:F2} | slope={4:F4}/bar | angle={5} | current close={6} | line={7}.",
                pivotDirection > 0 ? "SWING LOW" : "SWING HIGH", pivotIndex,
                pivotDirection > 0 ? Bars.LowPrices[pivotIndex] : Bars.HighPrices[pivotIndex],
                pivotAtr, slopePerBar, pivotDirection > 0 ? "RISING 1X1" : "FALLING 1X1",
                closeNow, angleNow);
            Print("GANN RESULT: {0} | crossed={1} | pivot age={2} candles | confirmed with {3} bars.",
                _lastSignal, crossed, elapsed, strength);
            return result;
        }

        private Metrics Evaluate(int from, int to, int fast, int slow, int momentum, bool reverse)
        {
            Metrics result = new Metrics();
            int end = Math.Min(to, Bars.Count - Horizon - 1);
            for (int i = from; i <= end; i++)
            {
                int direction = SignalAt(i, fast, slow, momentum, reverse);
                if (direction == 0)
                    continue;

                double atr = AtrAt(Bars, i, AtrPeriod);
                if (atr <= 0)
                    continue;

                double entry = Bars.ClosePrices[i];
                double stop = StopAtr * atr;
                double target = TargetAtr * atr;
                double r = 0;
                bool finished = false;

                for (int k = 1; k <= Horizon; k++)
                {
                    int j = i + k;
                    double high = Bars.HighPrices[j];
                    double low = Bars.LowPrices[j];

                    // Conservative tie-break: if SL and TP are both touched in one candle, count SL first.
                    bool stopHit = direction > 0 ? low <= entry - stop : high >= entry + stop;
                    bool targetHit = direction > 0 ? high >= entry + target : low <= entry - target;
                    if (stopHit)
                    {
                        r = -1.0;
                        finished = true;
                        break;
                    }
                    if (targetHit)
                    {
                        r = target / stop;
                        finished = true;
                        break;
                    }
                }

                if (!finished)
                {
                    double exit = Bars.ClosePrices[i + Horizon];
                    r = direction * (exit - entry) / stop;
                    if (r > target / stop) r = target / stop;
                    if (r < -1.0) r = -1.0;
                }

                // A small fixed R-cost penalty approximates spread/commission; live costs vary by broker.
                r -= 0.03;
                result.Count++;
                result.Expectancy += r;
                if (r > 0) result.Wins++;
            }

            if (result.Count > 0)
                result.Expectancy /= result.Count;
            return result;
        }

        private int SignalAt(int index, int fast, int slow, int momentum, bool reverse)
        {
            if (index < slow || index < momentum)
                return 0;

            double fastMean = MeanClose(Bars, index, fast);
            double slowMean = MeanClose(Bars, index, slow);
            double change = Bars.ClosePrices[index] - Bars.ClosePrices[index - momentum];
            int direction = fastMean > slowMean && change > 0 ? 1 :
                            fastMean < slowMean && change < 0 ? -1 : 0;
            return reverse ? -direction : direction;
        }

        private double AtrAt(Bars bars, int index, int period)
        {
            if (index < period)
                return 0;
            double sum = 0;
            for (int i = index - period + 1; i <= index; i++)
            {
                double highLow = bars.HighPrices[i] - bars.LowPrices[i];
                double highPrev = Math.Abs(bars.HighPrices[i] - bars.ClosePrices[i - 1]);
                double lowPrev = Math.Abs(bars.LowPrices[i] - bars.ClosePrices[i - 1]);
                sum += Math.Max(highLow, Math.Max(highPrev, lowPrev));
            }
            return sum / period;
        }

        private double AverageAtr(Bars bars, int index, int lookback)
        {
            if (index < lookback + AtrPeriod)
                return 0;
            double sum = 0;
            for (int i = index - lookback + 1; i <= index; i++)
                sum += AtrAt(bars, i, AtrPeriod);
            return sum / lookback;
        }

        private double MeanClose(Bars bars, int index, int period)
        {
            if (index - period + 1 < 0)
                return 0;
            if (ReferenceEquals(bars, Bars) && _closePrefix != null && _closePrefix.Length == bars.Count + 1)
                return (_closePrefix[index + 1] - _closePrefix[index - period + 1]) / period;
            double sum = 0;
            for (int i = index - period + 1; i <= index; i++)
                sum += bars.ClosePrices[i];
            return sum / period;
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnPositionClosed;
            Print("GOLDFINCH stopped.");
        }
    }
}