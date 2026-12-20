using System;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchSMC : Robot
    {
        private const string Label = "GOLDFINCH_SMC";
        private int _bias;
        private int _bosIndex = -1;
        private double _zoneLow;
        private double _zoneHigh;
        private double _structureStop;
        private bool _waitingForRetest;
        private double _sessionStartEquity;
        private bool _halted;
        private int _trades;
        private int _wins;
        private int _losses;

        [Parameter("Enable trading (demo only)", DefaultValue = false)]
        public bool EnableTrading { get; set; }

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        [Parameter("Swing strength", DefaultValue = 3, MinValue = 2, MaxValue = 10)]
        public int SwingStrength { get; set; }

        [Parameter("Setup expiry (bars)", DefaultValue = 30, MinValue = 3, MaxValue = 200)]
        public int SetupExpiryBars { get; set; }

        [Parameter("Stop buffer (pips)", DefaultValue = 2.0, MinValue = 0.0, MaxValue = 100)]
        public double StopBufferPips { get; set; }

        [Parameter("Minimum reward/risk", DefaultValue = 1.5, MinValue = 1.0, MaxValue = 5.0, Step = 0.1)]
        public double MinimumRewardRisk { get; set; }

        [Parameter("Fallback target (R)", DefaultValue = 2.0, MinValue = 1.0, MaxValue = 5.0, Step = 0.1)]
        public double FallbackTargetR { get; set; }

        [Parameter("Maximum spread (pips)", DefaultValue = 5.0, MinValue = 0.1, MaxValue = 100)]
        public double MaximumSpreadPips { get; set; }

        protected override void OnStart()
        {
            if (Account.IsLive)
            {
                Print("BLOCKED: GoldfinchSMC is demo-account only.");
                Stop();
                return;
            }

            _sessionStartEquity = Account.Equity;
            Positions.Closed += OnPositionClosed;
            Print("======================================");
            Print("GOLDFINCH SMC INITIALIZED | {0} | {1}", SymbolName, TimeFrame);
            Print("Logic: confirmed swing points -> BOS -> FVG -> retest -> rejection confirmation.");
            Print("Both BUY and SELL enabled. Demo only. Trading parameter defaults to OFF.");
            Print("Risk: structural stop, liquidity target where available, minimum RR {0:F1}; fallback {1:F1}R.",
                MinimumRewardRisk, FallbackTargetR);
            Print("======================================");
            if (!EnableTrading)
                Print("SIGNAL-ONLY MODE: set Enable trading to true on a DEMO instance to place orders.");
        }

        protected override void OnBarClosed()
        {
            if (_halted || Bars.Count < 100)
                return;

            if (Account.IsLive)
            {
                Halt("live account detected");
                return;
            }

            if (Account.Equity <= _sessionStartEquity * 0.96)
            {
                Halt("4% session drawdown limit reached");
                return;
            }

            if (Positions.FindAll(Label, SymbolName).Length > 0)
                return;

            int i = Bars.Count - 1;
            int pivotIndex = i - SwingStrength;
            double swingHigh = FindLatestSwingHigh(pivotIndex);
            double swingLow = FindLatestSwingLow(pivotIndex);

            DetectBreakOfStructure(i, swingHigh, swingLow);

            if (_bias == 0)
                return;

            if (i - _bosIndex > SetupExpiryBars)
            {
                Print("SETUP EXPIRED: {0} BOS had no valid FVG retest within {1} bars.",
                    _bias > 0 ? "BULLISH" : "BEARISH", SetupExpiryBars);
                ResetSetup();
                return;
            }

            DetectFairValueGap(i);

            if (!_waitingForRetest)
                return;

            double candleLow = Bars.LowPrices[i];
            double candleHigh = Bars.HighPrices[i];
            double candleOpen = Bars.OpenPrices[i];
            double candleClose = Bars.ClosePrices[i];
            bool overlaps = candleLow <= _zoneHigh && candleHigh >= _zoneLow;
            if (!overlaps)
                return;

            bool confirmed = _bias > 0
                ? candleClose > candleOpen && candleClose > Bars.HighPrices[i - 1]
                : candleClose < candleOpen && candleClose < Bars.LowPrices[i - 1];

            if (!confirmed)
            {
                Print("FVG RETEST REJECTED: price touched {0} FVG but candle confirmation failed.",
                    _bias > 0 ? "BULLISH" : "BEARISH");
                return;
            }

            double entry = _bias > 0 ? Symbol.Ask : Symbol.Bid;
            double stop = _bias > 0
                ? _structureStop - StopBufferPips * Symbol.PipSize
                : _structureStop + StopBufferPips * Symbol.PipSize;

            double risk = Math.Abs(entry - stop);
            if (risk < Symbol.PipSize || (_bias > 0 && stop >= entry) || (_bias < 0 && stop <= entry))
            {
                Print("SETUP REJECTED: invalid structural stop.");
                ResetSetup();
                return;
            }

            double liquidityTarget = FindLiquidityTarget(i, entry, _bias);
            double target = liquidityTarget > 0
                ? liquidityTarget
                : (_bias > 0 ? entry + risk * FallbackTargetR : entry - risk * FallbackTargetR);

            double reward = _bias > 0 ? target - entry : entry - target;
            double rr = reward / risk;
            if (reward <= 0 || rr < MinimumRewardRisk)
            {
                Print("SETUP REJECTED: liquidity target gives RR {0:F2}, below required {1:F2}.",
                    rr, MinimumRewardRisk);
                ResetSetup();
                return;
            }

            double spread = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spread > MaximumSpreadPips)
            {
                Print("SETUP REJECTED: spread {0:F1} pips exceeds maximum {1:F1}.",
                    spread, MaximumSpreadPips);
                ResetSetup();
                return;
            }

            double volume = Symbol.NormalizeVolumeInUnits(
                Symbol.QuantityToVolumeInUnits(VolumeLots), RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("SETUP REJECTED: volume is below broker minimum.");
                ResetSetup();
                return;
            }

            double stopPips = risk / Symbol.PipSize;
            double targetPips = reward / Symbol.PipSize;
            Print("CONFIRMED {0} SETUP | BOS bar={1} | FVG={2}..{3} | entry={4} | SL={5} | TP={6} | RR={7:F2}",
                _bias > 0 ? "BUY" : "SELL", _bosIndex, _zoneLow, _zoneHigh, entry, stop, target, rr);

            if (!EnableTrading)
            {
                Print("SIGNAL ONLY: trading disabled; no order sent. Enable only on a demo account.");
                ResetSetup();
                return;
            }

            TradeType type = _bias > 0 ? TradeType.Buy : TradeType.Sell;
            TradeResult result = ExecuteMarketOrder(type, SymbolName, volume, Label,
                stopPips, targetPips, "SMC BOS-FVG retest");

            if (result == null || !result.IsSuccessful)
                Print("ORDER FAILED: {0}", result == null ? "no result" : result.Error.ToString());
            else
            {
                _trades++;
                Print("ORDER OPENED: {0} | position={1} | volume={2} | SL={3:F1} pips | TP={4:F1} pips | RR={5:F2}",
                    type, result.Position.Id, volume, stopPips, targetPips, rr);
            }
            ResetSetup();
        }

        private void DetectBreakOfStructure(int index, double swingHigh, double swingLow)
        {
            if (swingHigh > 0 && Bars.ClosePrices[index] > swingHigh &&
                Bars.ClosePrices[index - 1] <= swingHigh)
            {
                _bias = 1;
                _bosIndex = index;
                _structureStop = swingLow > 0 ? swingLow : Bars.LowPrices[index - 1];
                _waitingForRetest = false;
                Print("BULLISH BOS: close {0} broke confirmed swing high {1}; protected low={2}.",
                    Bars.ClosePrices[index], swingHigh, _structureStop);
            }
            else if (swingLow > 0 && Bars.ClosePrices[index] < swingLow &&
                     Bars.ClosePrices[index - 1] >= swingLow)
            {
                _bias = -1;
                _bosIndex = index;
                _structureStop = swingHigh > 0 ? swingHigh : Bars.HighPrices[index - 1];
                _waitingForRetest = false;
                Print("BEARISH BOS: close {0} broke confirmed swing low {1}; protected high={2}.",
                    Bars.ClosePrices[index], swingLow, _structureStop);
            }
        }

        private void DetectFairValueGap(int i)
        {
            if (_waitingForRetest || i < _bosIndex || i < 2)
                return;

            if (_bias > 0 && Bars.LowPrices[i] > Bars.HighPrices[i - 2])
            {
                _zoneLow = Bars.HighPrices[i - 2];
                _zoneHigh = Bars.LowPrices[i];
                _waitingForRetest = true;
                Print("BULLISH FVG DETECTED: zone {0} to {1}. Waiting for retrace and bullish rejection.",
                    _zoneLow, _zoneHigh);
            }
            else if (_bias < 0 && Bars.HighPrices[i] < Bars.LowPrices[i - 2])
            {
                _zoneLow = Bars.HighPrices[i];
                _zoneHigh = Bars.LowPrices[i - 2];
                _waitingForRetest = true;
                Print("BEARISH FVG DETECTED: zone {0} to {1}. Waiting for retrace and bearish rejection.",
                    _zoneLow, _zoneHigh);
            }
        }

        private double FindLatestSwingHigh(int end)
        {
            for (int i = end; i >= SwingStrength + 2; i--)
                if (IsSwingHigh(i))
                    return Bars.HighPrices[i];
            return 0;
        }

        private double FindLatestSwingLow(int end)
        {
            for (int i = end; i >= SwingStrength + 2; i--)
                if (IsSwingLow(i))
                    return Bars.LowPrices[i];
            return 0;
        }

        private bool IsSwingHigh(int index)
        {
            if (index - SwingStrength < 0 || index + SwingStrength >= Bars.Count)
                return false;
            double value = Bars.HighPrices[index];
            for (int k = 1; k <= SwingStrength; k++)
                if (Bars.HighPrices[index - k] >= value || Bars.HighPrices[index + k] > value)
                    return false;
            return true;
        }

        private bool IsSwingLow(int index)
        {
            if (index - SwingStrength < 0 || index + SwingStrength >= Bars.Count)
                return false;
            double value = Bars.LowPrices[index];
            for (int k = 1; k <= SwingStrength; k++)
                if (Bars.LowPrices[index - k] <= value || Bars.LowPrices[index + k] < value)
                    return false;
            return true;
        }

        private double FindLiquidityTarget(int index, double entry, int direction)
        {
            double target = 0;
            int start = Math.Max(0, index - 150);
            for (int j = start; j < index - SwingStrength; j++)
            {
                if (direction > 0 && IsSwingHigh(j) && Bars.HighPrices[j] > entry &&
                    (target == 0 || Bars.HighPrices[j] < target))
                    target = Bars.HighPrices[j];

                if (direction < 0 && IsSwingLow(j) && Bars.LowPrices[j] < entry &&
                    (target == 0 || Bars.LowPrices[j] > target))
                    target = Bars.LowPrices[j];
            }
            return target;
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            Position p = args.Position;
            if (p.Label != Label || p.SymbolName != SymbolName)
                return;
            if (p.NetProfit > 0) _wins++;
            else if (p.NetProfit < 0) _losses++;
            Print("TRADE CLOSED: {0} | {1} | pips={2:F1} | gross={3:F2} | net={4:F2} | reason={5}",
                p.NetProfit > 0 ? "PROFIT" : p.NetProfit < 0 ? "LOSS" : "BREAKEVEN",
                p.TradeType, p.Pips, p.GrossProfit, p.NetProfit, args.Reason);
            Print("SESSION: trades={0} | wins={1} | losses={2}", _trades, _wins, _losses);
        }

        private void ResetSetup()
        {
            _bias = 0;
            _bosIndex = -1;
            _zoneLow = 0;
            _zoneHigh = 0;
            _structureStop = 0;
            _waitingForRetest = false;
        }

        private void Halt(string reason)
        {
            if (_halted) return;
            _halted = true;
            Print("GOLDFINCH SMC HALTED: {0}", reason);
            Stop();
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnPositionClosed;
            Print("GOLDFINCH SMC STOPPED.");
        }
    }
}
// Build trigger: SMC source committed for dedicated CI compilation.
