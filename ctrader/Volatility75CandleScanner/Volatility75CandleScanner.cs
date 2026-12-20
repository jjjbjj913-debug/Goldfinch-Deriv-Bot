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

        [Parameter("Risk per trade (%)", Group = "Risk", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 2.0, Step = 0.1)]
        public double RiskPercent { get; set; }

        [Parameter("Stop loss (x ATR)", Group = "Risk", DefaultValue = 1.5, MinValue = 0.5, MaxValue = 5.0, Step = 0.1)]
        public double StopLossAtr { get; set; }

        [Parameter("Take profit (R multiple)", Group = "Risk", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 5.0, Step = 0.1)]
        public double RewardRiskRatio { get; set; }

        [Parameter("Enable automatic trading", Group = "Trading", DefaultValue = true)]
        public bool EnableAutoTrading { get; set; }

        private const string BotLabel = "Goldfinch-V75-Auto";
        private AverageTrueRange _atr;
        private Bars _m5Bars;
        private ExponentialMovingAverage _m5Ema;
        private int _lastSignalIndex = -100000;
        private int _buySignals;
        private int _sellSignals;
        private int _tradesOpened;

        protected override void OnStart()
        {
            string symbol = SymbolName.ToUpperInvariant();
            bool isStandardV75 = (symbol.Contains("VOLATILITY 75") || symbol.Contains("VOLATILITY_75"))
                                 && !symbol.Contains("1S")
                                 && !symbol.Contains("BLITZ");
            if (!isStandardV75)
            {
                Print("WRONG SYMBOL: This cBot is for standard Volatility 75 Index only. Current symbol: {0}. Stopping.", SymbolName);
                Stop();
                return;
            }

            if (TimeFrame != TimeFrame.Minute)
            {
                Print("WRONG TIMEFRAME: Attach this cBot to an M1 chart. Current timeframe: {0}. Stopping.", TimeFrame);
                Stop();
                return;
            }

            _atr = Indicators.AverageTrueRange(Bars, AtrPeriod, MovingAverageType.Simple);
            _m5Bars = MarketData.GetBars(TimeFrame.Minute5);
            _m5Ema = Indicators.ExponentialMovingAverage(_m5Bars.ClosePrices, TrendEmaPeriod);

            int first = Math.Max(AtrPeriod + CompressionBars + 2, Bars.Count - ScanLookback);
            int historicalBuys = 0;
            int historicalSells = 0;

            for (int i = first; i < Bars.Count - 1; i++)
            {
                bool buy, sell;
                if (TryGetBreakout(i, out buy, out sell))
                {
                    if (buy) historicalBuys++;
                    if (sell) historicalSells++;
                }
            }

            Print("VOLATILITY 75 AUTO TRADER ACTIVE | Symbol: {0} | Timeframe: {1}", SymbolName, TimeFrame);
            Print("Startup scan: up to {0} candles. Historical candidates: {1} BUY, {2} SELL.", ScanLookback, historicalBuys, historicalSells);
            Print("Trading: {0} | Risk: {1}% balance | SL: {2} ATR | TP: {3}R | One open position maximum.",
                EnableAutoTrading ? "ON" : "OFF", RiskPercent, StopLossAtr, RewardRiskRatio);
            Print("Use a demo account first. Signals are heuristic and are not guaranteed to be profitable.");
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
                Print("BUY SETUP | {0} | Close={1} | ATR={2} | M5 close={3} EMA={4}",
                    Bars.OpenTimes[index], Bars.ClosePrices[index], _atr.Result[index], m5Close, m5Ema);
                if (EnableAutoTrading)
                    PlaceTrade(TradeType.Buy, index);
            }
            else if (isSell && (!UseTrendFilter || m5Close < m5Ema))
            {
                _lastSignalIndex = index;
                _sellSignals++;
                Print("SELL SETUP | {0} | Close={1} | ATR={2} | M5 close={3} EMA={4}",
                    Bars.OpenTimes[index], Bars.ClosePrices[index], _atr.Result[index], m5Close, m5Ema);
                if (EnableAutoTrading)
                    PlaceTrade(TradeType.Sell, index);
            }
        }

        private void PlaceTrade(TradeType tradeType, int signalIndex)
        {
            if (Positions.FindAll(BotLabel, SymbolName).Length > 0)
            {
                Print("TRADE SKIPPED: an existing Goldfinch V75 position is already open.");
                return;
            }

            double atr = _atr.Result[signalIndex];
            double stopDistance = atr * StopLossAtr;
            if (double.IsNaN(stopDistance) || stopDistance <= 0 || Symbol.PipSize <= 0)
            {
                Print("TRADE SKIPPED: invalid ATR or pip size.");
                return;
            }

            double stopLossPips = stopDistance / Symbol.PipSize;
            double takeProfitPips = stopLossPips * RewardRiskRatio;
            double riskAmount = Account.Balance * (RiskPercent / 100.0);
            double volume;

            try
            {
                volume = Symbol.VolumeForFixedRisk(riskAmount, stopLossPips, RoundingMode.Down);
                volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);
            }
            catch (Exception ex)
            {
                Print("TRADE SKIPPED: position-size calculation failed: {0}", ex.Message);
                return;
            }

            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("TRADE SKIPPED: calculated volume {0} is below broker minimum {1}. No minimum-size override was made.",
                    volume, Symbol.VolumeInUnitsMin);
                return;
            }

            if (volume > Symbol.VolumeInUnitsMax)
                volume = Symbol.NormalizeVolumeInUnits(Symbol.VolumeInUnitsMax, RoundingMode.Down);

            Print("ORDER REQUEST | {0} | Volume={1} units | Planned risk={2} ({3}% balance) | SL={4} pips | TP={5} pips",
                tradeType, volume, riskAmount, RiskPercent, stopLossPips, takeProfitPips);

            TradeResult result = ExecuteMarketOrder(tradeType, SymbolName, volume, BotLabel, stopLossPips, takeProfitPips);
            if (result.IsSuccessful)
            {
                _tradesOpened++;
                Print("TRADE OPENED | {0} | Position ID={1} | Entry={2} | Volume={3} | SL={4} pips | TP={5} pips | Trades this run={6}",
                    tradeType, result.Position.Id, result.Position.EntryPrice, result.Position.VolumeInUnits,
                    stopLossPips, takeProfitPips, _tradesOpened);
            }
            else
            {
                Print("ORDER FAILED | {0}", result.Error);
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
            Print("Auto trader stopped. Signals: {0} BUY, {1} SELL. Trades opened: {2}.",
                _buySignals, _sellSignals, _tradesOpened);
        }
    }
}