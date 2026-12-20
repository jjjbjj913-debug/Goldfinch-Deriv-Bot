using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    /// <summary>
    /// Boom / Crash drift scalper for cTrader (Deriv synthetic indices). Attach to ONE chart (e.g. BOOM_100 M1).
    /// Boom indices drift DOWN between random upward spikes  -> bot SELLS the drift.
    /// Crash indices drift UP   between random downward spikes -> bot BUYS the drift.
    /// Direction is detected from the symbol name (BOOM / CRASH) or can be forced.
    /// Spikes are random, so every trade has a hard stop beyond typical spike size, a cap on open trades,
    /// a cooldown after any spike, and a daily loss limit. This does NOT remove spike risk.
    /// </summary>
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class BoomCrashDriftBot : Robot
    {
        public enum DirectionMode { Auto, SellOnly, BuyOnly }

        [Parameter("Direction", Group = "Strategy", DefaultValue = DirectionMode.Auto)]
        public DirectionMode Direction { get; set; }

        [Parameter("ATR Period", Group = "Strategy", DefaultValue = 14, MinValue = 2)]
        public int AtrPeriod { get; set; }

        [Parameter("Spike candle size (x ATR)", Group = "Strategy", DefaultValue = 4.0, MinValue = 1.5, Step = 0.5)]
        public double SpikeAtrMultiple { get; set; }

        [Parameter("Cooldown after spike (bars)", Group = "Strategy", DefaultValue = 5, MinValue = 0)]
        public int CooldownBars { get; set; }

        [Parameter("Take profit (x ATR)", Group = "Strategy", DefaultValue = 1.0, MinValue = 0.1, Step = 0.1)]
        public double TpAtrMultiple { get; set; }

        [Parameter("Stop loss (x ATR)", Group = "Strategy", DefaultValue = 8.0, MinValue = 1, Step = 0.5)]
        public double SlAtrMultiple { get; set; }

        [Parameter("Max bars in trade", Group = "Strategy", DefaultValue = 30, MinValue = 1)]
        public int MaxBarsInTrade { get; set; }

        [Parameter("Risk per trade (% equity)", Group = "Risk", DefaultValue = 0.25, MinValue = 0.01, MaxValue = 3, Step = 0.05)]
        public double RiskPercent { get; set; }

        [Parameter("Max open trades", Group = "Risk", DefaultValue = 2, MinValue = 1, MaxValue = 10)]
        public int MaxOpenTrades { get; set; }

        [Parameter("Max daily loss (% equity)", Group = "Risk", DefaultValue = 2, MinValue = 0.1)]
        public double MaxDailyLossPercent { get; set; }

        [Parameter("Bot label", Group = "General", DefaultValue = "BoomCrashDriftBot")]
        public string BotLabel { get; set; }

        private AverageTrueRange _atr;
        private int _cooldown;
        private double _dayStartEquity;
        private DateTime _day;
        private TradeType _side;

        protected override void OnStart()
        {
            string name = SymbolName.ToUpperInvariant();
            if (Direction == DirectionMode.SellOnly) _side = TradeType.Sell;
            else if (Direction == DirectionMode.BuyOnly) _side = TradeType.Buy;
            else if (name.Contains("BOOM")) _side = TradeType.Sell;
            else if (name.Contains("CRASH")) _side = TradeType.Buy;
            else
            {
                Print("Symbol {0} is not Boom/Crash. Set Direction manually or use a Boom/Crash chart. Stopping.", SymbolName);
                Stop();
                return;
            }

            _atr = Indicators.AverageTrueRange(Bars, AtrPeriod, MovingAverageType.Simple);
            _day = Server.Time.Date;
            _dayStartEquity = Account.Equity;
            Print("Trading {0} on {1}", _side, SymbolName);
        }

        protected override void OnBar()
        {
            if (Server.Time.Date != _day)
            {
                _day = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }

            ManageTimeExit();

            if (Bars.Count < AtrPeriod + 5) return;
            int last = Bars.Count - 2;
            double atr = _atr.Result[last - 1];
            if (double.IsNaN(atr) || atr <= 0) return;

            double range = Bars.HighPrices[last] - Bars.LowPrices[last];
            if (range >= atr * SpikeAtrMultiple)
            {
                _cooldown = CooldownBars;
                return;
            }
            if (_cooldown > 0) { _cooldown--; return; }

            if (Account.Equity <= _dayStartEquity * (1 - MaxDailyLossPercent / 100.0)) return;
            if (Positions.FindAll(BotLabel, SymbolName).Length >= MaxOpenTrades) return;

            bool withDrift = _side == TradeType.Sell
                ? Bars.ClosePrices[last] < Bars.OpenPrices[last]
                : Bars.ClosePrices[last] > Bars.OpenPrices[last];
            if (!withDrift) return;

            Open(atr);
        }

        private void Open(double atr)
        {
            double entry = _side == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            double slDist = atr * SlAtrMultiple;
            double tpDist = atr * TpAtrMultiple;

            double slTicks = slDist / Symbol.TickSize;
            double riskMoney = Account.Equity * RiskPercent / 100.0;
            double volume = riskMoney / (slTicks * Symbol.TickValue);
            volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);

            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("Risk budget too small for min volume on {0}; skipped.", SymbolName);
                return;
            }
            if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

            var res = ExecuteMarketOrder(_side, SymbolName, volume, BotLabel);
            if (!res.IsSuccessful) { Print("Order failed: {0}", res.Error); return; }

            double sl = _side == TradeType.Buy ? entry - slDist : entry + slDist;
            double tp = _side == TradeType.Buy ? entry + tpDist : entry - tpDist;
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
            foreach (var p in Positions.FindAll(BotLabel, SymbolName))
            {
                int barsOpen = Bars.Count(b => b.OpenTime >= p.EntryTime);
                if (barsOpen > MaxBarsInTrade) ClosePosition(p);
            }
        }
    }
}
