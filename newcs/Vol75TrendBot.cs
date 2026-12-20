using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    /// <summary>
    /// Trend-breakout bot for Volatility 75 (and other Volatility indices). Attach to ONE chart (e.g. Volatility 75 Index, M5).
    /// Entry : EMA fast > EMA slow and the last closed bar breaks the highest high of N bars (buy), mirror for sell.
    /// Exit  : ATR stop loss, ATR take profit, ATR trailing stop once in profit.
    /// Risk  : % equity per trade, one position at a time, daily loss limit, consecutive-loss pause, spread filter.
    /// </summary>
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class Vol75TrendBot : Robot
    {
        [Parameter("EMA Fast", Group = "Strategy", DefaultValue = 20, MinValue = 2)]
        public int EmaFastPeriod { get; set; }

        [Parameter("EMA Slow", Group = "Strategy", DefaultValue = 50, MinValue = 3)]
        public int EmaSlowPeriod { get; set; }

        [Parameter("Breakout lookback (bars)", Group = "Strategy", DefaultValue = 20, MinValue = 3)]
        public int BreakoutBars { get; set; }

        [Parameter("ATR Period", Group = "Strategy", DefaultValue = 14, MinValue = 2)]
        public int AtrPeriod { get; set; }

        [Parameter("Stop loss (x ATR)", Group = "Strategy", DefaultValue = 2.0, MinValue = 0.5, Step = 0.1)]
        public double SlAtr { get; set; }

        [Parameter("Take profit (x ATR)", Group = "Strategy", DefaultValue = 4.0, MinValue = 0.5, Step = 0.1)]
        public double TpAtr { get; set; }

        [Parameter("Trail start (x ATR profit)", Group = "Strategy", DefaultValue = 1.5, MinValue = 0.5, Step = 0.1)]
        public double TrailStartAtr { get; set; }

        [Parameter("Trail distance (x ATR)", Group = "Strategy", DefaultValue = 1.5, MinValue = 0.5, Step = 0.1)]
        public double TrailDistAtr { get; set; }

        [Parameter("Max spread (% of ATR)", Group = "Filters", DefaultValue = 15, MinValue = 1)]
        public double MaxSpreadPctAtr { get; set; }

        [Parameter("Risk per trade (% equity)", Group = "Risk", DefaultValue = 0.5, MinValue = 0.01, MaxValue = 3, Step = 0.05)]
        public double RiskPercent { get; set; }

        [Parameter("Max daily loss (% equity)", Group = "Risk", DefaultValue = 3, MinValue = 0.1)]
        public double MaxDailyLossPercent { get; set; }

        [Parameter("Pause after consecutive losses", Group = "Risk", DefaultValue = 4, MinValue = 1)]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Pause length (bars)", Group = "Risk", DefaultValue = 30, MinValue = 1)]
        public int PauseBars { get; set; }

        [Parameter("Bot label", Group = "General", DefaultValue = "Vol75TrendBot")]
        public string BotLabel { get; set; }

        private ExponentialMovingAverage _emaFast, _emaSlow;
        private AverageTrueRange _atr;
        private double _dayStartEquity;
        private DateTime _day;
        private int _consecLosses;
        private int _pauseLeft;

        protected override void OnStart()
        {
            _emaFast = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaFastPeriod);
            _emaSlow = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaSlowPeriod);
            _atr = Indicators.AverageTrueRange(Bars, AtrPeriod, MovingAverageType.Simple);
            _day = Server.Time.Date;
            _dayStartEquity = Account.Equity;
            Positions.Closed += OnPositionClosed;
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (p.Label != BotLabel || p.SymbolName != SymbolName) return;

            if (p.NetProfit < 0)
            {
                _consecLosses++;
                if (_consecLosses >= MaxConsecutiveLosses)
                {
                    _pauseLeft = PauseBars;
                    _consecLosses = 0;
                    Print("{0} losses in a row, pausing for {1} bars.", MaxConsecutiveLosses, PauseBars);
                }
            }
            else
            {
                _consecLosses = 0;
            }
        }

        protected override void OnBar()
        {
            if (Server.Time.Date != _day)
            {
                _day = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }

            int last = Bars.Count - 2; // last closed bar
            if (last < Math.Max(EmaSlowPeriod, BreakoutBars) + 2) return;

            double atr = _atr.Result[last];
            if (double.IsNaN(atr) || atr <= 0) return;

            Trail(atr);

            if (_pauseLeft > 0) { _pauseLeft--; return; }
            if (Account.Equity <= _dayStartEquity * (1 - MaxDailyLossPercent / 100.0)) return;
            if (Positions.FindAll(BotLabel, SymbolName).Length > 0) return;

            double spread = Symbol.Ask - Symbol.Bid;
            if (spread > atr * MaxSpreadPctAtr / 100.0) return;

            double close = Bars.ClosePrices[last];
            double fast = _emaFast.Result[last];
            double slow = _emaSlow.Result[last];

            double hh = double.MinValue, ll = double.MaxValue;
            for (int i = last - BreakoutBars; i < last; i++)
            {
                hh = Math.Max(hh, Bars.HighPrices[i]);
                ll = Math.Min(ll, Bars.LowPrices[i]);
            }

            if (fast > slow && close > hh)
                Open(TradeType.Buy, atr);
            else if (fast < slow && close < ll)
                Open(TradeType.Sell, atr);
        }

        private void Open(TradeType side, double atr)
        {
            double entry = side == TradeType.Buy ? Symbol.Ask : Symbol.Bid;
            double slDist = atr * SlAtr;
            double tpDist = atr * TpAtr;

            double slTicks = slDist / Symbol.TickSize;
            double riskMoney = Account.Equity * RiskPercent / 100.0;
            double volume = riskMoney / (slTicks * Symbol.TickValue);
            volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);

            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("Risk budget too small for minimum volume; skipped.");
                return;
            }
            if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

            var res = ExecuteMarketOrder(side, SymbolName, volume, BotLabel);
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

        private void Trail(double atr)
        {
            foreach (var p in Positions.FindAll(BotLabel, SymbolName))
            {
                if (p.TradeType == TradeType.Buy)
                {
                    double price = Symbol.Bid;
                    if (price - p.EntryPrice < atr * TrailStartAtr) continue;
                    double newSl = price - atr * TrailDistAtr;
                    if (p.StopLoss == null || newSl > p.StopLoss.Value)
                        p.ModifyStopLossPrice(newSl);
                }
                else
                {
                    double price = Symbol.Ask;
                    if (p.EntryPrice - price < atr * TrailStartAtr) continue;
                    double newSl = price + atr * TrailDistAtr;
                    if (p.StopLoss == null || newSl < p.StopLoss.Value)
                        p.ModifyStopLossPrice(newSl);
                }
            }
        }
    }
}
