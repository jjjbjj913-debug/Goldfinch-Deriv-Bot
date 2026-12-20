using System;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class Volatility75CandleScanner : Robot
    {
        [Parameter("Scan lookback candles", Group = "Scanner", DefaultValue = 500, MinValue = 100, MaxValue = 2000)]
        public int ScanLookback { get; set; }

        [Parameter("Compression candles", Group = "Signal", DefaultValue = 4, MinValue = 2, MaxValue = 10)]
        public int CompressionBars { get; set; }

        [Parameter("Compression max range (x ATR)", Group = "Signal", DefaultValue = 1.8, MinValue = 0.5, Step = 0.1)]
        public double CompressionAtr { get; set; }

        [Parameter("Breakout buffer (x ATR)", Group = "Signal", DefaultValue = 0.05, MinValue = 0, Step = 0.01)]
        public double BreakoutBufferAtr { get; set; }

        [Parameter("Minimum breakout body (%)", Group = "Signal", DefaultValue = 60, MinValue = 30, MaxValue = 95)]
        public double MinimumBodyPercent { get; set; }

        [Parameter("ATR period", Group = "Indicators", DefaultValue = 14, MinValue = 2)]
        public int AtrPeriod { get; set; }

        [Parameter("M5 EMA period", Group = "Indicators", DefaultValue = 50, MinValue = 5)]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Use M5 trend filter", Group = "Indicators", DefaultValue = true)]
        public bool UseTrendFilter { get; set; }

        [Parameter("Signal cooldown bars", Group = "Signal", DefaultValue = 3, MinValue = 0, MaxValue = 50)]
        public int CooldownBars { get; set; }

        private AverageTrueRange _atr;
        private Bars _m5Bars;
        private ExponentialMovingAverage _m5Ema;
        private int _lastSignalIndex = -100000;
        private int _buySignals;
        private int _sellSignals;

        protected override void OnStart()
        {
            string symbol = SymbolName.ToUpperInvariant();
            if (!symbol.Contains("VOLATILITY 75") && !symbol.Contains("VOLATILITY_75"))
            {
                Print("WRONG SYMBOL: attach this scanner to Volatility 75 Index. Current symbol: {0}. Stopping.", SymbolName);
                Stop();
                return;
            }

            _atr = Indicators.AverageTrueRange(Bars, AtrPeriod, MovingAverageType.Simple);
            _m5Bars = MarketData.GetBars(TimeFrame.Minute5);
            _m5Ema = Indicators.ExponentialMovingAverage(_m5Bars.ClosePrices, TrendEmaPeriod);

            int first = Math.Max(AtrPeriod + CompressionBars + 2, Bars.Count - ScanLookback);
            int scanned = 0;
            int historicalBuys = 0;
            int historicalSells = 0;

            for (int i = first; i < Bars.Count - 1; i++)
            {
                bool buy, sell;
                if (TryGetBreakout(i, out buy, out sell))
                {
                    scanned++;
                    if (buy) historicalBuys++;
                    if (sell) historicalSells++;
                }
            }

            Print("VOLATILITY 75 CANDLE SCANNER ACTIVE | Symbol: {0} | Chart timeframe: {1}", SymbolName, TimeFrame);
            Print("Startup scan: examined up to {0} recent candles. Historical pattern candidates: {1} BUY, {2} SELL.", ScanLookback, historicalBuys, historicalSells);
            Print("SIGNAL-ONLY MODE: no orders will be placed. Use an M1 chart for the intended entry timing.");
            Print("Live rules: {0}-bar compression <= {1} ATR, breakout body >= {2}%, M5 EMA({3}) trend filter: {4}.",
                CompressionBars, CompressionAtr, MinimumBodyPercent, TrendEmaPeriod, UseTrendFilter);
        }

        protected override void OnBar()
        {
            if (Bars.Count < AtrPeriod + CompressionBars + 5 || _m5Bars.Count < TrendEmaPeriod + 3)
                return;

            int index = Bars.Count - 2; // last fully closed M1 candle
            if (index - _lastSignalIndex <= CooldownBars)
                return;

            bool isBuy, isSell;
            if (!TryGetBreakout(index, out isBuy, out isSell))
                return;

            double m5Close = _m5Bars.ClosePrices.Last(1);
            double m5Ema = _m5Ema.Result.Last(1);

            if (isBuy && (!UseTrendFilter || m5Close > m5Ema))
            {
                _lastSignalIndex = index;
                _buySignals++;
                Print("BUY SETUP | {0} | Close={1} | ATR={2} | M5 close={3} EMA={4} | Buy signals this run={5}",
                    Bars.OpenTimes[index], Bars.ClosePrices[index], _atr.Result[index], m5Close, m5Ema, _buySignals);
            }
            else if (isSell && (!UseTrendFilter || m5Close < m5Ema))
            {
                _lastSignalIndex = index;
                _sellSignals++;
                Print("SELL SETUP | {0} | Close={1} | ATR={2} | M5 close={3} EMA={4} | Sell signals this run={5}",
                    Bars.OpenTimes[index], Bars.ClosePrices[index], _atr.Result[index], m5Close, m5Ema, _sellSignals);
            }
        }

        private bool TryGetBreakout(int index, out bool buy, out bool sell)
        {
            buy = false;
            sell = false;

            if (index < AtrPeriod + CompressionBars + 1 || index >= Bars.Count)
                return false;

            double atr = _atr.Result[index - 1];
            if (double.IsNaN(atr) || atr <= 0)
                return false;

            int first = index - CompressionBars;
            double highest = double.MinValue;
            double lowest = double.MaxValue;

            for (int i = first; i < index; i++)
            {
                highest = Math.Max(highest, Bars.HighPrices[i]);
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
            }

            if (highest - lowest > atr * CompressionAtr)
                return false;

            double range = Bars.HighPrices[index] - Bars.LowPrices[index];
            if (range <= 0)
                return false;

            double bodyPercent = Math.Abs(Bars.ClosePrices[index] - Bars.OpenPrices[index]) / range * 100.0;
            if (bodyPercent < MinimumBodyPercent)
                return false;

            double buffer = atr * BreakoutBufferAtr;
            buy = Bars.ClosePrices[index] > Bars.OpenPrices[index] &&
                  Bars.ClosePrices[index] > highest + buffer;
            sell = Bars.ClosePrices[index] < Bars.OpenPrices[index] &&
                   Bars.ClosePrices[index] < lowest - buffer;

            return buy || sell;
        }

        protected override void OnStop()
        {
            Print("Scanner stopped. Live signals this run: {0} BUY, {1} SELL.", _buySignals, _sellSignals);
        }
    }
}