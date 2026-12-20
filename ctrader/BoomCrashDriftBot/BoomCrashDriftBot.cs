using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class BoomCrashDriftBot : Robot
    {
        [Parameter("ATR Period", Group = "Setup", DefaultValue = 14, MinValue = 3)]
        public int AtrPeriod { get; set; }

        [Parameter("Compression candles", Group = "Setup", DefaultValue = 4, MinValue = 2, MaxValue = 12)]
        public int CompressionCandles { get; set; }

        [Parameter("Compression max range (x ATR)", Group = "Setup", DefaultValue = 1.8, MinValue = 0.5, Step = 0.1)]
        public double CompressionAtr { get; set; }

        [Parameter("Breakout buffer (x ATR)", Group = "Setup", DefaultValue = 0.05, MinValue = 0, Step = 0.01)]
        public double BreakoutBufferAtr { get; set; }

        [Parameter("Minimum bullish candles", Group = "Setup", DefaultValue = 2, MinValue = 1, MaxValue = 5)]
        public int MinimumBullishCandles { get; set; }

        [Parameter("Stop loss (x ATR)", Group = "Risk", DefaultValue = 1.5, MinValue = 0.5, Step = 0.1)]
        public double SlAtr { get; set; }

        [Parameter("Take profit (x ATR)", Group = "Risk", DefaultValue = 2.0, MinValue = 0.5, Step = 0.1)]
        public double TpAtr { get; set; }

        [Parameter("Risk per trade (% equity)", Group = "Risk", DefaultValue = 0.1, MinValue = 0.01, MaxValue = 1, Step = 0.01)]
        public double RiskPercent { get; set; }

        [Parameter("Max daily loss (% equity)", Group = "Risk", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 5, Step = 0.1)]
        public double MaxDailyLossPercent { get; set; }

        [Parameter("Cooldown candles", Group = "Risk", DefaultValue = 8, MinValue = 0)]
        public int CooldownCandles { get; set; }

        [Parameter("Bot label", Group = "General", DefaultValue = "BoomEarlySetupBuy")]
        public string BotLabel { get; set; }

        private AverageTrueRange _atr;
        private DateTime _day;
        private double _dayStartEquity;
        private int _lastEntryBar = -100000;
        private int _lastSignalBar = -1;

        protected override void OnStart()
        {
            if (!SymbolName.ToUpperInvariant().Contains("BOOM"))
            {
                Print("This early BUY strategy is intended for a Boom symbol. Current symbol: {0}. Stopping.", SymbolName);
                Stop();
                return;
            }

            _atr = Indicators.AverageTrueRange(Bars, AtrPeriod, MovingAverageType.Simple);
            _day = Server.Time.Date;
            _dayStartEquity = Account.Equity;
            Print("Boom early-setup BUY monitor started on {0}. Signals are probabilistic, not spike predictions.", SymbolName);
        }

        protected override void OnTick()
        {
            if (Server.Time.Date != _day)
            {
                _day = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }

            if (Bars.Count < AtrPeriod + CompressionCandles + 5)
                return;

            if (Account.Equity <= _dayStartEquity * (1.0 - MaxDailyLossPercent / 100.0))
                return;

            if (Positions.FindAll(BotLabel, SymbolName).Length > 0)
                return;

            int currentBar = Bars.Count - 1;
            if (currentBar - _lastEntryBar <= CooldownCandles || _lastSignalBar == currentBar)
                return;

            int lastClosed = Bars.Count - 2;
            double atr = _atr.Result[lastClosed];
            if (double.IsNaN(atr) || atr <= 0)
                return;

            int first = lastClosed - CompressionCandles + 1;
            double highest = double.MinValue;
            double lowest = double.MaxValue;
            int bullish = 0;

            for (int i = first; i <= lastClosed; i++)
            {
                highest = Math.Max(highest, Bars.HighPrices[i]);
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
                if (Bars.ClosePrices[i] > Bars.OpenPrices[i])
                    bullish++;
            }

            bool compressed = highest - lowest <= atr * CompressionAtr;
            bool bullishPressure = bullish >= MinimumBullishCandles;
            int recent = lastClosed;
            double candleRange = Math.Max(Bars.HighPrices[recent] - Bars.LowPrices[recent], Symbol.TickSize);
            double lowerWick = Math.Min(Bars.OpenPrices[recent], Bars.ClosePrices[recent]) - Bars.LowPrices[recent];
            bool rejection = lowerWick / candleRange >= 0.25;
            double trigger = Bars.HighPrices[lastClosed] + atr * BreakoutBufferAtr;

            if (!compressed || !bullishPressure || !rejection || Symbol.Ask < trigger)
                return;

            _lastSignalBar = currentBar;
            OpenBuy(atr);
        }

        private void OpenBuy(double atr)
        {
            double stopDistance = atr * SlAtr;
            double targetDistance = atr * TpAtr;
            double stopTicks = stopDistance / Symbol.TickSize;
            if (stopTicks <= 0 || Symbol.TickValue <= 0)
                return;

            double riskMoney = Account.Equity * RiskPercent / 100.0;
            double volume = riskMoney / (stopTicks * Symbol.TickValue);
            volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("Skipped BUY: calculated volume is below the symbol minimum.");
                return;
            }

            volume = Math.Min(volume, Symbol.VolumeInUnitsMax);
            var result = ExecuteMarketOrder(TradeType.Buy, SymbolName, volume, BotLabel);
            if (!result.IsSuccessful || result.Position == null)
            {
                Print("BUY order failed: {0}", result.Error);
                return;
            }

            double entry = result.Position.EntryPrice;
            var sl = result.Position.ModifyStopLossPrice(entry - stopDistance);
            var tp = result.Position.ModifyTakeProfitPrice(entry + targetDistance);
            if (!sl.IsSuccessful || !tp.IsSuccessful)
            {
                Print("Could not apply protection; closing position.");
                ClosePosition(result.Position);
                return;
            }

            _lastEntryBar = Bars.Count - 1;
            Print("Early-setup BUY opened. Compression={0:F2} ATR; bullish candles={1}/{2}. This is not a prediction guarantee.",
                (Bars.HighPrices[Bars.Count - 2] - Bars.LowPrices[Bars.Count - 2]) / atr,
                MinimumBullishCandles, CompressionCandles);
        }
    }
}
