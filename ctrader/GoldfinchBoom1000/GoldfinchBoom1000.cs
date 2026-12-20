using System;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchBoom1000 : Robot
    {
        private const string Label = "GOLDFINCH_BOOM1000";
        private Bars _m5;
        private double _startEquity;
        private bool _halted;
        private int _lastSignalBar = -1;
        private int _wins, _losses, _closed;
        private double _net;

        [Parameter("Enable automatic trading (demo only)", DefaultValue = true)]
        public bool EnableTrading { get; set; }

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        [Parameter("ATR period", DefaultValue = 14, MinValue = 5, MaxValue = 50)]
        public int AtrPeriod { get; set; }

        [Parameter("Stop loss (ATR)", DefaultValue = 1.5, MinValue = 0.5, MaxValue = 5.0, Step = 0.1)]
        public double StopAtr { get; set; }

        [Parameter("Take profit (ATR)", DefaultValue = 1.5, MinValue = 0.5, MaxValue = 8.0, Step = 0.1)]
        public double TargetAtr { get; set; }

        [Parameter("Pre-spike lookback candles", DefaultValue = 5, MinValue = 3, MaxValue = 12)]
        public int PreSpikeLookback { get; set; }

        [Parameter("Compression threshold (ATR)", DefaultValue = 0.85, MinValue = 0.3, MaxValue = 1.5, Step = 0.05)]
        public double CompressionAtr { get; set; }

        [Parameter("Bullish pressure candles", DefaultValue = 3, MinValue = 2, MaxValue = 5)]
        public int PressureCandles { get; set; }

        [Parameter("Minimum pressure rise (ATR)", DefaultValue = 0.20, MinValue = 0.05, MaxValue = 1.0, Step = 0.05)]
        public double PressureRiseAtr { get; set; }

        [Parameter("Maximum signal candle range (ATR)", DefaultValue = 1.25, MinValue = 0.5, MaxValue = 2.5, Step = 0.05)]
        public double MaxSignalRangeAtr { get; set; }

        [Parameter("M5 EMA period", DefaultValue = 20, MinValue = 5, MaxValue = 100)]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Session drawdown limit (%)", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Step = 0.5)]
        public double DrawdownLimitPercent { get; set; }

        protected override void OnStart()
        {
            if (Account.IsLive)
            {
                Print("SAFETY BLOCK: Goldfinch Boom 1000 is demo-only. No orders will be sent.");
                Stop();
                return;
            }

            _startEquity = Account.Equity;
            _m5 = MarketData.GetBars(TimeFrame.Minute5);
            Positions.Closed += OnPositionClosed;

            Print("GOLDFINCH BOOM 1000 | PRE-SPIKE SETUP MODE | {0} | {1}", SymbolName, TimeFrame);
            Print("BUY setup: tight recent ranges + sustained bullish pressure + no oversized breakout candle.");
            Print("This is an early-warning heuristic, not a prediction or guarantee that a spike is imminent.");
            Print("Risk: SL {0} ATR | TP {1} ATR | session drawdown {2}%.", StopAtr, TargetAtr, DrawdownLimitPercent);
        }

        protected override void OnBar()
        {
            if (_halted || Bars.Count < Math.Max(60, AtrPeriod + PreSpikeLookback + 10) || _m5 == null || _m5.Count < TrendEmaPeriod + 5)
                return;

            int i = Bars.Count - 2;
            if (i <= _lastSignalBar)
                return;
            _lastSignalBar = i;

            if (_startEquity > 0 && Account.Equity <= _startEquity * (1.0 - DrawdownLimitPercent / 100.0))
            {
                _halted = true;
                Print("RISK HALT: session drawdown limit of {0}% reached.", DrawdownLimitPercent);
                return;
            }

            if (Positions.FindAll(Label, SymbolName).Length > 0)
            {
                Print("SCAN {0}: skipped; one Goldfinch position is already open.", Bars.OpenTimes[i]);
                return;
            }

            double atr = Atr(Bars, i, AtrPeriod);
            if (atr <= 0)
                return;

            // Measure the candles before the signal candle. Low average range can indicate compression.
            double rangeSum = 0;
            for (int n = i - PreSpikeLookback; n < i; n++)
                rangeSum += Bars.HighPrices[n] - Bars.LowPrices[n];
            double averageRange = rangeSum / PreSpikeLookback;
            bool compressed = averageRange <= CompressionAtr * atr;

            // Count bullish closes and measure the net upward pressure across recent completed candles.
            int bullishCloses = 0;
            for (int n = i - PressureCandles + 1; n <= i; n++)
                if (Bars.ClosePrices[n] > Bars.ClosePrices[n - 1])
                    bullishCloses++;

            double pressureRise = Bars.ClosePrices[i] - Bars.ClosePrices[i - PressureCandles];
            bool pressure = bullishCloses >= PressureCandles - 1 && pressureRise >= PressureRiseAtr * atr;

            double signalRange = Bars.HighPrices[i] - Bars.LowPrices[i];
            double body = Math.Abs(Bars.ClosePrices[i] - Bars.OpenPrices[i]);
            double lowerWick = Math.Min(Bars.OpenPrices[i], Bars.ClosePrices[i]) - Bars.LowPrices[i];
            bool earlyCandle = signalRange > 0 && signalRange <= MaxSignalRangeAtr * atr;
            bool bullishClose = Bars.ClosePrices[i] > Bars.OpenPrices[i];
            bool rejection = lowerWick >= Math.Max(body * 0.35, Symbol.TickSize * 2);

            int m5Index = _m5.Count - 2;
            double m5Close = _m5.ClosePrices[m5Index];
            double m5Ema = Ema(_m5, m5Index, TrendEmaPeriod);
            if (m5Ema <= 0)
                return;

            // M5 is a soft context filter: it no longer requires price to be above the EMA,
            // which previously delayed counter-drift Boom spike entries.
            bool notDeeplyExtended = m5Close >= m5Ema - 0.75 * atr;
            bool buy = compressed && pressure && earlyCandle && bullishClose && rejection && notDeeplyExtended;

            Print("PRE-SPIKE SCAN {0} | compression={1} avgRange/ATR={2:F2} | bullishCloses={3}/{4} | rise={5:F2} ATR | rejection={6} | M5 context={7}.",
                Bars.OpenTimes[i], compressed, averageRange / atr, bullishCloses, PressureCandles, pressureRise / atr, rejection, notDeeplyExtended);

            if (!buy)
                return;

            double stopPips = StopAtr * atr / Symbol.PipSize;
            double targetPips = TargetAtr * atr / Symbol.PipSize;

            Print("EARLY BUY SETUP: {0} | time={1} | setup detected before a large expansion candle; spike timing is not guaranteed.",
                SymbolName, Bars.OpenTimes[i]);

            if (!EnableTrading)
            {
                Print("SIGNAL ONLY: trading disabled. Proposed SL={0:F1} pips, TP={1:F1} pips.", stopPips, targetPips);
                return;
            }

            double volume = Symbol.NormalizeVolumeInUnits(Symbol.QuantityToVolumeInUnits(VolumeLots), RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("ORDER BLOCKED: volume is below the symbol minimum.");
                return;
            }

            TradeResult result = ExecuteMarketOrder(TradeType.Buy, SymbolName, volume, Label, stopPips, targetPips,
                "Goldfinch Boom 1000 early spike setup");
            if (result == null || !result.IsSuccessful)
                Print("ORDER FAILED: {0}", result == null ? "No trade result" : result.Error.ToString());
            else
                Print("EARLY BUY OPENED | position={0} | volume={1} | SL={2:F1} pips | TP={3:F1} pips.",
                    result.Position.Id, volume, stopPips, targetPips);
        }

        private double Atr(Bars bars, int index, int period)
        {
            if (index < period + 1) return 0;
            double sum = 0;
            for (int n = index - period + 1; n <= index; n++)
            {
                double tr = Math.Max(bars.HighPrices[n] - bars.LowPrices[n],
                    Math.Max(Math.Abs(bars.HighPrices[n] - bars.ClosePrices[n - 1]),
                             Math.Abs(bars.LowPrices[n] - bars.ClosePrices[n - 1])));
                sum += tr;
            }
            return sum / period;
        }

        private double Ema(Bars bars, int index, int period)
        {
            if (index < period) return 0;
            double alpha = 2.0 / (period + 1.0);
            double value = bars.ClosePrices[index - period + 1];
            for (int n = index - period + 2; n <= index; n++)
                value = alpha * bars.ClosePrices[n] + (1.0 - alpha) * value;
            return value;
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            Position p = args.Position;
            if (p.Label != Label || p.SymbolName != SymbolName) return;
            _closed++;
            _net += p.NetProfit;
            if (p.NetProfit > 0) _wins++; else if (p.NetProfit < 0) _losses++;
            Print("TRADE CLOSED | {0} | {1} | net={2:F2} | pips={3:F1} | reason={4}",
                p.TradeType, p.Id, p.NetProfit, p.Pips, args.Reason);
            Print("SESSION JOURNAL | closed={0} wins={1} losses={2} net={3:F2}.", _closed, _wins, _losses, _net);
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnPositionClosed;
            Print("GOLDFINCH BOOM 1000 STOPPED | closed={0} wins={1} losses={2} net={3:F2}.",
                _closed, _wins, _losses, _net);
        }
    }
}