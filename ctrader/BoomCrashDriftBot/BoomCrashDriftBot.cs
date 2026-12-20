using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    /// <summary>
    /// Boom / Crash drift scalper with an optional early Boom BUY setup.
    /// Boom indices generally drift down between upward spikes; Crash indices generally drift up between downward spikes.
    /// The early Boom BUY mode looks for compression, bullish candles, lower-wick rejection, then a break above the latest closed candle.
    /// Synthetic spikes are random and cannot be reliably predicted.
    /// </summary>
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class BoomCrashDriftBot : Robot
    {
        public enum DirectionMode { Auto, SellOnly, BuyOnly }
        public enum BoomEntryMode { EarlyBuySetup, Drift }

        [Parameter("Direction", Group = "Strategy", DefaultValue = DirectionMode.Auto)]
        public DirectionMode Direction { get; set; }

        [Parameter("Boom entry mode", Group = "Strategy", DefaultValue = BoomEntryMode.EarlyBuySetup)]
        public BoomEntryMode BoomMode { get; set; }

        [Parameter("Compression bars", Group = "Early Boom BUY", DefaultValue = 4, MinValue = 2, MaxValue = 10)]
        public int CompressionBars { get; set; }

        [Parameter("Compression max range (x ATR)", Group = "Early Boom BUY", DefaultValue = 1.8, MinValue = 0.5, Step = 0.1)]
        public double CompressionAtrMultiple { get; set; }

        [Parameter("Minimum bullish candles", Group = "Early Boom BUY", DefaultValue = 2, MinValue = 1, MaxValue = 10)]
        public int MinimumBullishCandles { get; set; }

        [Parameter("Minimum lower wick (% range)", Group = "Early Boom BUY", DefaultValue = 25, MinValue = 0, MaxValue = 90)]
        public double MinLowerWickPercent { get; set; }

        [Parameter("Breakout buffer (x ATR)", Group = "Early Boom BUY", DefaultValue = 0.05, MinValue = 0, Step = 0.01)]
        public double BreakoutBufferAtr { get; set; }

        [Parameter("Show spike detection arrows", Group = "Spike Detection", DefaultValue = true)]
        public bool ShowSpikeDetectionArrows { get; set; }

        [Parameter("Early warning threshold (x ATR)", Group = "Spike Detection", DefaultValue = 0.8, MinValue = 0.2, MaxValue = 3, Step = 0.1)]
        public double EarlyWarningAtrMultiple { get; set; }

        [Parameter("Early warning bullish body (% range)", Group = "Spike Detection", DefaultValue = 60, MinValue = 30, MaxValue = 95)]
        public double EarlyWarningBodyPercent { get; set; }

        [Parameter("Show BUY entry markers", Group = "Chart Display", DefaultValue = true)]
        public bool ShowBuyEntryMarkers { get; set; }

        [Parameter("Show SL / TP lines", Group = "Chart Display", DefaultValue = true)]
        public bool ShowStopTargetLines { get; set; }

        [Parameter("Show spike watch zone", Group = "Chart Display", DefaultValue = true)]
        public bool ShowSpikeWatchZone { get; set; }

        [Parameter("Watch zone lookback bars", Group = "Chart Display", DefaultValue = 8, MinValue = 3, MaxValue = 30)]
        public int WatchZoneLookbackBars { get; set; }

        [Parameter("ATR Period", Group = "Strategy", DefaultValue = 14, MinValue = 2)]
        public int AtrPeriod { get; set; }

        [Parameter("Spike candle size (x ATR)", Group = "Strategy", DefaultValue = 4.0, MinValue = 1.5, Step = 0.5)]
        public double SpikeAtrMultiple { get; set; }

        [Parameter("Cooldown after spike (bars)", Group = "Strategy", DefaultValue = 5, MinValue = 0)]
        public int CooldownBars { get; set; }

        [Parameter("Take profit (x ATR)", Group = "Strategy", DefaultValue = 1.0, MinValue = 0.1, Step = 0.1)]
        public double TpAtrMultiple { get; set; }

        [Parameter("SELL break-even trigger buffer (x ATR)", Group = "Trade Management", DefaultValue = 0.05, MinValue = 0, Step = 0.01)]
        public double SellBreakEvenBufferAtr { get; set; }

        [Parameter("SELL cycle profit target (account currency)", Group = "Trade Management", DefaultValue = 1.0, MinValue = 0.01, Step = 0.1)]
        public double SellCycleProfitTarget { get; set; }

        [Parameter("Stop loss (x ATR)", Group = "Strategy", DefaultValue = 8.0, MinValue = 1, Step = 0.5)]
        public double SlAtrMultiple { get; set; }

        [Parameter("Max bars in trade", Group = "Strategy", DefaultValue = 30, MinValue = 1)]
        public int MaxBarsInTrade { get; set; }

        [Parameter("Risk per trade (% equity)", Group = "Risk", DefaultValue = 0.25, MinValue = 0.01, MaxValue = 3, Step = 0.05)]
        public double RiskPercent { get; set; }

        [Parameter("Max open trades per cycle", Group = "Risk", DefaultValue = 15, MinValue = 1, MaxValue = 15)]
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
        private bool _earlyBoomBuy;
        private DateTime _lastEarlyEntryBar = DateTime.MinValue;
        private bool _sellCycleMode;
        private bool _sellCycleActive;
        private bool _sellCyclePaused;
        private double _sellCycleStartEquity;
        private DateTime _lastPreSpikeWarningBar = DateTime.MinValue;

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

            _earlyBoomBuy = name.Contains("BOOM") &&
                Direction != DirectionMode.SellOnly &&
                BoomMode == BoomEntryMode.EarlyBuySetup;

            if (_earlyBoomBuy) _side = TradeType.Buy;

            // On Boom, SELL-only mode runs one sell cycle after each detected upward spike.
            _sellCycleMode = name.Contains("BOOM") && _side == TradeType.Sell && !_earlyBoomBuy;
            _sellCycleActive = false;
            _sellCyclePaused = _sellCycleMode;

            _atr = Indicators.AverageTrueRange(Bars, AtrPeriod, MovingAverageType.Simple);
            _day = Server.Time.Date;
            _dayStartEquity = Account.Equity;
            Print("Trading {0} on {1}. Boom mode: {2}", _side, SymbolName, BoomMode);

            // Persistent diagnostic independent of candle conditions or trade entries.
            Chart.DrawStaticText("BOOMCRASHDRIFTBOT_STATUS",
                "BOOMCRASHDRIFTBOT ACTIVE\\n" + SymbolName + " | " + TimeFrame +
                "\\nMode: " + (_earlyBoomBuy ? "EARLY BOOM BUY" : BoomMode.ToString()) +
                "\\nChart visuals: ENABLED",
                VerticalAlignment.Top, HorizontalAlignment.Left, Color.Lime);

            // Seed visible chart diagnostics immediately when the bot starts.
            if (Bars.Count >= AtrPeriod + 5 && ShowSpikeWatchZone &&
                name.Contains("BOOM"))
                DrawSpikeWatchZone(Bars.Count - 2);
        }

        protected override void OnTick()
        {
            if (_sellCycleMode && _sellCycleActive && !_sellCyclePaused)
            {
                double cycleProfit = Account.Equity - _sellCycleStartEquity;
                if (cycleProfit >= SellCycleProfitTarget)
                {
                    bool allClosed = true;
                    foreach (var position in Positions.FindAll(BotLabel, SymbolName))
                    {
                        var close = ClosePosition(position);
                        if (!close.IsSuccessful)
                        {
                            allClosed = false;
                            Print("SELL cycle target reached, but closing a position failed: {0}", close.Error);
                        }
                    }

                    if (allClosed && Positions.FindAll(BotLabel, SymbolName).Length == 0)
                    {
                        _sellCycleActive = false;
                        _sellCyclePaused = true;
                        Print("SELL cycle target reached: {0} {1}. All bot SELL positions closed; waiting for the next upward spike.",
                            cycleProfit, Account.Asset.Name);
                    }
                    return;
                }
            }

            ManageSellBreakEven();
            if (SymbolName.ToUpperInvariant().Contains("BOOM")) CheckEarlySpikeWarning();
            if (ShowStopTargetLines) DrawOpenPositionLevels();
            if (!_earlyBoomBuy) return;

            if (Server.Time.Date != _day)
            {
                _day = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }

            if (Bars.Count < AtrPeriod + CompressionBars + 3) return;
            if (Account.Equity <= _dayStartEquity * (1 - MaxDailyLossPercent / 100.0)) return;
            if (Positions.FindAll(BotLabel, SymbolName).Length >= MaxOpenTrades) return;
            if (_cooldown > 0) return;

            int last = Bars.Count - 2;
            DateTime signalBarTime = Bars.OpenTimes[last];
            if (_lastEarlyEntryBar == signalBarTime) return;

            double atr = _atr.Result[last - 1];
            if (double.IsNaN(atr) || atr <= 0) return;

            double lastRange = Bars.HighPrices[last] - Bars.LowPrices[last];
            if (lastRange >= atr * SpikeAtrMultiple)
            {
                _cooldown = CooldownBars;
                return;
            }

            if (!HasEarlyBoomBuySetup(last, atr)) return;

            _lastEarlyEntryBar = signalBarTime;
            Open(atr);
        }

        private bool HasEarlyBoomBuySetup(int last, double atr)
        {
            int first = last - CompressionBars + 1;
            if (first < 1) return false;

            double highest = double.MinValue;
            double lowest = double.MaxValue;
            int bullish = 0;

            for (int i = first; i <= last; i++)
            {
                highest = Math.Max(highest, Bars.HighPrices[i]);
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
                if (Bars.ClosePrices[i] > Bars.OpenPrices[i]) bullish++;
            }

            if ((highest - lowest) > atr * CompressionAtrMultiple) return false;
            if (bullish < MinimumBullishCandles) return false;

            double candleRange = Bars.HighPrices[last] - Bars.LowPrices[last];
            if (candleRange <= 0) return false;

            double lowerWick = Math.Min(Bars.OpenPrices[last], Bars.ClosePrices[last]) - Bars.LowPrices[last];
            double lowerWickPercent = lowerWick / candleRange * 100.0;
            if (lowerWickPercent < MinLowerWickPercent) return false;

            double breakout = Bars.HighPrices[last] + atr * BreakoutBufferAtr;
            return Symbol.Ask > breakout;
        }

        protected override void OnBar()
        {
            if (Server.Time.Date != _day)
            {
                _day = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }

            ManageTimeExit();
            if (_earlyBoomBuy && _cooldown > 0) _cooldown--;

            // Draw chart diagnostics in BOTH entry modes, before any strategy-specific early return.
            if (Bars.Count >= AtrPeriod + 5)
            {
                int visualBar = Bars.Count - 2;
                if (ShowSpikeWatchZone && SymbolName.ToUpperInvariant().Contains("BOOM"))
                    DrawSpikeWatchZone(visualBar);

                double visualAtr = _atr.Result[visualBar - 1];
                if (!double.IsNaN(visualAtr) && visualAtr > 0 && ShowSpikeDetectionArrows)
                {
                    double visualRange = Bars.HighPrices[visualBar] - Bars.LowPrices[visualBar];
                    bool confirmedVisualSpike = visualRange >= visualAtr * SpikeAtrMultiple &&
                        Bars.ClosePrices[visualBar] > Bars.OpenPrices[visualBar];
                    if (confirmedVisualSpike)
                    {
                        Chart.DrawIcon("CONFIRMED_SPIKE_" + Bars.OpenTimes[visualBar].Ticks,
                            ChartIconType.DownArrow, Bars.OpenTimes[visualBar],
                            Bars.HighPrices[visualBar] + Symbol.PipSize * 3, Color.Red);
                        Chart.DrawText("SPIKE_CONFIRMED_" + Bars.OpenTimes[visualBar].Ticks,
                            "SPIKE CONFIRMED", Bars.OpenTimes[visualBar],
                            Bars.HighPrices[visualBar] + Symbol.PipSize * 8, Color.Red);
                    }
                }
            }

            // Early Boom BUY entries are evaluated in OnTick; do not also run drift entries.
            if (_earlyBoomBuy) return;

            if (Bars.Count < AtrPeriod + 5) return;
            int last = Bars.Count - 2;
            double atr = _atr.Result[last - 1];
            if (double.IsNaN(atr) || atr <= 0) return;

            double range = Bars.HighPrices[last] - Bars.LowPrices[last];
            bool spikeCandle = range >= atr * SpikeAtrMultiple;

            if (_sellCycleMode && spikeCandle && Bars.ClosePrices[last] > Bars.OpenPrices[last])
            {
                // A confirmed upward Boom spike is the reversal signal:
                // close every SELL opened by this bot, then open one BUY.
                _cooldown = CooldownBars;
                var botPositions = Positions.FindAll(BotLabel, SymbolName);
                bool allSellsClosed = true;

                foreach (var position in botPositions)
                {
                    if (position.TradeType != TradeType.Sell) continue;
                    var closeResult = ClosePosition(position);
                    if (!closeResult.IsSuccessful)
                    {
                        allSellsClosed = false;
                        Print("Spike reversal: failed to close SELL position {0}: {1}",
                            position.Id, closeResult.Error);
                    }
                }

                bool sellsRemain = Positions.FindAll(BotLabel, SymbolName)
                    .Any(p => p.TradeType == TradeType.Sell);

                if (!allSellsClosed || sellsRemain)
                {
                    Print("Spike detected, but BUY skipped because one or more SELL positions remain open.");
                    return;
                }

                _sellCycleActive = false;
                _sellCyclePaused = true;

                if (Account.Equity <= _dayStartEquity * (1 - MaxDailyLossPercent / 100.0))
                {
                    Print("Spike detected and SELL positions closed, but BUY skipped because the daily loss limit was reached.");
                    return;
                }

                TradeType previousSide = _side;
                _side = TradeType.Buy;
                bool buyOpened = Open(atr);
                _side = previousSide;

                if (buyOpened)
                    Print("Confirmed upward Boom spike: all bot SELL positions closed and one BUY opened.");
                else
                    Print("Confirmed upward Boom spike: SELL positions closed, but BUY order failed.");
                return;
            }

            if (spikeCandle)
            {
                _cooldown = CooldownBars;
                return;
            }

            if (_sellCycleMode && (!_sellCycleActive || _sellCyclePaused)) return;
            if (_cooldown > 0) { _cooldown--; return; }

            if (Account.Equity <= _dayStartEquity * (1 - MaxDailyLossPercent / 100.0)) return;
            if (Positions.FindAll(BotLabel, SymbolName).Length >= MaxOpenTrades) return;

            bool withDrift = _side == TradeType.Sell
                ? Bars.ClosePrices[last] < Bars.OpenPrices[last]
                : Bars.ClosePrices[last] > Bars.OpenPrices[last];
            if (!withDrift) return;

            if (_sellCycleMode)
                OpenSellBatch(atr);
            else
                Open(atr);
        }

        // Visual-only warning: detects an expanding bullish candle before the full ATR spike threshold.
        // It does NOT open trades. The SELL cycle still arms only after a closed, confirmed upward spike.
        private void CheckEarlySpikeWarning()
        {
            if (!ShowSpikeDetectionArrows || Bars.Count < AtrPeriod + 3) return;

            int current = Bars.Count - 1;
            int lastClosed = current - 1;
            double atr = _atr.Result[lastClosed];
            if (double.IsNaN(atr) || atr <= 0) return;

            DateTime barTime = Bars.OpenTimes[current];
            if (_lastPreSpikeWarningBar == barTime) return;

            double range = Bars.HighPrices[current] - Bars.LowPrices[current];
            if (range < atr * EarlyWarningAtrMultiple || range <= 0) return;

            double body = Symbol.Bid - Bars.OpenPrices[current];
            if (body <= 0 || body / range * 100.0 < EarlyWarningBodyPercent) return;

            // Keep the warning on the chart only; wait for OnBar's confirmed spike logic before trading.
            _lastPreSpikeWarningBar = barTime;
            Chart.DrawIcon("PRE_SPIKE_" + barTime.Ticks, ChartIconType.UpArrow,
                barTime, Bars.LowPrices[current] - Symbol.PipSize * 3, Color.DodgerBlue);
            Chart.DrawText("PRE_SPIKE_TEXT_" + barTime.Ticks, "EARLY SPIKE WARNING",
                barTime, Bars.LowPrices[current] - Symbol.PipSize * 10, Color.DodgerBlue);
            Print("Early upward spike warning on {0}. Visual warning only; waiting for candle-close confirmation.", barTime);
        }

        private void OpenSellBatch(double atr)
        {
            // Submit orders back-to-back on the same signal bar for closely clustered entries.
            for (int i = 0; i < MaxOpenTrades; i++)
            {
                if (Positions.FindAll(BotLabel, SymbolName).Length >= MaxOpenTrades) break;
                if (Account.FreeMargin <= 0)
                {
                    Print("SELL batch stopped: insufficient free margin after {0} orders.", i);
                    break;
                }
                if (!Open(atr))
                {
                    Print("SELL batch stopped after {0} successful orders; next order could not be placed.", i);
                    break;
                }
            }
        }

        private bool Open(double atr)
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
                return false;
            }
            if (volume > Symbol.VolumeInUnitsMax) volume = Symbol.VolumeInUnitsMax;

            var res = ExecuteMarketOrder(_side, SymbolName, volume, BotLabel);
            if (!res.IsSuccessful) { Print("Order failed (possibly insufficient margin): {0}", res.Error); return false; }

            double sl = _side == TradeType.Buy ? entry - slDist : entry + slDist;
            double tp = _side == TradeType.Buy ? entry + tpDist : entry - tpDist;
            var m1 = res.Position.ModifyStopLossPrice(sl);
            var m2 = res.Position.ModifyTakeProfitPrice(tp);
            if (!m1.IsSuccessful || !m2.IsSuccessful)
            {
                Print("Could not set SL/TP, closing position for safety.");
                ClosePosition(res.Position);
                return false;
            }

            if (ShowBuyEntryMarkers && _side == TradeType.Buy)
            {
                string marker = "BUY_ENTRY_" + res.Position.Id;
                Chart.DrawIcon(marker, ChartIconType.UpArrow, res.Position.EntryTime,
                    res.Position.EntryPrice - Symbol.PipSize * 4, Color.Lime);
                Chart.DrawText(marker + "_TEXT", "BUY ENTRY", res.Position.EntryTime,
                    res.Position.EntryPrice - Symbol.PipSize * 12, Color.Lime);
            }

            if (ShowStopTargetLines) DrawPositionLevels(res.Position);
            return true;
        }

        private void DrawPositionLevels(Position position)
        {
            if (!ShowStopTargetLines) return;

            string key = position.Id.ToString();
            if (position.StopLoss.HasValue)
            {
                var slLine = Chart.DrawHorizontalLine("POSITION_SL_" + key,
                    position.StopLoss.Value, Color.Red, 2, LineStyle.Solid);
                slLine.IsInteractive = false;
                Chart.DrawText("POSITION_SL_LABEL_" + key, "SL",
                    Server.Time, position.StopLoss.Value, Color.Red);
            }

            if (position.TakeProfit.HasValue)
            {
                var tpLine = Chart.DrawHorizontalLine("POSITION_TP_" + key,
                    position.TakeProfit.Value, Color.LimeGreen, 2, LineStyle.Solid);
                tpLine.IsInteractive = false;
                Chart.DrawText("POSITION_TP_LABEL_" + key, "TP",
                    Server.Time, position.TakeProfit.Value, Color.LimeGreen);
            }
        }

        private void DrawOpenPositionLevels()
        {
            foreach (var position in Positions.FindAll(BotLabel, SymbolName))
                DrawPositionLevels(position);
        }

        private void DrawSpikeWatchZone(int last)
        {
            int first = Math.Max(0, last - WatchZoneLookbackBars + 1);
            double highest = double.MinValue;
            double lowest = double.MaxValue;

            for (int i = first; i <= last; i++)
            {
                highest = Math.Max(highest, Bars.HighPrices[i]);
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
            }

            string key = "SPIKE_WATCH_ZONE_" + Bars.OpenTimes[last].Ticks;
            var zone = Chart.DrawRectangle(key, Bars.OpenTimes[first], highest,
                Bars.OpenTimes[last], lowest, Color.FromArgb(35, 30, 144, 255));
            zone.IsFilled = true;
            zone.IsInteractive = false;
            Chart.DrawText(key + "_LABEL", "SPIKE WATCH ZONE",
                Bars.OpenTimes[last], highest, Color.DodgerBlue);
        }

        private void ManageSellBreakEven()
        {
            // For SELL positions, once price trades through a level just above TP,
            // move the stop loss to the exact position entry price (break-even).
            double atr = _atr != null && Bars.Count > AtrPeriod + 2
                ? _atr.Result.LastValue
                : 0;
            if (atr <= 0 || double.IsNaN(atr)) return;

            foreach (var p in Positions.FindAll(BotLabel, SymbolName))
            {
                if (p.TradeType != TradeType.Sell || !p.TakeProfit.HasValue) continue;

                double triggerPrice = p.TakeProfit.Value + atr * SellBreakEvenBufferAtr;
                if (Symbol.Ask > triggerPrice) continue;

                // Only tighten the SELL stop; never move it farther away.
                if (p.StopLoss.HasValue && p.StopLoss.Value <= p.EntryPrice) continue;

                var result = p.ModifyStopLossPrice(p.EntryPrice);
                if (result.IsSuccessful)
                    Print("SELL break-even set: stop loss moved to entry {0}.", p.EntryPrice);
                else
                    Print("SELL break-even update failed: {0}", result.Error);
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