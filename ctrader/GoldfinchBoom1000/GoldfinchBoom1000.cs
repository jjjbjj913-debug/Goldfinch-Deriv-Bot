using System;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchBoom1000 : Robot
    {
        private const string Label = "GOLDFINCH_BOOM1000";
        private const int AtrPeriod = 14;
        private const int RsiPeriod = 14;
        private double _startEquity;
        private int _consecutiveLosses;
        private bool _halted;
        private Bars _contextBars;

        [Parameter("Enable trading (demo only)", DefaultValue = false)]
        public bool EnableTrading { get; set; }

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        [Parameter("Stop loss (ATR)", DefaultValue = 1.5, MinValue = 0.5, MaxValue = 5.0, Step = 0.1)]
        public double StopAtr { get; set; }

        [Parameter("Take profit (ATR)", DefaultValue = 1.5, MinValue = 0.5, MaxValue = 5.0, Step = 0.1)]
        public double TargetAtr { get; set; }

        [Parameter("Maximum session drawdown (%)", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0)]
        public double MaxDrawdownPercent { get; set; }

        [Parameter("Pause after consecutive losses", DefaultValue = 3, MinValue = 1, MaxValue = 10)]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Require RSI confirmation", DefaultValue = true)]
        public bool RequireRsiConfirmation { get; set; }

        [Parameter("Maximum spread (pips)", DefaultValue = 100.0, MinValue = 0.0)]
        public double MaximumSpreadPips { get; set; }

        protected override void OnStart()
        {
            if (Account.IsLive)
            {
                Print("SAFETY BLOCK: Goldfinch Boom 1000 is demo-only. No live orders will be placed.");
                Stop();
                return;
            }

            string symbol = SymbolName.Replace(" ", "").ToLowerInvariant();
            if (!symbol.Contains("boom1000"))
            {
                Print("SYMBOL BLOCK: Attach this cBot only to the Deriv Boom 1000 chart. Current symbol: {0}", SymbolName);
                Stop();
                return;
            }

            _startEquity = Account.Equity;
            _contextBars = MarketData.GetBars(TimeFrame.Minute5);
            Positions.Closed += OnPositionClosed;

            Print("GOLDFINCH SPIKE HUNTER started on {0}. Demo account confirmed.", SymbolName);
            Print("Strategy: M1 exhaustion + reversal candle + break of previous candle; BUY and SELL.");
            Print("Trading enabled: {0}. One position maximum. No martingale or grid.", EnableTrading);
            Print("Risk: SL {0:F1} ATR | TP {1:F1} ATR | session drawdown {2:F1}% | pause after {3} consecutive losses.",
                StopAtr, TargetAtr, MaxDrawdownPercent, MaxConsecutiveLosses);
            if (!EnableTrading)
                Print("SIGNAL-ONLY MODE: Enable trading is false. The bot will log setups without placing orders.");
        }

        protected override void OnBar()
        {
            if (_halted || Bars.Count < 60 || _contextBars == null || _contextBars.Count < 25)
                return;

            if (Account.IsLive)
            {
                Halt("account changed to a live account");
                return;
            }

            if (Account.Equity <= _startEquity * (1.0 - MaxDrawdownPercent / 100.0))
            {
                Halt("maximum session drawdown reached");
                return;
            }

            if (_consecutiveLosses >= MaxConsecutiveLosses)
            {
                Halt("consecutive-loss limit reached");
                return;
            }

            if (Positions.FindAll(Label, SymbolName).Length > 0)
                return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (MaximumSpreadPips > 0 && spreadPips > MaximumSpreadPips)
            {
                Print("FILTER: spread {0:F1} pips exceeds maximum {1:F1}.", spreadPips, MaximumSpreadPips);
                return;
            }

            // OnBar fires when a new candle opens; index is the most recently completed candle.
            int i = Bars.Count - 2;
            double atr = AtrAt(i);
            if (atr <= 0)
                return;

            double open = Bars.OpenPrices[i];
            double close = Bars.ClosePrices[i];
            double high = Bars.HighPrices[i];
            double low = Bars.LowPrices[i];
            double previousOpen = Bars.OpenPrices[i - 1];
            double previousClose = Bars.ClosePrices[i - 1];
            double previousHigh = Bars.HighPrices[i - 1];
            double previousLow = Bars.LowPrices[i - 1];

            double body = Math.Abs(close - open);
            double lowerWick = Math.Min(open, close) - low;
            double upperWick = high - Math.Max(open, close);
            bool bullishEngulfing = close > open && previousClose < previousOpen &&
                                    open <= previousClose && close >= previousOpen;
            bool bearishEngulfing = close < open && previousClose > previousOpen &&
                                    open >= previousClose && close <= previousOpen;
            bool bullishRejection = close > open && lowerWick >= Math.Max(body * 1.5, atr * 0.15);
            bool bearishRejection = close < open && upperWick >= Math.Max(body * 1.5, atr * 0.15);

            // Exhaustion is measured over the preceding three completed candles, not a predicted spike timer.
            bool priorDownMove = Bars.ClosePrices[i - 3] > Bars.ClosePrices[i - 2] &&
                                 Bars.ClosePrices[i - 2] >= Bars.ClosePrices[i - 1];
            bool priorUpMove = Bars.ClosePrices[i - 3] < Bars.ClosePrices[i - 2] &&
                               Bars.ClosePrices[i - 2] <= Bars.ClosePrices[i - 1];

            double rsiNow = RsiAt(i);
            double rsiPrevious = RsiAt(i - 1);
            bool rsiBuy = !RequireRsiConfirmation || (rsiPrevious <= 48.0 && rsiNow > rsiPrevious);
            bool rsiSell = !RequireRsiConfirmation || (rsiPrevious >= 52.0 && rsiNow < rsiPrevious);

            bool buySignal = priorDownMove && (bullishEngulfing || bullishRejection) &&
                             close > previousHigh && rsiBuy;
            bool sellSignal = priorUpMove && (bearishEngulfing || bearishRejection) &&
                              close < previousLow && rsiSell;

            if (!buySignal && !sellSignal)
                return;

            TradeType direction = buySignal ? TradeType.Buy : TradeType.Sell;
            Print("SETUP: {0} | exhaustion={1} | reversal={2} | RSI={3:F1} | ATR={4:F2} | spread={5:F1} pips.",
                direction, buySignal ? "downward" : "upward",
                (buySignal ? bullishEngulfing || bullishRejection : bearishEngulfing || bearishRejection)
                    ? "confirmed" : "not confirmed", rsiNow, atr, spreadPips);

            if (!EnableTrading)
            {
                Print("SIGNAL ONLY: {0} setup detected. Turn on Enable trading (demo only) to place an order.", direction);
                return;
            }

            double volume = Symbol.NormalizeVolumeInUnits(
                Symbol.QuantityToVolumeInUnits(VolumeLots), RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("ORDER BLOCKED: requested volume is below this symbol's minimum.");
                return;
            }

            double stopPips = StopAtr * atr / Symbol.PipSize;
            double targetPips = TargetAtr * atr / Symbol.PipSize;
            if (stopPips <= 0 || targetPips <= 0)
                return;

            TradeResult result = ExecuteMarketOrder(direction, SymbolName, volume, Label,
                stopPips, targetPips, "Spike Hunter confirmed reversal");

            if (result == null || !result.IsSuccessful)
                Print("ORDER FAILED: {0}", result == null ? "No trade result returned." : result.Error.ToString());
            else
                Print("ORDER OPENED: {0} | position {1} | volume {2} | SL {3:F1} pips | TP {4:F1} pips.",
                    direction, result.Position.Id, volume, stopPips, targetPips);
        }

        private double AtrAt(int index)
        {
            if (index < AtrPeriod + 1)
                return 0;
            double total = 0;
            for (int j = index - AtrPeriod + 1; j <= index; j++)
            {
                double range = Bars.HighPrices[j] - Bars.LowPrices[j];
                double highGap = Math.Abs(Bars.HighPrices[j] - Bars.ClosePrices[j - 1]);
                double lowGap = Math.Abs(Bars.LowPrices[j] - Bars.ClosePrices[j - 1]);
                total += Math.Max(range, Math.Max(highGap, lowGap));
            }
            return total / AtrPeriod;
        }

        private double RsiAt(int index)
        {
            if (index < RsiPeriod + 1)
                return 50.0;
            double gains = 0;
            double losses = 0;
            for (int j = index - RsiPeriod + 1; j <= index; j++)
            {
                double change = Bars.ClosePrices[j] - Bars.ClosePrices[j - 1];
                if (change > 0) gains += change;
                else losses -= change;
            }
            if (losses <= 0)
                return 100.0;
            double rs = (gains / RsiPeriod) / (losses / RsiPeriod);
            return 100.0 - (100.0 / (1.0 + rs));
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            Position position = args.Position;
            if (position.Label != Label || position.SymbolName != SymbolName)
                return;

            if (position.NetProfit < 0)
                _consecutiveLosses++;
            else if (position.NetProfit > 0)
                _consecutiveLosses = 0;

            Print("TRADE CLOSED: {0} | {1} | net {2:F2} | consecutive losses {3}/{4}.",
                position.TradeType, position.NetProfit < 0 ? "LOSS" : position.NetProfit > 0 ? "PROFIT" : "BREAKEVEN",
                position.NetProfit, _consecutiveLosses, MaxConsecutiveLosses);
            if (_consecutiveLosses >= MaxConsecutiveLosses)
                Halt("consecutive-loss limit reached");
        }

        private void Halt(string reason)
        {
            if (_halted)
                return;
            _halted = true;
            Print("GOLDFINCH SPIKE HUNTER HALTED: {0}. Review the journal before restarting.", reason);
            Stop();
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnPositionClosed;
            Print("Goldfinch Spike Hunter stopped.");
        }
    }
}