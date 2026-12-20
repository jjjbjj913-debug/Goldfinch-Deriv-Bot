using System;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchSMC : Robot
    {
        private const string Label = "GOLDFINCH_SMC";
        private int _lastProcessedBar = -1;
        private double _sessionStartEquity;
        private bool _halted;

        [Parameter("Enable trading (demo only)", DefaultValue = false)]
        public bool EnableTrading { get; set; }

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        [Parameter("Swing strength", DefaultValue = 3, MinValue = 2, MaxValue = 10)]
        public int SwingStrength { get; set; }

        [Parameter("Structure lookback", DefaultValue = 80, MinValue = 20, MaxValue = 300)]
        public int StructureLookback { get; set; }

        [Parameter("FVG maximum age (bars)", DefaultValue = 20, MinValue = 3, MaxValue = 100)]
        public int FvgMaxAge { get; set; }

        [Parameter("FVG minimum size (pips)", DefaultValue = 1.0, MinValue = 0.1, Step = 0.1)]
        public double MinFvgPips { get; set; }

        [Parameter("Risk/reward minimum", DefaultValue = 1.5, MinValue = 0.5, MaxValue = 5.0, Step = 0.1)]
        public double MinRiskReward { get; set; }

        [Parameter("Session drawdown limit (%)", DefaultValue = 4.0, MinValue = 1.0, MaxValue = 20.0)]
        public double DrawdownLimitPercent { get; set; }

        protected override void OnStart()
        {
            if (Account.IsLive)
            {
                Print("BLOCKED: Goldfinch SMC is demo-account only.");
                Stop();
                return;
            }

            _sessionStartEquity = Account.Equity;
            Print("GOLDFINCH SMC started | {0} | {1} | Demo only | Trading enabled: {2}",
                SymbolName, TimeFrame, EnableTrading);
            Print("Both BUY and SELL enabled. Waiting for BOS -> FVG -> retest -> rejection confirmation.");
            Print("The visible reel does not define every rule; this is a transparent rule-based approximation.");
            Timer.Start(1);
        }

        protected override void OnBar()
        {
            if (_halted || Bars.Count < StructureLookback + SwingStrength * 2 + 10)
                return;

            int signalBar = Bars.Count - 2; // last fully closed candle
            if (signalBar <= _lastProcessedBar)
                return;
            _lastProcessedBar = signalBar;

            if (_sessionStartEquity > 0 &&
                Account.Equity <= _sessionStartEquity * (1.0 - DrawdownLimitPercent / 100.0))
            {
                _halted = true;
                Print("RISK HALT: session drawdown limit reached. No further entries.");
                return;
            }

            if (Positions.FindAll(Label, SymbolName).Length > 0)
            {
                Print("REJECTED: existing Goldfinch SMC position is open.");
                return;
            }

            if (TryFindSetup(TradeType.Buy, signalBar, out double buyEntry, out double buyStop, out double buyTarget, out string buyReason))
            {
                Print("BUY SETUP ACCEPTED: {0}", buyReason);
                PlaceTrade(TradeType.Buy, buyEntry, buyStop, buyTarget);
                return;
            }

            if (TryFindSetup(TradeType.Sell, signalBar, out double sellEntry, out double sellStop, out double sellTarget, out string sellReason))
            {
                Print("SELL SETUP ACCEPTED: {0}", sellReason);
                PlaceTrade(TradeType.Sell, sellEntry, sellStop, sellTarget);
                return;
            }

            Print("SCAN {0}: rejected - no complete BOS/FVG/retest/confirmation setup.", Bars.OpenTimes[signalBar]);
        }

        private bool TryFindSetup(TradeType direction, int bar, out double entry, out double stop, out double target, out string reason)
        {
            entry = stop = target = 0;
            reason = "";
            int start = Math.Max(SwingStrength + 2, bar - StructureLookback);
            int swingIndex = -1;
            double brokenLevel = direction == TradeType.Buy ? double.MinValue : double.MaxValue;

            // Find the most recent confirmed swing level that the BOS candle closed through.
            for (int i = bar - SwingStrength - 1; i >= start + SwingStrength; i--)
            {
                if (direction == TradeType.Buy && IsSwingHigh(i) && Bars.ClosePrices[bar] > Bars.HighPrices[i])
                {
                    swingIndex = i;
                    brokenLevel = Bars.HighPrices[i];
                    break;
                }
                if (direction == TradeType.Sell && IsSwingLow(i) && Bars.ClosePrices[bar] < Bars.LowPrices[i])
                {
                    swingIndex = i;
                    brokenLevel = Bars.LowPrices[i];
                    break;
                }
            }
            if (swingIndex < 0)
                return false;

            // Locate a three-candle fair value gap created on or after the structure break.
            int gapIndex = -1;
            double gapLow = 0, gapHigh = 0;
            int oldest = Math.Max(swingIndex + 1, bar - FvgMaxAge);
            for (int i = bar - 1; i >= oldest; i--)
            {
                if (direction == TradeType.Buy)
                {
                    double low = Bars.LowPrices[i];
                    double high = Bars.HighPrices[i - 2];
                    if (low > high && (low - high) / Symbol.PipSize >= MinFvgPips)
                    {
                        gapIndex = i;
                        gapLow = high;
                        gapHigh = low;
                        break;
                    }
                }
                else
                {
                    double low = Bars.LowPrices[i - 2];
                    double high = Bars.HighPrices[i];
                    if (low > high && (low - high) / Symbol.PipSize >= MinFvgPips)
                    {
                        gapIndex = i;
                        gapLow = high;
                        gapHigh = low;
                        break;
                    }
                }
            }
            if (gapIndex < 0 || gapIndex >= bar)
                return false;

            // Price must return into the FVG and close with directional rejection.
            double candleOpen = Bars.OpenPrices[bar];
            double candleClose = Bars.ClosePrices[bar];
            double candleLow = Bars.LowPrices[bar];
            double candleHigh = Bars.HighPrices[bar];
            bool touched = candleLow <= gapHigh && candleHigh >= gapLow;
            bool confirmed = direction == TradeType.Buy
                ? candleClose > candleOpen && candleClose > (gapLow + gapHigh) / 2.0
                : candleClose < candleOpen && candleClose < (gapLow + gapHigh) / 2.0;
            if (!touched || !confirmed)
                return false;

            entry = candleClose;
            int liquidityIndex = -1;
            double swingStop = direction == TradeType.Buy ? double.MaxValue : double.MinValue;
            double liquidity = direction == TradeType.Buy ? double.MinValue : double.MaxValue;

            for (int i = bar - 1; i >= start + SwingStrength; i--)
            {
                if (direction == TradeType.Buy)
                {
                    if (IsSwingLow(i) && Bars.LowPrices[i] < swingStop)
                    {
                        swingStop = Bars.LowPrices[i];
                    }
                    if (IsSwingHigh(i) && Bars.HighPrices[i] > entry && Bars.HighPrices[i] > liquidity)
                    {
                        liquidity = Bars.HighPrices[i];
                        liquidityIndex = i;
                    }
                }
                else
                {
                    if (IsSwingHigh(i) && Bars.HighPrices[i] > swingStop)
                    {
                        swingStop = Bars.HighPrices[i];
                    }
                    if (IsSwingLow(i) && Bars.LowPrices[i] < entry && Bars.LowPrices[i] < liquidity)
                    {
                        liquidity = Bars.LowPrices[i];
                        liquidityIndex = i;
                    }
                }
            }

            if (direction == TradeType.Buy)
            {
                if (swingStop == double.MaxValue || liquidityIndex < 0) return false;
                stop = swingStop - Symbol.PipSize * 2;
                target = liquidity;
                if (stop >= entry || target <= entry) return false;
            }
            else
            {
                if (swingStop == double.MinValue || liquidityIndex < 0) return false;
                stop = swingStop + Symbol.PipSize * 2;
                target = liquidity;
                if (stop <= entry || target >= entry) return false;
            }

            double risk = Math.Abs(entry - stop);
            double reward = Math.Abs(target - entry);
            if (risk <= 0 || reward / risk < MinRiskReward)
                return false;

            reason = string.Format("BOS level {0}, FVG [{1}, {2}], retest and rejection; target is prior liquidity.",
                brokenLevel, gapLow, gapHigh);
            return true;
        }

        private bool IsSwingHigh(int index)
        {
            if (index - SwingStrength < 0 || index + SwingStrength >= Bars.Count) return false;
            double value = Bars.HighPrices[index];
            for (int n = 1; n <= SwingStrength; n++)
                if (Bars.HighPrices[index - n] >= value || Bars.HighPrices[index + n] > value) return false;
            return true;
        }

        private bool IsSwingLow(int index)
        {
            if (index - SwingStrength < 0 || index + SwingStrength >= Bars.Count) return false;
            double value = Bars.LowPrices[index];
            for (int n = 1; n <= SwingStrength; n++)
                if (Bars.LowPrices[index - n] <= value || Bars.LowPrices[index + n] < value) return false;
            return true;
        }

        private void PlaceTrade(TradeType direction, double entry, double stop, double target)
        {
            if (!EnableTrading)
            {
                Print("SIGNAL ONLY: {0} entry={1}, SL={2}, TP={3}. EnableTrading=false; no order sent.",
                    direction, entry, stop, target);
                return;
            }

            double stopPips = Math.Abs(entry - stop) / Symbol.PipSize;
            double targetPips = Math.Abs(target - entry) / Symbol.PipSize;
            double volume = Symbol.QuantityToVolumeInUnits(VolumeLots);
            volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("ORDER REJECTED: normalized volume is below broker minimum.");
                return;
            }

            TradeResult result = ExecuteMarketOrder(direction, SymbolName, volume, Label, stopPips, targetPips);
            if (result.IsSuccessful)
                Print("ORDER OPENED: {0} {1} units | SL {2:F1} pips | TP {3:F1} pips | liquidity target {4}",
                    direction, volume, stopPips, targetPips, target);
            else
                Print("ORDER FAILED: {0}", result.Error);
        }
    }
}
